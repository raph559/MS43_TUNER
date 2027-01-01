using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MS43Logger.AvaloniaApp.Controls;
using MS43Logger.Core;

namespace MS43Logger.AvaloniaApp.Tests;

/// <summary>The instant fuel flow and consumption on the Live tab: pinned at first, a gap where the sample does not give one.</summary>
public sealed class FuelUseViewTests
{
    private static readonly AdxDefinition Ms43x = BundledDefinitions.Load("ms43x");
    private static readonly IReadOnlyList<AdxValueDefinition> Channels = Ms43x.MatchChannels(Array.Empty<string>());

    private static (MainWindow Window, ShellViewModel Shell, ManualTime Time) ShowLive(int width = 1440, int height = 900)
    {
        var time = new ManualTime();
        var (window, shell) = TestShell.Create(live: new MainWindowViewModel(time, () => ["COM1"]));
        shell.Live.SelectedVariant = "ms43x";
        shell.Live.IsConnected = true;
        window.Width = width;
        window.Height = height;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, shell, time);
    }

    /// <summary>A sample as the ECU sends it: 0.25 kg/h a bit, 0.1 AFR a bit, trims centred on 128.</summary>
    private static IReadOnlyList<DecodedValue> Sample(double airKgH, int rpm, int kmh, bool cut = false)
    {
        var payload = new byte[Ms43x.GetMonitorExchange().Response.PacketSize];
        payload[0] = (byte)(cut ? 0x18 : 0x04);
        void Word(int at, int raw) => (payload[at], payload[at + 1]) = ((byte)raw, (byte)(raw >> 8));
        Word(0x04, rpm);
        payload[0x06] = (byte)kmh;
        Word(0x1C, (int)Math.Round(airKgH * 4));
        (payload[0x1E], payload[0x1F], payload[0x20], payload[0x21]) = (128, 128, 128, 128);
        payload[0x42] = 147;
        return Ms43x.DecodePayload(payload, Channels);
    }

    private static DecodedValueViewModel Row(MainWindowViewModel live, string id) => live.LiveValues.Single(row => row.Id == id);

    [AvaloniaFact]
    public void TheyArePinnedAndFollowTheDrive()
    {
        var (window, shell, time) = ShowLive();
        var live = shell.Live;
        Assert.Contains(live.TileValues, tile => tile.Id == FuelUse.FlowId && tile.Units == "L/h");
        Assert.Contains(live.TileValues, tile => tile.Id == FuelUse.ConsumptionId && tile.Units == "L/100 km");

        void Drive(double airKgH, int rpm, int kmh, bool cut = false)
        {
            for (var i = 0; i < 38; i++)
            {
                live.ShowSample(Sample(airKgH + Math.Sin(i / 3.0), rpm, kmh, cut));
                time.Advance(TimeSpan.FromSeconds(1.0 / 38));
            }

            // The numbers change at most five times a second: this sample's are shown at once.
            time.Advance(TimeSpan.FromMilliseconds(250));
            live.ShowSample(Sample(airKgH, rpm, kmh, cut));
            Dispatcher.UIThread.RunJobs();
        }

        Drive(60, 2500, 100);
        Assert.Equal(("5.48", "5.5"), (Row(live, FuelUse.FlowId).Value, Row(live, FuelUse.ConsumptionId).Value));
        Drive(17, 2200, 70, cut: true);
        Assert.Equal(("0.00", "0.0"), (Row(live, FuelUse.FlowId).Value, Row(live, FuelUse.ConsumptionId).Value));
        Drive(15.75, 900, 0);
        Assert.Equal(("1.44", "n/a"), (Row(live, FuelUse.FlowId).Value, Row(live, FuelUse.ConsumptionId).Value));
        Screens.Save(window, "live-fuel-standing");
        Drive(60, 2500, 100);

        // The trend keeps a gap for the standstill, not a line through it.
        Assert.Contains(Row(live, FuelUse.ConsumptionId).History.Points, point => double.IsNaN(point.Value));
        Assert.Contains(window.GetVisualDescendants().OfType<Sparkline>(), line => line.IsEffectivelyVisible && line.Units == "L/100 km");
        Screens.Save(window, "live-fuel");

        // The unit is read in full in the list, whatever the width.
        foreach (var (width, height) in new[] { (1440, 900), (1024, 720) })
        {
            (window.Width, window.Height) = (width, height);
            Dispatcher.UIThread.RunJobs();
            var unit = window.GetVisualDescendants().OfType<TextBlock>().First(text => text.Name == "RowUnit" && text.Text == "L/100 km");
            Assert.DoesNotContain(unit.TextLayout.TextLines, line => line.HasCollapsed);
            Screens.Save(window, $"live-fuel-{width}");
        }
    }

    [AvaloniaFact]
    public void AStockDefinitionHasNoSuchChannel()
    {
        var (_, shell, _) = ShowLive();
        shell.Live.IsConnected = false;
        shell.Live.SelectedVariant = "b30";
        Assert.DoesNotContain(shell.Live.LiveValues, row => row.Id is FuelUse.FlowId or FuelUse.ConsumptionId);
    }
}
