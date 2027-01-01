using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MS43Logger.AvaloniaApp.Controls;
using MS43Logger.AvaloniaApp.Views;
using MS43Logger.Core;
using MS43Logger.Core.Tests;
using MS43Logger.Core.Tuning;

namespace MS43Logger.AvaloniaApp.Tests;

/// <summary>Knock on the cells of the ignition maps: off at first, one switch and one record for every screen with a map.</summary>
public sealed class KnockMarksTests
{
    private const string Ron98 = "ip_iga_ron98_pl__n__maf";

    /// <summary>A sample of a part-load drive; 0.375° a bit around 128, 0.04239 mg/stk a bit.</summary>
    private sealed class Drive(ShellViewModel shell)
    {
        private DateTimeOffset _at = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        private long _index;

        public void Sample(int rpm, double load, params (int Cylinder, double Degrees)[] back)
        {
            var knock = Enumerable.Range(1, 6).Select(cylinder =>
                ($"IGAKNK{cylinder}", 128 - (long)Math.Round(back.FirstOrDefault(b => b.Cylinder == cylinder).Degrees / 0.375)));
            var payload = LivePayloads.Build(LiveFeed.Ms43x, LiveFeed.PartLoad, [("N", rpm), ("MAFIGA", (long)Math.Round(load / 0.04239)), .. knock]);
            shell.Live.IsConnected = true;
            shell.Live.CurrentDefinition = LiveFeed.Ms43x;
            shell.Live.ShowSample(new LiveSample(_at, _index++, LiveFeed.Ms43x.DecodePayload(payload), payload));
            _at = _at.AddMilliseconds(26);
        }

        /// <summary>A pull from 1500 to 4500 rpm with a knock at 2000 rpm that the ECU gives back slowly.</summary>
        public void Pull()
        {
            for (var rpm = 1500; rpm <= 4500; rpm += 20)
            {
                var back = rpm < 2000 ? 0 : Math.Max(0, 4.5 - (rpm - 2000) / 200 * 0.375);
                Sample(rpm, 120 + (rpm - 1500) / 15.0, (4, back));
            }
        }
    }

    private static (int Row, int Col) Cell(TableEditorViewModel editor, double rpm, double load) =>
        (editor.Values.Y.Values.Select((value, i) => (Math.Abs(value - rpm), i)).Min().i, editor.Values.X.Values.Select((value, i) => (Math.Abs(value - load), i)).Min().i);

    private static int AmberPixels(Window window, Control area)
    {
        var amber = ((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, "CautionBrush")!).Color;
        using var frame = Screens.Capture(window)!;
        using var buffer = frame.Lock();
        var origin = area.TranslatePoint(default, window)!.Value;
        var count = 0;
        for (var y = Math.Max(0, (int)origin.Y); y < Math.Min(buffer.Size.Height, (int)(origin.Y + area.Bounds.Height)); y++)
        {
            for (var x = Math.Max(0, (int)origin.X); x < Math.Min(buffer.Size.Width, (int)(origin.X + area.Bounds.Width)); x++)
            {
                var pixel = Marshal.ReadInt32(buffer.Address, y * buffer.RowBytes + x * 4);
                var colour = buffer.Format == PixelFormat.Rgba8888
                    ? Color.FromRgb((byte)pixel, (byte)(pixel >> 8), (byte)(pixel >> 16))
                    : Color.FromRgb((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel);
                count += Math.Abs(colour.R - amber.R) < 6 && Math.Abs(colour.G - amber.G) < 6 && Math.Abs(colour.B - amber.B) < 6 ? 1 : 0;
            }
        }

        return count;
    }

    [CarAvaloniaFact]
    public async Task OffAtFirstThenMarksWhatWasAlreadyDriven()
    {
        var (window, shell, _) = await LiveFeed.OpenAsync(Ron98);
        var cursor = shell.Tune.LiveCursor;
        var toggle = Find.Named<ToggleSwitch>(window, "KnockToggle");
        var grid = Find.Named<MapGrid>(window, "MapGrid");
        Assert.True(cursor.OffersKnock);
        Assert.False(toggle.IsChecked);
        new Drive(shell).Pull();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(shell.Tune.Editor!.Knock);
        Assert.Null(cursor.KnockText);
        Assert.False(Find.Named<KnockKey>(window, "KnockKey").IsVisible);
        Assert.Equal(0, AmberPixels(window, grid));
        Screens.Save(window, "knock-off");

        toggle.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.Tune.Settings.MarkKnock);
        var editor = shell.Tune.Editor;
        var (row, col) = Cell(editor, 2000, 153);
        Assert.Equal((1, 4), (editor.Knock![row, col].Starts, editor.Knock[row, col].Cylinder));
        Assert.True(AmberPixels(window, grid) > 100);

        // The chosen cell in words, whichever it is.
        editor.Selection = new CellRange(row, col, row, col);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Knock started here once: up to 4.5 °CRK taken back, cylinder 4.", cursor.KnockText);
        Assert.Contains("Knock started here once", Find.Named<NumberText>(window, "KnockCellText").Value);
        Screens.Save(window, "knock-night");
        editor.Selection = new CellRange(0, 0, 0, 0);
        Assert.Equal("The engine has not been on this cell.", cursor.KnockText);

        (window.Width, window.Height) = (1024, 720);
        Dispatcher.UIThread.RunJobs();
        Screens.Save(window, "knock-1024");
        (window.Width, window.Height) = (1440, 900);
        window.RequestedThemeVariant = ThemeVariant.Light;
        Dispatcher.UIThread.RunJobs();
        Assert.True(AmberPixels(window, grid) > 100);
        Screens.Save(window, "knock-day");
    }

