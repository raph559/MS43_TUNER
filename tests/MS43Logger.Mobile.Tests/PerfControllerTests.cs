using MS43Logger.Core;
using MS43Logger.Core.Performance;
using MS43Logger.Mobile;

namespace MS43Logger.Mobile.Tests;

/// <summary>
/// The head unit's Performance tab on made-up samples: the pedal calibration, a 3rd gear pull from armed to a saved
/// result, the results list and the comparison of two runs.
/// </summary>
public sealed class PerfControllerTests : IDisposable
{
    private static readonly AdxDefinition Definition = BundledDefinitions.Load(CarLink.Variant);
    private static readonly PayloadMaker Maker = new(Definition);
    private static readonly IReadOnlyList<AdxValueDefinition> Channels = Definition.MatchChannels(Array.Empty<string>());
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ms43-perf-" + Guid.NewGuid().ToString("N"));
    private readonly HeadUnitSettings _settings = new();
    private bool _connected = true;
    private int _saves;
    private long _index;
    private double _clock;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private PerfController Controller(HeadUnitSettings? settings = null) =>
        new(Definition, CarLink.Variant, settings ?? _settings, () => _saves++, _folder, () => _connected, "test");

    // One sample 40 ms after the last, as the line gives them.
    private void Push(PerfController perf, byte[] payload)
    {
        _clock += 0.04;
        var at = TimeSpan.FromSeconds(_clock);
        perf.Push(new LiveSample(DateTimeOffset.UtcNow, _index++, Definition.DecodePayload(payload, Channels), payload, at, at));
    }

    private void Hold(PerfController perf, double seconds, double rpm, bool floored, int gear = 3)
    {
        var payload = Maker.Drive(rpm, floored, gear);
        for (var i = 0; i < seconds * 25; i++) Push(perf, payload);
    }

    /// <summary>Released at 1500 rpm in 3rd, then floored up to <paramref name="top"/> rpm at <paramref name="rate"/> rpm/s.</summary>
    private void Pull(PerfController perf, double rate, double top = 6600)
    {
        Hold(perf, 2, 1500, floored: false);
        for (var rpm = 1500.0; rpm <= top && perf.Run is { Stage: RunStage.Waiting or RunStage.Running }; rpm += rate / 25)
            Push(perf, Maker.Drive(rpm, floored: true));
    }

    [Fact]
    public void TheMadeUpSamplesDecodeAsMeant()
    {
        var values = Definition.DecodePayload(Maker.Drive(4321, floored: true), Channels).ToDictionary(v => v.Definition.Id, v => v.Value);
        Assert.InRange(values["N"], 4320, 4322);
        Assert.Equal(3, Math.Floor(values["GEAR"]));
        Assert.InRange(values["PVS"], 84.0, 84.8);
        Assert.InRange(values["TCO"], 91.5, 92.5);
    }

    [Fact]
    public void ATestNeedsTheCarAndThePedalCalibration()
    {
        var perf = Controller();
        _connected = false;
        Assert.Equal("Connect to the car to run a test.", perf.WhyNot(PerfTestSpec.Pedal()));
        _connected = true;
        Assert.Null(perf.WhyNot(PerfTestSpec.Pedal()));
        Assert.Equal(PerfController.PedalFirst, perf.WhyNot(PerfTestSpec.Pull(3)));
        Assert.False(perf.Arm(PerfTestSpec.Pull(3)));
        Assert.True(perf.NoticeIsProblem);
        Assert.Null(perf.Run);
    }

    [Fact]
    public void ThePedalTestStoresWhatTheFlooredPedalReads()
    {
        var perf = Controller();
        // Ignition on, engine off.
        Assert.True(perf.Arm(PerfTestSpec.Pedal()));
        Hold(perf, 1, 0, floored: false, gear: 0);
        Hold(perf, 3, 0, floored: true, gear: 0);

        Assert.NotNull(_settings.FullPedal);
        Assert.InRange(_settings.FullPedal!.Value, 84.0, 84.8);
        Assert.Equal(1, _saves);
        Assert.StartsWith("Pedal calibrated: full pedal reads 84.", perf.Notice);
        Assert.Null(perf.Run);
        Assert.Null(perf.WhyNot(PerfTestSpec.Pull(3)));
    }

