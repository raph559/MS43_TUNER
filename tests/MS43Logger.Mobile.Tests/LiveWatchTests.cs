using MS43Logger.Core;
using MS43Logger.Core.Tests;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>Peaks, warning limits and the fault memory, on made-up samples and the test ECU.</summary>
public sealed class LiveWatchTests
{
    private static readonly AdxDefinition Definition = BundledDefinitions.Load(CarLink.Variant);
    private static readonly PayloadMaker Maker = new(Definition);
    private static readonly IReadOnlyList<LiveChannel> Channels = LiveChannels.Load(Definition, CarLink.Variant);
    private readonly HeadUnitSettings _settings = new() { CarLimitsApplied = true };
    private int _saves;

    private LiveWatch Watch() => new(_settings, () => _saves++);

    private static IReadOnlyList<DecodedValue> Sample(double oil, double battery = 13.9)
    {
        var payload = Maker.Drive(3000, floored: false);
        Maker.Set(payload, "TOIL", oil).Set(payload, "VB", battery);
        return Definition.DecodePayload(payload);
    }

    [Fact]
    public void PeaksFollowTheSamplesUntilTheyAreReset()
    {
        var watch = Watch();
        Assert.Null(watch.PeakOf("TOIL"));
        foreach (var oil in new[] { 90.0, 104, 97 }) watch.Push(Sample(oil));

        var peak = watch.PeakOf("TOIL")!.Value;
        Assert.InRange(peak.Min, 89.5, 90.5);
        Assert.InRange(peak.Max, 103.5, 104.5);
        Assert.NotNull(watch.Since);

        watch.ResetPeaks("TOIL");
        Assert.Null(watch.PeakOf("TOIL"));
        Assert.NotNull(watch.PeakOf("VB"));
        watch.ResetPeaks();
        Assert.Null(watch.PeakOf("VB"));
        Assert.Null(watch.Since);
    }

    [Fact]
    public void AValueThatGoesMissingNoLongerWarns()
    {
        var watch = Watch();
        Assert.Null(watch.SetLimit(FuelUse.ConsumptionId, "", "20"));
        static IReadOnlyList<DecodedValue> At(double kmh)
        {
            var payload = Maker.Drive(3000, floored: true);
            Maker.Set(payload, "VS", kmh);
            return Definition.DecodePayload(payload);
        }

        watch.Push(At(60));
        Assert.Contains(watch.Warnings(Channels), line => line.StartsWith("Fuel consumption ", StringComparison.Ordinal));
        // At a standstill there is no figure per 100 km: the last one is no warning about now.
        watch.Push(At(0));
        Assert.Empty(watch.Warnings(Channels));
        Assert.NotNull(watch.PeakOf(FuelUse.ConsumptionId));
    }

    [Fact]
    public void AValueOutsideItsLimitsIsNamedWhateverTheScreenShows()
    {
        var watch = Watch();
        Assert.Null(watch.SetLimit("TOIL", "", "125"));
        Assert.Null(watch.SetLimit("VB", "12", ""));
        Assert.Equal(2, _saves);
        var oil = Channels.Single(c => c.Id == "TOIL");
        Assert.Equal("above 125 °C", watch.LimitText(oil));
        Assert.Equal("below 12.0 V", watch.LimitText(Channels.Single(c => c.Id == "VB")));

        watch.Push(Sample(oil: 110));
        Assert.Empty(watch.Warnings(Channels));
        Assert.Equal(LimitBreach.None, watch.BreachOf("TOIL", 110));

        watch.Push(Sample(oil: 127, battery: 11.4));
        Assert.Equal(LimitBreach.Above, watch.BreachOf("TOIL", 127));
        Assert.Equal(LimitBreach.Below, watch.BreachOf("VB", 11.4));
        var warnings = watch.Warnings(Channels);
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.StartsWith("Oil 127 °C: above 125 °C"));
        Assert.Contains(warnings, w => w.StartsWith("Battery 11.4 V: below 12.0 V"));