    [CarAvaloniaFact]
    public async Task TheMarksFollowTheDriveAndClearForgetsIt()
    {
        var (window, shell, time) = await LiveFeed.OpenAsync(Ron98);
        shell.Tune.Settings.MarkKnock = true;
        shell.Tune.SelectedItem = (XdfTable)shell.Tune.Document!.Xdf.FindByTitle("ip_iga_ron91_pl__n__maf")!;
        Dispatcher.UIThread.RunJobs();
        var cursor = shell.Tune.LiveCursor;
        Assert.Equal("Nothing driven yet: connect, and the cells fill as the engine reaches them.", cursor.KnockText);
        Assert.False(cursor.HasKnockSamples);

        var drive = new Drive(shell);
        drive.Sample(3000, 200);
        time.Advance(LiveCursorController.KnockInterval);
        cursor.Tick();
        int Driven() => shell.Tune.Editor!.Knock!.Cast<KnockCell>().Sum(cell => cell.Samples);
        Assert.Equal(1, Driven());

        // The marks gather over minutes: they are drawn again four times a second at most.
        drive.Sample(3000, 200);
        cursor.Tick();
        Assert.Equal(1, Driven());
        time.Advance(LiveCursorController.KnockInterval);
        cursor.Tick();
        Assert.Equal(2, Driven());

        Assert.True(cursor.HasKnockSamples);
        GateClicks.Activate(Find.Named<Button>(window, "ClearKnockButton"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, Driven());
        Assert.False(Find.Named<Button>(window, "ClearKnockButton").IsEnabled);
    }

    [CarAvaloniaFact]
    public async Task OnlyIgnitionMapsOverSpeedAndLoadOfferThem()
    {
        var (window, shell, _) = await LiveFeed.OpenAsync(Ron98);
        shell.Tune.LiveCursor.ShowsKnock = true;
        foreach (var (title, offered) in new[] { ("ip_maf_vo_1__map__n", false), ("ip_iga_pu__n__tco", false), ("ip_iga_ron91_pl__n__maf", true) })
        {
            if (shell.Tune.Document!.Xdf.FindByTitle(title) is not XdfTable table) continue;
            shell.Tune.SelectedItem = table;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(offered, shell.Tune.LiveCursor.OffersKnock);
            Assert.Equal(offered, Find.Named<KnockSwitch>(window, "KnockSwitch").IsVisible);
            Assert.Equal(offered, shell.Tune.Editor!.Knock is not null);
        }

        // The choice is kept for the next ignition map.
        Assert.True(shell.Tune.Settings.MarkKnock);
    }

    [CarAvaloniaFact]
    public async Task LiveTuningMarksItsIgnitionMaps()
    {
        var (window, shell, _) = await LiveFeed.OpenAsync(Ron98);
        shell.LiveTuning.LiveCursor.AutoTick = false;
        new Drive(shell).Pull();
        shell.SelectedTab = ShellViewModel.LiveTuningTab;
        var page = shell.LiveTuning;
        await page.AttachLine(new FakeOverlayEcu(shell.Tune.Document!.Image.ToArray()));
        page.Selected = page.Maps.Single(row => row.Map.Key == "ign98_pl");
        Dispatcher.UIThread.RunJobs();
        var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().Single(found => found.Name == "KnockToggle" && found.IsEffectivelyVisible);
        Assert.True(toggle.IsEffectivelyEnabled);
        GateClicks.Activate(toggle);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(page.Editor!.Knock!.Cast<KnockCell>(), cell => cell.Starts == 1);
        Assert.True(AmberPixels(window, Find.Named<MapGrid>(window, "LiveTuningGrid")) > 100);
        Screens.Save(window, "knock-live-tuning");
        page.Selected = page.Maps.Single(row => row.Map.Key == "cam_in");
        Dispatcher.UIThread.RunJobs();
        Assert.False(page.LiveCursor.OffersKnock);
        Assert.Null(page.Editor!.Knock);
        page.Dispose();
    }

    [CarAvaloniaFact]
    public async Task AMapWindowSharesTheSwitchAndTheRecord()
    {
        var (window, shell, _) = await LiveFeed.OpenAsync(Ron98);
        new Drive(shell).Pull();
        var open = shell.Tune.OpenMapWindow((XdfTable)shell.Tune.Document!.Xdf.FindByTitle("ip_iga_ron91_pl__n__maf")!);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(open.Editor.Knock);
        open.LiveCursor.ShowsKnock = true;
        Dispatcher.UIThread.RunJobs();
        if (window.MapWindows.SingleOrDefault() is { } shown) Screens.Save(shown, "knock-map-window");
        Assert.True(shell.Tune.LiveCursor.ShowsKnock);
        Assert.Equal(open.Editor.Knock!.Cast<KnockCell>().Sum(cell => cell.Samples), shell.Tune.Editor!.Knock!.Cast<KnockCell>().Sum(cell => cell.Samples));
        shell.Tune.Knock.Clear();
        Assert.Equal(0, open.Editor.Knock!.Cast<KnockCell>().Sum(cell => cell.Samples));
        open.Close();
        shell.Tune.LiveCursor.ShowsKnock = false;
        Assert.Null(shell.Tune.Editor.Knock);
    }
}