    [Fact]
    public void APullRunsFromArmedToASavedResult()
    {
        _settings.FullPedal = 84.4;
        var perf = Controller();
        Assert.True(perf.Arm(PerfTestSpec.Pull(3)));
        Hold(perf, 2, 1500, floored: false);
        Assert.Equal(RunStage.Waiting, perf.Run!.Stage);
        Assert.Equal("Waiting for full throttle…", perf.Run.Status);
        Assert.All(perf.Run.Checks, check => Assert.True(check.Met, $"{check.Label}: {check.Detail}"));

        Pull(perf, rate: 1000);

        var run = perf.Run!;
        Assert.Equal(RunStage.Finished, run.Stage);
        var outcome = run.Outcome!;
        Assert.True(outcome.Complete, run.Status);
        var time = outcome.Figures.Figures.First(figure => figure.Unit == "s" && figure.Value is not null);
        Assert.InRange(time.Value!.Value, 4.2, 4.6);                       // 2000 to 6400 rpm at 1000 rpm/s
        Assert.Contains("3rd pull", perf.DefaultName);

        Assert.True(perf.SaveResult("before"), perf.Notice);
        Assert.Null(perf.Run);
        var header = Assert.Single(perf.Results());
        Assert.Equal(("before", "pull-3", true), (header.Name, header.Preset, header.Complete));
        Assert.Equal(outcome.Figures.Headline, header.Headline);
        Assert.NotNull(perf.Load(header.FileName));
    }

    [Fact]
    public void APullRunsOverTheBandSetForItAndASavedRunIsRenamed()
    {
        _settings.FullPedal = 84.4;
        var perf = Controller();
        var preset = PerfTestSpec.Pull(3);
        Assert.False(perf.HasOwnBand(preset));
        Assert.Equal("Enter a start below the end, up to 8000 rpm.", perf.SetBand(preset, "5000", "4000"));
        Assert.Equal("Enter a start below the end, up to 8000 rpm.", perf.SetBand(preset, "3000", "9000"));
        Assert.NotNull(perf.SetBand(PerfTestSpec.RollOn(3), "3000", "5000"));
        Assert.Equal(0, _saves);

        Assert.Null(perf.SetBand(preset, "3000", "5000"));
        Assert.Equal(1, _saves);
        var spec = perf.SpecOf(preset);
        Assert.Equal(("pull-3", 3000d, 5000d), (spec.Preset, spec.StartRpm, spec.EndRpm));
        Assert.True(perf.HasOwnBand(preset));
        Assert.Equal(spec, HeadUnitSettings.Load(_settings.Save()) is { } loaded ? Controller(loaded).SpecOf(preset) : null);

        // A run is armed a little below its start: here from 2700 rpm, where the usual band would not arm.
        Assert.True(perf.Arm(spec));
        Hold(perf, 2, 2700, floored: false);
        Assert.Equal("Waiting for full throttle…", perf.Run!.Status);
        for (var rpm = 2700.0; rpm <= 6000 && perf.Run is { Stage: RunStage.Waiting or RunStage.Running }; rpm += 40)
            Push(perf, Maker.Drive(rpm, floored: true));
        var outcome = perf.Run!.Outcome!;
        Assert.True(outcome.Complete, perf.Run.Status);
        var time = outcome.Figures.Figures.First(figure => figure.Unit == "s" && figure.Value is not null);
        Assert.InRange(time.Value!.Value, 1.8, 2.2);                       // 3000 to 5000 rpm at 1000 rpm/s
        Assert.True(perf.SaveResult("short band"), perf.Notice);

        var header = Assert.Single(perf.Results());
        Assert.False(perf.Rename(header.FileName, "  "));
        Assert.True(perf.Rename(header.FileName, " third, new plugs "), perf.Notice);
        header = Assert.Single(perf.Results());
        Assert.Equal(("third, new plugs", "pull-3"), (header.Name, header.Preset));
        Assert.Equal(3000, perf.Load(header.FileName)!.Spec.StartRpm);

        // The preset's own band typed back clears it.
        Assert.Null(perf.SetBand(preset, "2000", "6400"));
        Assert.False(perf.HasOwnBand(preset));
        Assert.Equal(preset, perf.SpecOf(preset));
    }