        watch.LinkLost();
        Assert.Empty(watch.Warnings(Channels));
    }

    [Fact]
    public void AValueCloseToALimitIsNearItBeforeItIsPastIt()
    {
        var watch = Watch();
        watch.SetLimit("TOIL", "", "125");                             // oil's scale is 40 to 160 °C: near is within 12 °C
        watch.SetLimit("VB", "12", "");                                // battery's is 8 to 16 V: within 0.8 V
        var oil = Channels.Single(c => c.Id == "TOIL");
        var battery = Channels.Single(c => c.Id == "VB");
        Assert.Equal(LimitBreach.None, watch.LevelOf(oil, 112.9));
        Assert.Equal(LimitBreach.NearAbove, watch.LevelOf(oil, 113));
        Assert.Equal(LimitBreach.NearAbove, watch.LevelOf(oil, 125));
        Assert.Equal(LimitBreach.Above, watch.LevelOf(oil, 125.1));
        // The battery dial spans 10 to 16 V: near is within 0.6 V.
        Assert.Equal(LimitBreach.None, watch.LevelOf(battery, 12.7));
        Assert.Equal(LimitBreach.NearBelow, watch.LevelOf(battery, 12.6));
        Assert.Equal(LimitBreach.Below, watch.LevelOf(battery, 11.9));
        Assert.Equal(LimitBreach.None, watch.LevelOf(Channels.Single(c => c.Id == "TCO"), 200));
        Assert.True(LimitBreach.NearBelow.IsNear() && !LimitBreach.NearBelow.IsOver() && LimitBreach.Above.IsOver());

        watch.Push(Sample(oil: 121));
        Assert.Empty(watch.Warnings(Channels));
        Assert.Equal("Oil 121 °C: near 125 °C", Assert.Single(watch.Cautions(Channels)));
        var strip = OverlayStrip.Build(Channels, ["TOIL", "VB"], AsSample(Sample(oil: 121)), watch);
        Assert.True(strip.Cells[0].Near);
        Assert.False(strip.Cells[0].Breach);
        Assert.False(strip.Cells[1].Near);
        Assert.Null(strip.Warning);
        Assert.Equal("Oil 121 °C: near 125 °C", strip.Caution);

        // Past the limit, the warning takes over and the approach is no longer said.
        watch.Push(Sample(oil: 127, battery: 12.2));
        Assert.Equal("Battery 12.2 V: near 12.0 V", Assert.Single(watch.Cautions(Channels)));
        var hot = OverlayStrip.Build(Channels, ["TOIL", "VB"], AsSample(Sample(oil: 127, battery: 12.2)), watch);
        Assert.True(hot.Cells[0].Breach && !hot.Cells[0].Near && hot.Cells[1].Near);
        Assert.StartsWith("Oil 127 °C: above 125 °C", hot.Warning);
        Assert.Null(hot.Caution);
    }

    [Fact]
    public void TheCarLimitsGoInOnceOverOldOnesAndTheDriversLaterChangesStay()
    {
        // Settings saved before the car limits existed: an oil limit of the driver's and a pedal one.
        var old = new HeadUnitSettings();
        old.Limits["TOIL"] = new ChannelLimit(null, 100);
        old.Limits["PVS"] = new ChannelLimit(null, 50);
        var loaded = HeadUnitSettings.Load(old.Save());
        Assert.True(loaded.CarLimitsApplied);
        Assert.Equal(new ChannelLimit(null, 130), loaded.Limits["TOIL"]);
        Assert.Equal(new ChannelLimit(11.8, 15.2), loaded.Limits["VB"]);
        Assert.Equal(new ChannelLimit(null, 50), loaded.Limits["PVS"]);

        // Once in, the driver's own change survives the next start.
        loaded.Limits["TOIL"] = new ChannelLimit(null, 120);
        Assert.Equal(new ChannelLimit(null, 120), HeadUnitSettings.Load(loaded.Save()).Limits["TOIL"]);

        // A first start has them too.
        Assert.Equal(new ChannelLimit(null, 112), HeadUnitSettings.Load(null).Limits["TCO"]);
    }

    [Fact]
    public void TheCarsUsualReadingsRaiseNoWarning()
    {
        // Warm and driven as in the logs: oil 99, coolant 96, intake 48, battery 14.4, knock -2.3, injectors 73 %.
        var settings = HeadUnitSettings.Load(null);
        var watch = new LiveWatch(settings, () => { });
        var cases = new (string Id, double Value)[] { ("TOIL", 99), ("TCO", 96), ("TIA", 48), ("VB", 14.4), ("IGAKNKAVG", -2.3), ("INJDC", 73) };
        foreach (var (id, value) in cases)
            Assert.Equal(LimitBreach.None, watch.LevelOf(Channels.Single(c => c.Id == id), value));
    }

    [Theory]
    [InlineData("abc", "", "A limit is a number, or empty for none.")]
    [InlineData("130", "125", "The lower limit must be below the upper one.")]
    public void ABadLimitIsRefused(string low, string high, string problem)
    {
        Assert.Equal(problem, Watch().SetLimit("TOIL", low, high));
        Assert.Empty(_settings.Limits);
        Assert.Equal(0, _saves);
    }

    [Fact]
    public void EmptyLimitsRemoveTheWarningAndLimitsSurviveTheirText()
    {
        var watch = Watch();
        watch.SetLimit("TOIL", "40", "125");
        var again = HeadUnitSettings.Load(_settings.Save());
        Assert.Equal(new ChannelLimit(40, 125), again.Limits["toil"]);
        Assert.Equal("outside 40 to 125 °C", new LiveWatch(again, () => { }).LimitText(Channels.Single(c => c.Id == "TOIL")));

        watch.SetLimit("TOIL", " ", "");
        Assert.Empty(_settings.Limits);
        Assert.Null(watch.LimitText(Channels.Single(c => c.Id == "TOIL")));
    }

    [Fact]
    public void TheNewSettingsHaveTheirDefaultsAndSurvive()
    {
        Assert.True(_settings.RunInBackground);
        Assert.True(_settings.ShowPeaks);
        Assert.False(_settings.IsDay);
        _settings.Theme = "day";
        _settings.ShowPeaks = false;
        var again = HeadUnitSettings.Load(_settings.Save());
        Assert.True(again.IsDay);
        Assert.False(again.ShowPeaks);
        Assert.Equal("night", HeadUnitSettings.Load("{\"Theme\":\"pink\"}").Theme);
    }

    private static LiveSample AsSample(IReadOnlyList<DecodedValue> values) => new(DateTimeOffset.UtcNow, 0, values);

    [Fact]
    public void TheStripShowsTheChosenReadingsAndNamesAWarning()
    {
        var watch = Watch();
        watch.SetLimit("TOIL", "", "125");
        watch.SetLimit("VB", "12", "");
        watch.Push(Sample(oil: 110));

        var calm = OverlayStrip.Build(Channels, _settings.OverlayChannels, AsSample(Sample(oil: 110)), watch);
        Assert.Equal(["Oil", "Coolant", "Battery"], calm.Cells.Select(cell => cell.Title));
        Assert.Equal(("110", "°C", false), (calm.Cells[0].Value, calm.Cells[0].Unit, calm.Cells[0].Breach));
        Assert.Equal("13.9", calm.Cells[2].Value);
        Assert.Null(calm.Warning);

        watch.Push(Sample(oil: 127, battery: 11.4));
        var hot = OverlayStrip.Build(Channels, ["TOIL", "TIA"], AsSample(Sample(oil: 127, battery: 11.4)), watch);
        Assert.True(hot.Cells[0].Breach);
        Assert.False(hot.Cells[1].Breach);
        // The battery is not on the strip, and is still named.
        Assert.Equal("Oil 127 °C: above 125 °C, and 1 more", hot.Warning);
    }

    [Fact]
    public void TheStripTakesFourReadingsAtMostAndSaysNaWithoutASample()
    {
        var strip = OverlayStrip.Build(Channels, ["TOIL", "toil", "TCO", "VB", "TIA", "MAF", "NOPE"], null, Watch());
        Assert.Equal(4, strip.Cells.Count);
        Assert.All(strip.Cells, cell => Assert.Equal("n/a", cell.Value));
        Assert.Null(strip.Warning);

        _settings.OverlayChannels = ["TOIL", "TOIL", "TCO", "VB", "TIA", "MAF"];
        _settings.OverlayX = 640;
        var again = HeadUnitSettings.Load(_settings.Save());
        Assert.Equal(["TOIL", "TCO", "VB", "TIA"], again.OverlayChannels);
        Assert.Equal(640, again.OverlayX);
        Assert.True(again.ShowOverlay);
        Assert.Equal(OverlayStrip.DefaultChannels, HeadUnitSettings.Load("{\"OverlayChannels\":null}").OverlayChannels);
    }

    [Fact]
    public async Task StoredFaultsAreReadAndPutInWords()
    {
        var image = FakeOverlayEcu.CurrentImage();
        FaultImage.Put(image, (3, 0x21, 4), (7, 0xE4, 12));
        var ecu = new FakeOverlayEcu(image);
        var faults = new FaultsController(() => ecu);
        Assert.Equal("Nothing read yet.", faults.Summary);
        var before = ecu.Requests.Count;

        await faults.ReadAsync();

        Assert.Null(faults.Problem);
        Assert.Equal("2 stored faults, oldest first.", faults.Summary);
        Assert.StartsWith("P", faults.Faults[0].PCode);
        Assert.Contains("not present now", faults.Faults[0].Detail);
        Assert.Contains("frequency count 4", faults.Faults[0].Detail);
        Assert.Contains("present now · sporadic · frequency count 12", faults.Faults[1].Detail);
        Assert.Equal("Task queues since key-on: no overflow.", faults.Queues);
        Assert.NotNull(faults.ReadAt);
        // Read only: nothing but DS2 command 06 went out.
        Assert.All(ecu.Requests.Skip(before), request => Assert.Equal(0x06, request[0]));
    }

    [Fact]
    public async Task WithoutTheCarOrOnAnotherLayoutNothingIsRead()
    {
        var none = new FaultsController(() => null);
        await none.ReadAsync();
        Assert.Equal("Connect to the car to read its fault memory.", none.Summary);

        var other = new FaultsController(() => new FakeOverlayEcu(FakeOverlayEcu.CurrentImage()));
        await other.ReadAsync();
        Assert.Contains("not laid out as MS43X001's", other.Summary);
        Assert.Empty(other.Faults);
    }

    [Fact]
    public async Task AnEcuWithoutStoredFaultsSaysSo()
    {
        var image = FakeOverlayEcu.CurrentImage();
        FaultImage.Put(image);
        var faults = new FaultsController(() => new FakeOverlayEcu(image));
        await faults.ReadAsync();
        Assert.Equal("No stored faults.", faults.Summary);
    }
}
