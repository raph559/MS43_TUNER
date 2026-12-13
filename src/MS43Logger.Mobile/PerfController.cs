using System.Globalization;
using MS43Logger.Core;
using MS43Logger.Core.Performance;

namespace MS43Logger.Mobile;

/// <summary>A test in the Performance rail: its preset, what it measures in a line, and its group.</summary>
public sealed record PerfTestEntry(PerfTestSpec Spec, string Title, string Summary, string Group);

/// <summary>
/// The head unit's Performance tab on the PC's engine (<see cref="PerfRun"/>, <see cref="RunAnalysis"/>,
/// <see cref="PerfResultStore"/>, <see cref="PerfCompare"/>): the same tests fed the samples Live already receives, the
/// same result files (they open on the PC and the PC's open here), the same comparison. The head unit has no bin open,
/// so a result carries no tune identity and a pull runs over its preset band. Every call is made on the UI thread.
/// </summary>
public sealed class PerfController
{
    public const string PedalFirst = "Run the Pedal test first: full throttle is a share of what the pedal reads when floored.";

    private readonly AdxDefinition _definition;
    private readonly string _variant;
    private readonly HeadUnitSettings _settings;
    private readonly Action _saveSettings;
    private readonly Func<bool> _connected;
    private readonly string _appVersion;
    private PerfRun? _run;
    private AnalysisInputs? _runInputs;
    private DateTimeOffset _lastArrival;
    private TimeSpan _clockBase, _lastAt;
    private long _lastIndex = -1;
    private bool _finishSeen;