    [Theory]
    [InlineData("night", "07:00", "18:00", 12, false)]
    [InlineData("day", "07:00", "18:00", 23, true)]
    [InlineData("auto", "07:00", "18:00", 12, true)]
    [InlineData("auto", "07:00", "18:00", 6, false)]
    [InlineData("auto", "07:00", "18:00", 18, false)]
    [InlineData("auto", "22:00", "06:00", 23, true)]
    [InlineData("auto", "22:00", "06:00", 12, false)]
    public void TheAutomaticThemeFollowsTheClock(string theme, string dayFrom, string nightFrom, int hour, bool day)
    {
        var settings = new HeadUnitSettings { Theme = theme };
        Assert.Null(settings.SetThemeTimes(dayFrom, nightFrom));
        Assert.Equal(day, settings.IsDayAt(new DateTime(2026, 11, 10, hour, 0, 0)));
    }

    [Fact]
    public void TheThemeTimesAreReadAsTyped()
    {
        var settings = new HeadUnitSettings { Theme = "auto" };
        Assert.Null(settings.SetThemeTimes("8h30", "15.45"));
        Assert.Equal(("08:30", "15:45"), (settings.DayFrom, settings.NightFrom));
        Assert.NotNull(settings.SetThemeTimes("25:00", "18:00"));
        Assert.NotNull(settings.SetThemeTimes("morning", "18:00"));
        Assert.NotNull(settings.SetThemeTimes("08:00", "8"));
        Assert.Equal(("08:30", "15:45"), (settings.DayFrom, settings.NightFrom));
        var back = HeadUnitSettings.Load(settings.Save());
        Assert.Equal(("auto", "08:30", "15:45"), (back.Theme, back.DayFrom, back.NightFrom));
    }

    [Fact]
    public void TwoRunsCompareWithTheNewerAsA()
    {
        _settings.FullPedal = 84.4;
        var perf = Controller();
        Assert.True(perf.Arm(PerfTestSpec.Pull(3)));
        Pull(perf, rate: 1000);
        Assert.True(perf.SaveResult("before"), perf.Notice);
        Assert.True(perf.Arm(PerfTestSpec.Pull(3)));
        Pull(perf, rate: 1100);
        Assert.True(perf.SaveResult("after"), perf.Notice);
        var files = perf.Results().Select(header => header.FileName).ToArray();
        Assert.Equal(2, files.Length);

        var compared = perf.Compare(files[1], files[0]);

        Assert.NotNull(compared);
        var (a, b, comparison) = compared.Value;
        Assert.Equal(("after", "before"), (a.Name, b.Name));
        var time = comparison.Deltas.First(delta => delta.Unit == "s" && delta.Delta is not null);
        Assert.True(time.Delta < 0, $"the faster run is A, so its time is lower: {time.Delta}");
        Assert.Empty(comparison.Mismatches);
        Assert.NotEmpty(comparison.A.Traces);

        Assert.True(perf.Delete(files[0]));
        Assert.Single(perf.Results());
    }

    [Fact]
    public void TheNewestSavedRunIsTheBaselineUnlessAnotherIsPicked()
    {
        _settings.FullPedal = 84.4;
        var perf = Controller();
        var pull = PerfTestSpec.Pull(3);
        Assert.Null(perf.BaselineOf(pull));
        Assert.Null(perf.BaselineTrace(pull));
        Assert.False(PerfController.HasBaseline(PerfTestSpec.Pedal()));

        perf.Arm(pull);
        Pull(perf, rate: 1000);
        perf.SaveResult("before");
        perf.Arm(pull);
        Pull(perf, rate: 1100);
        perf.SaveResult("after");

        Assert.Equal(2, perf.BaselinesFor(pull).Count);
        Assert.Empty(perf.BaselinesFor(PerfTestSpec.Pull(2)));
        Assert.Equal("after", perf.BaselineOf(pull)!.Name);
        var (name, points) = perf.BaselineTrace(pull)!.Value;
        Assert.Equal("after", name);
        Assert.InRange(points[0].T, -0.01, 0.1);
        Assert.InRange(points[0].Rpm, 1950, 2100);                      // the curve starts at the start crossing
        Assert.InRange(points[^1].T, 3.8, 4.2);                          // 2000 to 6400 rpm at 1100 rpm/s

        var before = perf.Results().Single(header => header.Name == "before");
        perf.SetBaseline(pull, before.FileName);
        Assert.Equal("before", perf.BaselineTrace(pull)!.Value.Name);
        perf.SetBaseline(pull, null);
        Assert.Null(perf.BaselineTrace(pull));
        perf.SetBaseline(pull, before.FileName);
        perf.Delete(before.FileName);
        Assert.Null(perf.BaselineOf(pull));
    }

    [Fact]
    public void ALiftedPedalEndsTheRunIncomplete()
    {
        _settings.FullPedal = 84.4;
        var perf = Controller();
        perf.Arm(PerfTestSpec.Pull(3));
        Pull(perf, rate: 1000, top: 4000);
        Hold(perf, 0.5, 4000, floored: false);

        Assert.Equal(RunStage.Finished, perf.Run!.Stage);
        Assert.False(perf.Run.Outcome!.Complete);
        Assert.StartsWith("Incomplete: pedal lifted", perf.Run.Status);
    }

    [Fact]
    public void ALostLinkStopsAWaitingTest()
    {
        _settings.FullPedal = 84.4;
        var perf = Controller();
        perf.Arm(PerfTestSpec.Pull(3));
        Hold(perf, 1, 1500, floored: false);

        perf.LinkLost();

        Assert.Null(perf.Run);
        Assert.Equal("The link to the car was lost, so the test stopped.", perf.Notice);
        Assert.True(perf.NoticeIsProblem);
    }

    [Fact]
    public void ASteadySpeedIsCapturedAndSavedAsTheCalibration()
    {
        var perf = Controller();
        Assert.True(perf.Arm(PerfTestSpec.SpeedCalibration()));
        Assert.StartsWith("No gear is captured yet", perf.SaveCalibration(null, null));
        Hold(perf, 5, 3000, floored: false);
        Assert.Contains(3, perf.Run!.Captured.Keys);

        Assert.StartsWith("For a GPS correction", perf.SaveCalibration("100", ""));
        Assert.Null(perf.SaveCalibration("97", "100"));

        Assert.InRange(_settings.SpeedometerKmhPerRpm[3] * 1000, 22.0, 23.0);        // 3000 rpm at 67.4 km/h
        Assert.Equal(_settings.SpeedometerKmhPerRpm[3] * 0.97, _settings.KmhPerRpm[3], 9);
        Assert.True(_settings.GpsChecked[3]);
        Assert.Null(perf.Run);
        Assert.Contains("GPS", perf.Notice);
        Assert.Contains("3rd: 21.", Assert.Single(perf.CalibrationLines()));
    }

    [Fact]
    public void SettingsSurviveATripThroughTheirText()
    {
        _settings.FullPedal = 84.4;
        _settings.KmhPerRpm[3] = 0.0224;
        _settings.GpsChecked[3] = true;
        _settings.LogOnConnect = true;
        Assert.Null(_settings.SetMass("1520"));
        Assert.Null(_settings.SetTyre("225/45 r17"));
        Assert.NotNull(_settings.SetMass("12"));
        Assert.NotNull(_settings.SetTyre("big ones"));

        var again = HeadUnitSettings.Load(_settings.Save());

        Assert.Equal((84.4, 1520, "225/45 R17", true), (again.FullPedal, again.TestMassKg, again.TyreSize, again.LogOnConnect));
        Assert.Equal(0.0224, again.KmhPerRpm[3]);
        Assert.Equal([3], again.Inputs().GpsCheckedGears);
        Assert.True(HeadUnitSettings.Load("{ not json").ConnectOnCable);
        Assert.Equal(1480, HeadUnitSettings.Load("{\"TestMassKg\":5}").TestMassKg);
    }
}