    public PerfController(AdxDefinition definition, string variant, HeadUnitSettings settings, Action saveSettings,
        string resultsFolder, Func<bool> connected, string appVersion, TimeProvider? time = null)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _variant = variant;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _saveSettings = saveSettings ?? throw new ArgumentNullException(nameof(saveSettings));
        _connected = connected ?? throw new ArgumentNullException(nameof(connected));
        _appVersion = appVersion;
        Store = new PerfResultStore(resultsFolder, time);
    }

    /// <summary>The tests, in the PC's order.</summary>
    public static IReadOnlyList<PerfTestEntry> Tests { get; } =
    [
        new(PerfTestSpec.Pull(3), "3rd gear pull", "Time and wheel power, 2000 to 6400 rpm", "Pulls"),
        new(PerfTestSpec.Pull(2), "2nd gear pull", "Time and wheel power, 1500 to 6400 rpm", "Pulls"),
        new(PerfTestSpec.Pull(4), "4th gear pull", "Time and wheel power, 1500 to 4500 rpm", "Pulls"),
        new(PerfTestSpec.KnockCheck(), "Knock check", "4th gear, 1500 to 4500 rpm, knock per cylinder", "Pulls"),
        new(PerfTestSpec.RollOn(3), "Roll-on, 3rd", "60 to 100 km/h", "Acceleration"),
        new(PerfTestSpec.RollOn(4), "Roll-on, 4th", "80 to 120 km/h", "Acceleration"),
        new(PerfTestSpec.StandingStart(), "Standing start", "0 to 100 and 0 to 200 km/h", "Acceleration"),
        new(PerfTestSpec.Pedal(), "Pedal", "What the pedal reads when floored", "Set-up"),
        new(PerfTestSpec.SpeedCalibration(), "Speed calibration", "km/h per 1000 rpm in each gear", "Set-up"),
        new(PerfTestSpec.LinkTest(), "Link test", "Samples per second over 30 s", "Set-up"),
    ];

    public PerfResultStore Store { get; }

    /// <summary>Coolant, oil and the overheat lamp as the samples report them; a run reads it for its "engine warm" check.</summary>
    public WarmUpMonitor WarmUp { get; } = new();

    /// <summary>The test that is armed, running or just finished; null when none.</summary>
    public PerfRun? Run => _run;

    /// <summary>The last frame, for the readings a test shows while it waits.</summary>
    public PerfFrame? LastFrame { get; private set; }

    /// <summary>What the last action has to say ("Pedal calibrated: …", "Saved as …", a failure); null when nothing.</summary>
    public string? Notice { get; private set; }

    /// <summary>Whether <see cref="Notice"/> reports a failure.</summary>
    public bool NoticeIsProblem { get; private set; }

    /// <summary>Raised when the run's stage, the notice or the results change (not on every sample).</summary>
    public event EventHandler? Changed;

    public AnalysisInputs Inputs => _settings.Inputs();

    /// <summary>"Full pedal reads 84.4 °PVS." or that it is not calibrated yet.</summary>
    public string PedalText => _settings.FullPedal is { } full
        ? $"Full pedal reads {full.ToString("0.0", CultureInfo.InvariantCulture)} °PVS."
        : "The pedal is not calibrated yet.";

    /// <summary>Why <paramref name="spec"/> cannot be armed now, or null when it can.</summary>
    public string? WhyNot(PerfTestSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (PerfChannels.Missing(_definition, spec.Kind) is { Count: > 0 } missing)
            return $"This definition does not log {string.Join(", ", missing)}.";
        if (!_connected()) return "Connect to the car to run a test.";
        if (spec.Kind is PerfTestKind.Pull or PerfTestKind.KnockCheck or PerfTestKind.RollOn && !(_settings.FullPedal > 0))
            return PedalFirst;
        if (_run is { Stage: RunStage.Waiting or RunStage.Running } on)
            return $"{on.Spec.ShortName} is {(on.Stage == RunStage.Waiting ? "armed" : "running")}: cancel it first.";
        return null;
    }

    /// <summary>Arms a test with the car values and calibrations as they are now. False when <see cref="WhyNot"/> says why.</summary>
    public bool Arm(PerfTestSpec spec)
    {
        if (WhyNot(spec) is { } why)
        {
            Say(why, problem: true);
            return false;
        }

        Detach();
        _runInputs = Inputs;
        _finishSeen = false;
        _run = new PerfRun(spec, _runInputs, WarmUp);
        _run.Changed += OnRunChanged;
        Say(null);
        return true;
    }

    public void Cancel() => _run?.Cancel();

    /// <summary>Clears the notice once it has been read (another test or the results are opened).</summary>
    public void Dismiss()
    {
        if (Notice is not null) Say(null);
    }

    /// <summary>Forgets a finished or cancelled run, so the test shows its start again.</summary>
    public void Discard()
    {
        if (_run is { Stage: RunStage.Waiting or RunStage.Running }) return;
        Detach();
        Say(null);
    }

    /// <summary>
    /// A sample from the logger: the warm-up monitor first, then the run. The run clock never goes back: a new logger run
    /// (after a reconnect) carries on from the last sample's time.
    /// </summary>
    public void Push(LiveSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.Index <= _lastIndex) _clockBase = _lastAt + TimeSpan.FromMilliseconds(1);
        _lastIndex = sample.Index;
        var at = _clockBase + sample.RequestedAt;
        if (at < _lastAt) at = _lastAt;
        _lastAt = at;
        var frame = PerfChannels.Read(_definition, sample.Values, sample.Payload.Span, at, sample.Retries);
        LastFrame = frame;
        WarmUp.Push(frame);
        if (_run is not { Stage: RunStage.Waiting or RunStage.Running } run) return;
        _lastArrival = sample.Time;
        run.Push(frame, sample.Payload);
    }

    /// <summary>The link dropped: a run with a window ends with what it measured; the warm-up state starts again.</summary>
    public void LinkLost()
    {
        _run?.LinkLost();
        WarmUp.Reset();
        LastFrame = null;
    }

    // ---- results ----

    /// <summary>"3rd pull 22:25": the name a finished run is saved under unless another is typed.</summary>
    public string DefaultName => _run?.Outcome is { } outcome
        ? $"{outcome.Spec.ShortName} {_lastArrival.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}"
        : string.Empty;

    /// <summary>Saves the finished run under <paramref name="name"/>. True when the file was written.</summary>
    public bool SaveResult(string? name)
    {
        if (_run?.Outcome is not { } outcome || _runInputs is null)
        {
            Say("There is no finished run to save.", problem: true);
            return false;
        }

        var result = PerfResult.From(outcome, string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim(), string.Empty, _runInputs,
            tune: null, _variant, _definition, _lastArrival, _appVersion);
        if (Store.Save(result) is null)
        {
            Say(Store.LastError ?? "Not saved.", problem: true);
            return false;
        }

        Detach();
        Say($"Saved as “{result.Name}”. It is in Results.");
        return true;
    }

    public IReadOnlyList<PerfResultHeader> Results() => Store.List();

    public PerfResult? Load(string fileName)
    {
        var result = Store.Load(fileName);
        if (result is null) Say(Store.LastError ?? "Not opened.", problem: true);
        return result;
    }

    /// <summary>Gives a saved run another name; its description and its A/B side stay. True when the file was rewritten.</summary>
    public bool Rename(string fileName, string? name)
    {
        var typed = (name ?? string.Empty).Trim();
        if (typed.Length == 0)
        {
            Say("Type a name first.", problem: true);
            return false;
        }
        if (Store.Load(fileName) is not { } result)
        {
            Say(Store.LastError ?? "Not renamed.", problem: true);
            return false;
        }

        var done = Store.Update(fileName, typed, result.Description, result.Direction);
        if (done) _baselineCache = null;
        Say(done ? null : Store.LastError ?? "Not renamed.", problem: !done);
        return done;
    }

    // ---- a pull's own band ----

    /// <summary>The highest engine speed a band may end at, as on the PC.</summary>
    public const double MaxRpm = 8000;

    /// <summary>
    /// The test as it is armed: its preset, over the band set for it here when it is a pull or the knock check. The
    /// preset's key stays, so the runs of one test are still listed and compared together; two runs over different
    /// bands are compared over the part they share.
    /// </summary>
    public PerfTestSpec SpecOf(PerfTestSpec preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset.Kind is PerfTestKind.Pull or PerfTestKind.KnockCheck
            && _settings.PullBands.TryGetValue(preset.Preset, out var band) && band is [var start, var end] && start > 0 && start < end && end <= MaxRpm
            ? preset with { StartRpm = start, EndRpm = end }
            : preset;
    }

    public bool HasOwnBand(PerfTestSpec preset) => SpecOf(preset) != preset;

    /// <summary>Sets a pull's band from what was typed; the preset's own band clears it. Returns the problem, or null.</summary>
    public string? SetBand(PerfTestSpec preset, string? startRpm, string? endRpm)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset.Kind is not (PerfTestKind.Pull or PerfTestKind.KnockCheck)) return "Only the pulls and the knock check run over an engine speed band.";
        if (Parse(startRpm) is not { } start || Parse(endRpm) is not { } end || !(start > 0 && end <= MaxRpm && start < end))
            return $"Enter a start below the end, up to {MaxRpm.ToString("0", CultureInfo.InvariantCulture)} rpm.";
        if (start == preset.StartRpm && end == preset.EndRpm) _settings.PullBands.Remove(preset.Preset);
        else _settings.PullBands[preset.Preset] = [start, end];
        _saveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    /// <summary>Back to the preset's usual band.</summary>
    public void ClearBand(PerfTestSpec preset)
    {
        if (!_settings.PullBands.Remove(preset.Preset)) return;
        _saveSettings();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Delete(string fileName)
    {
        var done = Store.Delete(fileName);
        Say(done ? null : Store.LastError ?? "Not deleted.", problem: !done);
        return done;
    }

    /// <summary>
    /// Compares two saved results, both recomputed with today's car values and calibration; the newer one is A, so A − B
    /// is what the change did. Null (with a notice) when either cannot be read or decoded.
    /// </summary>
    public (PerfResult A, PerfResult B, PerfComparison Comparison)? Compare(string fileOne, string fileTwo)
    {
        if (Load(fileOne) is not { } one || Load(fileTwo) is not { } two) return null;
        var (a, b) = one.Created >= two.Created ? (one, two) : (two, one);
        try
        {
            var same = new List<PerfResult>();
            foreach (var header in Store.List().Where(header => header.Preset == a.Spec.Preset))
                if (Store.Load(header.FileName) is { } other) same.Add(other);
            return (a, b, PerfCompare.Compare(a, b, Inputs, xdf: null, same));
        }
        catch (InvalidDataException error)
        {
            Say(error.Message, problem: true);
            return null;
        }
    }

    /// <summary>A saved result's figures as they read with today's car values; its stored ones when it cannot be decoded.</summary>
    public RunFigures FiguresOf(PerfResult result)
    {
        try { return PerfCompare.Recompute(result, Inputs); }
        catch (InvalidDataException) { return result.Figures; }
    }

    // ---- the baseline behind the live chart ----

    private readonly Dictionary<string, string?> _pickedBaseline = new();
    private (string File, PerfResult Result)? _baselineCache;

    /// <summary>Whether a test can be run against a saved one: the timed tests, not the set-up ones.</summary>
    public static bool HasBaseline(PerfTestSpec spec) =>
        spec.Kind is PerfTestKind.Pull or PerfTestKind.KnockCheck or PerfTestKind.RollOn or PerfTestKind.StandingStart;

    /// <summary>The saved runs a test can be compared against while it runs: the same preset, not cold, newest first.</summary>
    public IReadOnlyList<PerfResultHeader> BaselinesFor(PerfTestSpec spec) => !HasBaseline(spec) ? [] : Store.List()
        .Where(header => header.Preset == spec.Preset && !header.Flags.Any(flag => flag.Severity == FlagSeverity.Cold)).ToArray();

    /// <summary>
    /// The baseline of a test: the one picked for it (null picked means none), else the newest saved run of that test,
    /// as on the PC. Null when there is none or the picked one is gone.
    /// </summary>
    public PerfResultHeader? BaselineOf(PerfTestSpec spec)
    {
        var choices = BaselinesFor(spec);
        if (!_pickedBaseline.TryGetValue(spec.Preset, out var file)) return choices.FirstOrDefault();
        return file is null ? null : choices.FirstOrDefault(header => header.FileName == file);
    }

    /// <summary>Picks the baseline of a test; null is "None".</summary>
    public void SetBaseline(PerfTestSpec spec, string? fileName)
    {
        _pickedBaseline[spec.Preset] = fileName;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The baseline's engine speed against seconds from its start, for the dashed line behind a running test, and its
    /// name; null without a baseline or when the saved run has no such curve.
    /// </summary>
    public (string Name, IReadOnlyList<(double T, double Rpm)> Points)? BaselineTrace(PerfTestSpec spec)
    {
        if (BaselineOf(spec) is not { } header) return null;
        if (_baselineCache?.File != header.FileName)
            _baselineCache = Store.Load(header.FileName) is { } loaded ? (header.FileName, loaded) : null;
        if (_baselineCache is not { } cached || cached.Result.Figures.Traces.FirstOrDefault(trace => trace.Key == "rpm-time") is not { X.Count: > 1 } trace)
            return null;
        return (header.Name, trace.X.Zip(trace.Y, (x, y) => (x, y)).ToArray());
    }

    // ---- calibrations ----

    /// <summary>
    /// Stores the gears a speed calibration captured, corrected by GPS / speedometer when both are given, and ends the
    /// capture; the other gears keep theirs. Returns the problem, or null.
    /// </summary>
    public string? SaveCalibration(string? gpsKmh, string? speedometerKmh)
    {
        if (_run is not { Spec.Kind: PerfTestKind.SpeedCalibration } run || run.Captured.Count == 0)
            return "No gear is captured yet: hold a steady speed above 50 km/h in a gear for 3 s.";
        var gps = Parse(gpsKmh);
        var shown = Parse(speedometerKmh);
        var typedOne = !string.IsNullOrWhiteSpace(gpsKmh) || !string.IsNullOrWhiteSpace(speedometerKmh);
        if (typedOne && !(gps > 0 && shown > 0)) return "For a GPS correction, type both the GPS speed and what the speedometer read then.";
        var factor = gps > 0 && shown > 0 ? gps / shown : null;
        var gears = run.Captured.Keys.Order().ToArray();
        foreach (var gear in gears)
        {
            _settings.KmhPerRpm[gear] = run.Captured[gear] * (factor ?? 1);
            _settings.SpeedometerKmhPerRpm[gear] = run.Captured[gear];
            _settings.GpsChecked[gear] = factor is not null;
        }
        _saveSettings();
        run.Cancel();
        Detach();
        Say($"Speed calibration saved for {string.Join(", ", gears.Select(Ordinal))}{(factor is null ? ", not GPS-checked." : ", corrected by the GPS speed.")}");
        return null;
    }

    /// <summary>The saved calibration, one line per gear: "3rd: 22.4 km/h per 1000 rpm".</summary>
    public IReadOnlyList<string> CalibrationLines(IReadOnlyDictionary<int, double>? captured = null) =>
        (captured ?? _settings.KmhPerRpm).OrderBy(pair => pair.Key)
            .Select(pair => $"{Ordinal(pair.Key)}: {(pair.Value * 1000).ToString("0.0", CultureInfo.InvariantCulture)} km/h per 1000 rpm"
                + (captured is null && _settings.GpsChecked.TryGetValue(pair.Key, out var gps) && gps ? ", GPS-checked" : string.Empty)).ToArray();

    public static string Ordinal(int gear) => gear switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => gear.ToString(CultureInfo.InvariantCulture) + "th" };

    private static double? Parse(string? text) =>
        double.TryParse((text ?? string.Empty).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private void OnRunChanged(object? sender, EventArgs e)
    {
        if (sender is not PerfRun run || !ReferenceEquals(run, _run)) return;
        if (run.Stage == RunStage.Finished && !_finishSeen)
        {
            _finishSeen = true;
            if (run.Spec.Kind == PerfTestKind.Pedal && run.PedalReading is { } reading)
            {
                // The settings keep 10 to 130; the run only finishes on a reading of 10 or more.
                _settings.FullPedal = Math.Min(reading, 130);
                _saveSettings();
                Detach();
                Say($"Pedal calibrated: full pedal reads {_settings.FullPedal.Value.ToString("0.0", CultureInfo.InvariantCulture)} °PVS.");
                return;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
        else if (run.Stage == RunStage.Cancelled)
        {
            var lost = run.Status == "Link lost";
            Detach();
            Say(lost ? "The link to the car was lost, so the test stopped." : null, problem: lost);
        }
        else if (run.Stage != _lastStage)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        _lastStage = run.Stage;
    }

    private RunStage _lastStage;

    private void Detach()
    {
        if (_run is { } run) run.Changed -= OnRunChanged;
        _run = null;
        _lastStage = RunStage.Waiting;
    }

    private void Say(string? notice, bool problem = false)
    {
        Notice = notice;
        NoticeIsProblem = problem && notice is not null;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
