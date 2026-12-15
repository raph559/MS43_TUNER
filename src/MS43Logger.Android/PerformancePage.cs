using System.Globalization;
using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using MS43Logger.Core.Performance;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The Performance tab: the tests in a rail on the left, with Results under them; on the right the chosen test (what it
/// waits for, the run with its progress, chart and knock bars, then its figures and Save result), the saved results,
/// one result, or two results compared. The screen's one primary button is the next step: Arm, Save calibration, Save
/// result, Compare. The page is built again when what it shows changes; while a test runs only its readings are
/// refreshed, on the screen's timer. On a narrow screen (a phone held upright) the rail is a picker over the page, and
/// rows that sit side by side on a wider screen stack.
/// </summary>
internal sealed class PerformancePage
{
    private readonly Activity _activity;
    private readonly PerfController _perf;
    private readonly Dictionary<string, RailRow> _rail = new();
    private readonly RailRow? _resultsRow;
    private readonly Picker? _testPicker;
    private readonly bool _narrow;
    private readonly LinearLayout _detail;
    private readonly ScrollView _scroll;
    private readonly HashSet<string> _ticked = new();
    private PerfTestEntry? _entry = PerfController.Tests[0];
    private string? _openFile;
    private (string One, string Two)? _comparing;
    private string? _built;
    private string? _traceKey;
    private int _version;

    // The parts of a run view the timer refreshes.
    private TextView? _status, _elapsed, _reading, _captured;
    private LinearLayout? _checks;
    private ProgressView? _progress;
    private ChartView? _liveChart;
    private KnockView? _knock;
    private Button? _compare;

    public PerformancePage(Activity activity, PerfController perf)
    {
        _activity = activity;
        _perf = perf;
        var c = activity;
        _narrow = Ui.Narrow(c);
        var root = _narrow ? Ui.Column(c) : Ui.Row(c);
        root.SetGravity(GravityFlags.Top);
        root.SetBackgroundColor(Ui.Pane);

        if (_narrow)
        {
            // The tests and Results as a picker on the Frame band; a running test says so in its line.
            var band = Ui.Row(c);
            band.SetBackgroundColor(Ui.Frame);
            band.SetPadding(Ui.Dp(c, 12), Ui.Dp(c, 8), Ui.Dp(c, 12), Ui.Dp(c, 8));
            _testPicker = new Picker(activity, "Test", index => Select(index < PerfController.Tests.Count ? PerfController.Tests[index] : null));
            _testPicker.Button.ContentDescription = "Choose the test, or Results";
            band.AddView(_testPicker.Button, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1));
            root.AddView(band, Ui.Full(c));
            root.AddView(Ui.Rule(c));
            _detail = Ui.Column(c);
            _detail.SetPadding(Ui.Dp(c, 16), Ui.Dp(c, 16), Ui.Dp(c, 16), Ui.Dp(c, 28));
            _scroll = new ScrollView(c) { FillViewport = true };
            _scroll.AddView(_detail);
            root.AddView(_scroll, Ui.Weight(1, horizontal: false));
            View = root;
            Refresh();
            return;
        }

        var rail = Ui.Column(c);
        rail.SetBackgroundColor(Ui.Frame);
        rail.SetPadding(0, Ui.Dp(c, 4), 0, Ui.Dp(c, 8));
        string? group = null;
        foreach (var entry in PerfController.Tests)
        {
            if (entry.Group != group)
            {
                group = entry.Group;
                rail.AddView(GroupLabel(c, group));
            }
            var row = new RailRow(c, entry.Title, () => Select(entry));
            rail.AddView(row.View, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 52)));
            _rail[entry.Spec.Preset] = row;
        }
        rail.AddView(GroupLabel(c, "Saved"));
        _resultsRow = new RailRow(c, "Results", () => Select(null));
        rail.AddView(_resultsRow.View, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 52)));
        var railScroll = new ScrollView(c) { FillViewport = true };
        railScroll.SetBackgroundColor(Ui.Frame);
        railScroll.AddView(rail);
        root.AddView(railScroll, new LinearLayout.LayoutParams(Ui.Dp(c, Ui.Wide(c) ? 264 : 212), ViewGroup.LayoutParams.MatchParent));
        root.AddView(Ui.Rule(c, vertical: true));

        _detail = Ui.Column(c);
        _detail.SetPadding(Ui.Dp(c, 24), Ui.Dp(c, 18), Ui.Dp(c, 24), Ui.Dp(c, 28));
        _scroll = new ScrollView(c) { FillViewport = true };
        _scroll.AddView(_detail);
        root.AddView(_scroll, Ui.Weight(1));
        View = root;
        Refresh();
    }

    public View View { get; }

    // The comparison table's value and unit columns, tighter when narrow so the label keeps a share.
    private int Column => _narrow ? 72 : 96;
    private int UnitColumn => _narrow ? 40 : 52;

    private static TextView GroupLabel(Context c, string text)
    {
        var label = Ui.Text(c, text, 13, Ui.Ink3);
        label.SetPadding(Ui.Dp(c, 20), Ui.Dp(c, 12), 0, Ui.Dp(c, 4));
        return label;
    }

    private void Select(PerfTestEntry? entry)
    {
        _version++;
        _perf.Dismiss();
        _entry = entry;
        _openFile = null;
        _comparing = null;
        _traceKey = null;
        Refresh();
        _scroll.ScrollTo(0, 0);
    }

    /// <summary>The controller said something changed (a run's stage, a notice, the saved results): build again at the next refresh.</summary>
    public void Invalidate()
    {
        _version++;
        Refresh();
    }

    /// <summary>Builds the page again when what it shows changed, then refreshes the running test's readings.</summary>
    public void Refresh()
    {
        var run = _perf.Run;
        var lines = new List<string>();
        foreach (var entry in PerfController.Tests)
        {
            var mine = run is not null && run.Spec.Preset == entry.Spec.Preset;
            var state = !mine ? string.Empty : run!.Stage switch
            {
                RunStage.Waiting => "Armed",
                RunStage.Running => "Running",
                RunStage.Finished => "Finished",
                _ => string.Empty,
            };
            if (_rail.TryGetValue(entry.Spec.Preset, out var row))
                row.Show(state, ReferenceEquals(entry, _entry), true, mine && run!.Stage is RunStage.Waiting or RunStage.Running);
            lines.Add(state.Length > 0 ? $"{entry.Title} · {state}" : $"{entry.Group}: {entry.Title}");
        }
        _resultsRow?.Show(string.Empty, _entry is null, true, false);
        lines.Add("Saved results");
        _testPicker?.Show(lines, _entry is null ? lines.Count - 1 : PerfController.Tests.ToList().IndexOf(_entry));

        var shown = _entry is { } chosen && run is not null && run.Spec.Preset == chosen.Spec.Preset ? run : null;
        var key = _entry is { } test
            ? $"test|{_perf.SpecOf(test.Spec)}|{shown?.Stage.ToString() ?? "idle"}|{shown?.Outcome is not null}|{_perf.WhyNot(test.Spec)}|{_perf.Notice}|{_traceKey}|{_version}"
            : _comparing is { } pair ? $"compare|{pair.One}|{pair.Two}|{_traceKey}"
            : _openFile is { } file ? $"result|{file}|{_traceKey}"
            : $"results|{_version}";
        if (key != _built)
        {
            _built = key;
            Build(shown);
        }
        if (shown is not null) Update(shown);
    }

    private void Build(PerfRun? run)
    {
        var c = _activity;
        _detail.RemoveAllViews();
        (_status, _elapsed, _reading, _captured, _checks, _progress, _liveChart, _knock, _compare) = (null, null, null, null, null, null, null, null, null);

        if (_perf.Notice is { } notice && (_entry is not null || (_openFile is null && _comparing is null)))
        {
            var (banner, text) = Ui.Banner(c, _perf.NoticeIsProblem ? Ui.Warn : Ui.Edge);
            text.Text = notice;
            _detail.AddView(banner, Ui.Full(c));
            _detail.AddView(new View(c), new LinearLayout.LayoutParams(1, Ui.Dp(c, 14)));
        }

        if (_entry is { } entry)
        {
            if (run is null) BuildIdle(entry);
            else if (run.Outcome is { } outcome) BuildFinished(run, outcome);
            else BuildRunning(entry, run);
        }
        else if (_comparing is { } pair) BuildComparison(pair.One, pair.Two);
        else if (_openFile is { } file) BuildResult(file);
        else BuildResults();
    }

    // ---- a test, not armed ----

    private void BuildIdle(PerfTestEntry entry)
    {
        var c = _activity;
        // The test as it will be armed: a pull may run over a band of the owner's own.
        var spec = _perf.SpecOf(entry.Spec);
        var ownBand = _perf.HasOwnBand(entry.Spec);
        _detail.AddView(Ui.Text(c, entry.Title, 22, Ui.Ink1, bold: true));
        _detail.AddView(Ui.Text(c, ownBand ? $"Over your own band, {Whole(spec.StartRpm)} to {Whole(spec.EndRpm)} rpm" : entry.Summary, 14, Ui.Ink2), Ui.Full(c, 6));
        var how = Ui.Text(c, How(spec), 15, Ui.Ink1);
        how.SetLineSpacing(Ui.Dp(c, 4), 1);
        _detail.AddView(how, Ui.Full(c, 16));

        var why = _perf.WhyNot(spec);
        var arm = Ui.Button(c, entry.Spec.Kind is PerfTestKind.Pedal or PerfTestKind.SpeedCalibration or PerfTestKind.LinkTest ? "Start" : "Arm",
            () => { _perf.Arm(_perf.SpecOf(entry.Spec)); Refresh(); }, Ui.ButtonKind.Primary);
        arm.Enabled = why is null;
        _detail.AddView(arm, Ui.Wrap(c, 0, 18));
        if (why is not null) _detail.AddView(Ui.Text(c, why, 14, Ui.Ink2), Ui.Full(c, 10));

        if (spec.Kind is PerfTestKind.Pull or PerfTestKind.KnockCheck)
        {
            // Narrow: the label over the two fields, Set and Usual band under them.
            var band = Ui.Row(c);
            if (_narrow) _detail.AddView(Ui.Text(c, "Engine speed", 16, Ui.Ink1), Ui.Full(c, 22));
            else band.AddView(Ui.Text(c, "Engine speed", 16, Ui.Ink1), Ui.Sized(c, 150, -1));
            var from = Ui.NumberField(c, signed: false);
            from.Text = Whole(spec.StartRpm);
            from.ContentDescription = "The band's start, in rpm";
            band.AddView(from, Ui.Sized(c, 104, 52, 10));
            band.AddView(Ui.Text(c, "to", 15, Ui.Ink2), Ui.Wrap(c, 10));
            var to = Ui.NumberField(c, signed: false);
            to.Text = Whole(spec.EndRpm);
            to.ContentDescription = "The band's end, in rpm";
            band.AddView(to, Ui.Sized(c, 104, 52, 8));
            band.AddView(Ui.Text(c, "rpm", 13, Ui.Ink3), Ui.Wrap(c, 14));
            var bandButtons = _narrow ? Ui.Row(c) : band;
            bandButtons.AddView(Ui.Button(c, "Set", () =>
            {
                HideKeyboard(from);
                if (_perf.SetBand(entry.Spec, from.Text, to.Text) is { } problem) Toast.MakeText(_activity, problem, ToastLength.Long)!.Show();
                Refresh();
            }), Ui.Wrap(c, 6));
            if (ownBand) bandButtons.AddView(Ui.Button(c, "Usual band", () => { _perf.ClearBand(entry.Spec); Refresh(); }, Ui.ButtonKind.Quiet), Ui.Wrap(c));
            _detail.AddView(band, Ui.Full(c, _narrow ? 8 : 22));
            if (_narrow) _detail.AddView(bandButtons, Ui.Full(c, 8));
            _detail.AddView(Ui.Text(c, "The time and the power are measured over this band. Two runs over different bands are compared over the part they share.",
                13, Ui.Ink3), Ui.Full(c, 6));
        }

        if (PerfController.HasBaseline(entry.Spec))
        {
            // The saved run drawn dashed behind this one while it records: the newest of this test unless another is picked.
            var choices = _perf.BaselinesFor(entry.Spec);
            var row = Ui.Row(c);
            if (_narrow) _detail.AddView(Ui.Text(c, "Compare against", 16, Ui.Ink1), Ui.Full(c, 22));
            else row.AddView(Ui.Text(c, "Compare against", 16, Ui.Ink1), Ui.Sized(c, 150, -1));
            var picker = new Picker(_activity, "Compare against", index =>
            {
                _perf.SetBaseline(entry.Spec, index == 0 ? null : choices[index - 1].FileName);
                Refresh();
            });
            var chosen = _perf.BaselineOf(entry.Spec);
            picker.Show(["None", .. choices.Select(header => $"{header.Name}  ·  {header.Headline}")],
                chosen is null ? 0 : 1 + choices.ToList().FindIndex(header => header.FileName == chosen.FileName));
            picker.Button.Enabled = choices.Count > 0;
            row.AddView(picker.Button, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1));
            _detail.AddView(row, Ui.Full(c, _narrow ? 8 : 22));
            _detail.AddView(Ui.Text(c, choices.Count > 0
                ? "Its engine speed is drawn dashed behind this run, so being ahead or behind shows at once."
                : "Save a run of this test and the next one is drawn against it.", 13, Ui.Ink3), Ui.Full(c, 6));
        }

        if (entry.Spec.Kind == PerfTestKind.Pedal)
        {
            _detail.AddView(Ui.Text(c, _perf.PedalText, 14, Ui.Ink2), Ui.Full(c, 18));
        }
        else if (entry.Spec.Kind == PerfTestKind.SpeedCalibration)
        {
            var lines = _perf.CalibrationLines();
            _detail.AddView(Ui.Text(c, lines.Count == 0 ? "No gear is calibrated yet." : "Saved calibration", 14, Ui.Ink2), Ui.Full(c, 18));
            foreach (var line in lines) _detail.AddView(Ui.Number(c, line, 16, Ui.Ink1), Ui.Full(c, 6));
        }
    }

    private static string How(PerfTestSpec spec) => spec.Kind switch
    {
        PerfTestKind.Pull or PerfTestKind.KnockCheck =>
            $"Drive in {PerfController.Ordinal(spec.Gear ?? 0)} gear below {Whole(spec.StartRpm - 200)} rpm with the pedal released, then floor it and hold it to {Whole(spec.EndRpm)} rpm. The time runs from {Whole(spec.StartRpm)} rpm.",
        PerfTestKind.RollOn =>
            $"Hold a steady speed in {PerfController.Ordinal(spec.Gear ?? 0)} gear a little below {Whole(spec.StartKmh)} km/h, then floor it and hold it to {Whole(spec.EndKmh)} km/h.",
        PerfTestKind.StandingStart => "Stop for a second, then set off. The run ends when you lift; it gives every time it reached, up to 200 km/h.",
        PerfTestKind.Pedal => "Ignition on, engine off: press the pedal fully and hold it for 2 s. Full throttle in every test is a share of this reading.",
        PerfTestKind.SpeedCalibration => "Hold a steady speed above 50 km/h for 3 s in each gear you want. A GPS speed, if you have one, corrects the speedometer.",
        PerfTestKind.LinkTest => "Leave the car parked or idling for 30 s. It measures how many samples a second the cable gives.",
        _ => string.Empty,
    };

    // ---- armed or running ----

    private void BuildRunning(PerfTestEntry entry, PerfRun run)
    {
        var c = _activity;
        var heading = Ui.Row(c);
        heading.AddView(Ui.Text(c, entry.Title, 22, Ui.Ink1, bold: true), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        heading.AddView(Ui.Button(c, "Cancel", () => { _perf.Cancel(); Refresh(); }), Ui.Wrap(c));
        _detail.AddView(heading, Ui.Full(c));
        _status = Ui.Text(c, run.Status, 17, Ui.Ink1);
        _detail.AddView(_status, Ui.Full(c, 10));

        if (run.Spec.Kind == PerfTestKind.Pedal)
        {
            _reading = Ui.Number(c, "n/a", 56, Ui.Ink1);
            _detail.AddView(_reading, Ui.Full(c, 18));
            _detail.AddView(Ui.Text(c, "°PVS, the highest reading so far", 13, Ui.Ink3), Ui.Full(c, 2));
        }
        else if (run.Spec.Kind != PerfTestKind.SpeedCalibration)
        {
            var line = Ui.Row(c);
            _elapsed = Ui.Number(c, "0.00", 48, Ui.Ink1);
            line.AddView(_elapsed, Ui.Wrap(c, 6));
            line.AddView(Ui.Text(c, "s", 15, Ui.Ink3), Ui.Wrap(c, 28));
            _reading = Ui.Number(c, "n/a", 28, Ui.Ink1);
            line.AddView(_reading, Ui.Wrap(c, 6));
            line.AddView(Ui.Text(c, "rpm", 14, Ui.Ink3), Ui.Wrap(c));
            _detail.AddView(line, Ui.Full(c, 14));
            _progress = new ProgressView(c);
            _detail.AddView(_progress, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 6)) { TopMargin = Ui.Dp(c, 8) });
        }

        // What the test waits for while it waits; once a pull runs, its chart takes that place.
        var timed = run.Spec.Kind is not (PerfTestKind.Pedal or PerfTestKind.SpeedCalibration or PerfTestKind.LinkTest);
        if (!timed || run.Stage == RunStage.Waiting)
        {
            _checks = Ui.Column(c);
            _detail.AddView(_checks, Ui.Full(c, 14));
        }

        if (run.Spec.Kind == PerfTestKind.SpeedCalibration)
        {
            _captured = Ui.Number(c, string.Empty, 16, Ui.Ink1);
            _captured.SetSingleLine(false);
            _captured.SetLineSpacing(Ui.Dp(c, 6), 1);
            _detail.AddView(_captured, Ui.Full(c, 14));
            _detail.AddView(Ui.Text(c, "GPS correction, optional: type both speeds read at the same moment.", 14, Ui.Ink2), Ui.Full(c, 18));
            var gps = Ui.NumberField(c, signed: false);
            gps.Hint = "GPS";
            var speedo = Ui.NumberField(c, signed: false);
            speedo.Hint = "Speedometer";
            var fields = Ui.Row(c);
            // Narrow, the two fields share the width.
            fields.AddView(gps, _narrow ? new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 6) } : Ui.Sized(c, 150, 52, 8));
            fields.AddView(Ui.Text(c, "km/h", 13, Ui.Ink3), Ui.Wrap(c, _narrow ? 12 : 20));
            fields.AddView(speedo, _narrow ? new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 6) } : Ui.Sized(c, 150, 52, 8));
            fields.AddView(Ui.Text(c, "km/h", 13, Ui.Ink3), Ui.Wrap(c));
            _detail.AddView(fields, Ui.Full(c, 10));
            _detail.AddView(Ui.Button(c, "Save calibration", () =>
            {
                if (_perf.SaveCalibration(gps.Text, speedo.Text) is { } problem) Toast.MakeText(_activity, problem, ToastLength.Long)!.Show();
                Refresh();
            }, Ui.ButtonKind.Primary), Ui.Wrap(c, 0, 14));
            return;
        }

        if (!timed || run.Stage == RunStage.Waiting) return;
        _liveChart = new ChartView(c);
        _detail.AddView(_liveChart, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 200)) { TopMargin = Ui.Dp(c, 14) });
        if (run.Spec.Kind is PerfTestKind.Pull or PerfTestKind.KnockCheck)
        {
            _detail.AddView(Ui.Text(c, "Knock retard per cylinder, full bar at 4 °CRK", 13, Ui.Ink3), Ui.Full(c, 14));
            _knock = new KnockView(c);
            _detail.AddView(_knock, new LinearLayout.LayoutParams(Ui.Dp(c, 300), Ui.Dp(c, 84)) { TopMargin = Ui.Dp(c, 6) });
        }
    }

    private void Update(PerfRun run)
    {
        var c = _activity;
        var live = run.Stage == RunStage.Running;
        if (_status is not null && _status.Text != run.Status) _status.Text = run.Status;
        _progress?.Show(run.Progress, live);
        if (_elapsed is not null) _elapsed.Text = run.Elapsed.ToString("0.00", CultureInfo.InvariantCulture);
        if (_reading is not null)
        {
            var value = run.Spec.Kind == PerfTestKind.Pedal ? run.PedalReading : run.Rpm;
            _reading.Text = value is { } v ? v.ToString(run.Spec.Kind == PerfTestKind.Pedal ? "0.0" : "0", CultureInfo.InvariantCulture) : "n/a";
        }
        if (_captured is not null)
        {
            var lines = _perf.CalibrationLines(run.Captured);
            _captured.Text = lines.Count == 0 ? "No gear captured yet." : "Captured\n" + string.Join("\n", lines);
        }
        if (_checks is not null)
        {
            var checks = run.Checks;
            if (_checks.ChildCount != checks.Count)
            {
                _checks.RemoveAllViews();
                foreach (var _ in checks) _checks.AddView(new CheckRow(c).View, Ui.Full(c, 2));
            }
            for (var i = 0; i < checks.Count; i++) ((CheckRow)_checks.GetChildAt(i)!.Tag!).Show(checks[i]);
        }
        if (_liveChart is not null)
        {
            var band = run.Spec is { StartRpm: { } from, EndRpm: { } to } ? (from, to) : (0d, 8000d);
            // Seconds to the baseline's length or 5 s, then in whole 5 s steps.
            var baseline = _perf.BaselineTrace(run.Spec);
            var length = baseline?.Points.Max(p => p.T) ?? 0;
            var span = Math.Max(Math.Max(5, Math.Ceiling(length)), Math.Ceiling(run.Elapsed / 5) * 5);
            _liveChart.Show(run.Live.Select(p => (p.T, p.Rpm)).ToArray(), baseline?.Points.Select(p => (p.T, p.Rpm)).ToArray(), "s", "rpm",
                "This run", baseline is null ? null : $"Baseline: {baseline.Value.Name}", live: live, xRange: (0, span), yRange: band);
        }
        _knock?.Show(run.Knock, live);
    }

    /// <summary>A ready check: a square that fills when it is met, its name, and its live reading on the right.</summary>
    private sealed class CheckRow : Java.Lang.Object
    {
        private readonly Context _context;
        private readonly View _mark;
        private readonly TextView _label, _detail;
        private bool? _met;

        public CheckRow(Context c)
        {
            _context = c;
            var row = Ui.Row(c);
            row.SetMinimumHeight(Ui.Dp(c, 34));
            _mark = new View(c);
            row.AddView(_mark, Ui.Sized(c, 12, 12, 12));
            _label = Ui.Text(c, string.Empty, 15, Ui.Ink1);
            row.AddView(_label, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            _detail = Ui.Number(c, string.Empty, 15, Ui.Ink2);
            row.AddView(_detail, Ui.Wrap(c));
            row.Tag = this;
            View = row;
        }

        public LinearLayout View { get; }

        public void Show(ReadyCheck check)
        {
            if (_label.Text != check.Label) _label.Text = check.Label;
            if (_detail.Text != check.Detail) _detail.Text = check.Detail;
            if (_met == check.Met) return;
            _met = check.Met;
            _mark.Background = check.Met ? Ui.Box(_context, Ui.Ink1, 2) : Ui.Box(_context, global::Android.Graphics.Color.Transparent, 2, Ui.Edge);
            _mark.ContentDescription = check.Met ? "met" : "not met";
            _label.SetTextColor(check.Met ? Ui.Ink1 : Ui.Ink2);
        }
    }

    // ---- finished ----

    private void BuildFinished(PerfRun run, RunOutcome outcome)
    {
        var c = _activity;
        _detail.AddView(Ui.Text(c, run.Spec.ShortName, 22, Ui.Ink1, bold: true));
        _detail.AddView(Ui.Text(c, run.Status, 15, Ui.Ink2), Ui.Full(c, 6));
        var headline = Ui.Number(c, outcome.Figures.Headline, 32, Ui.Ink1);
        headline.SetSingleLine(false);
        _detail.AddView(headline, Ui.Full(c, 12));

        var save = Ui.Row(c);
        var name = Ui.TextField(c, _perf.DefaultName);
        name.EditorAction += (_, e) => { if (e.ActionId == ImeAction.Done) HideKeyboard(name); };
        save.AddView(name, new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 8) });
        save.AddView(Ui.Button(c, "Save result", () => { HideKeyboard(name); _perf.SaveResult(name.Text); Refresh(); }, Ui.ButtonKind.Primary), Ui.Wrap(c, 8));
        save.AddView(Ui.Button(c, "Discard", () => { _perf.Discard(); Refresh(); }, Ui.ButtonKind.Quiet), Ui.Wrap(c));
        _detail.AddView(save, Ui.Full(c, 14));
        AddFigures(outcome.Figures, stored: false, headline: false);
    }

    /// <summary>The headline, the flags, the figures in two columns and the chart of one trace with its picker.</summary>
    private void AddFigures(RunFigures figures, bool stored, bool headline = true)
    {
        var c = _activity;
        if (headline)
        {
            var line = Ui.Number(c, figures.Headline, 32, Ui.Ink1);
            line.SetSingleLine(false);
            _detail.AddView(line, Ui.Full(c, 12));
        }
        AddFlags(figures.Flags);
        var shown = figures.Figures.Where(figure => figure.Value is not null).ToArray();
        // Two figures a line; narrow, one.
        var per = _narrow ? 1 : 2;
        for (var i = 0; i < shown.Length; i += per)
        {
            var pair = Ui.Row(c);
            pair.AddView(FigureCell(shown[i]), Ui.Weight(1));
            if (per == 2) pair.AddView(i + 1 < shown.Length ? FigureCell(shown[i + 1]) : new View(c), Ui.Weight(1));
            _detail.AddView(pair, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 40)) { TopMargin = i == 0 ? Ui.Dp(c, 12) : 0 });
            _detail.AddView(Ui.Rule(c));
        }
        AddChart(figures, null, null, null);
    }

    /// <summary>Invalid is a failure (Warn), a note is a note (Edge), the rest is a doubt (Caution): a stripe beside the words.</summary>
    private void AddFlags(IEnumerable<RunFlag> flags)
    {
        foreach (var flag in flags)
        {
            var (banner, text) = Ui.Banner(_activity, flag.Severity switch { FlagSeverity.Invalid => Ui.Warn, FlagSeverity.Info => Ui.Edge, _ => Ui.Caution });
            text.Text = flag.Message;
            _detail.AddView(banner, Ui.Full(_activity, 8));
        }
    }

    /// <summary>One trace of a run with the picker that chooses it; with <paramref name="other"/>, both runs on one chart, A solid over B dashed.</summary>
    private void AddChart(RunFigures figures, RunFigures? other, string? labelA, string? labelB)
    {
        var c = _activity;
        var traces = figures.Traces.Where(trace => trace.X.Count > 1).ToArray();
        if (traces.Length == 0)
        {
            if (other is not null) _detail.AddView(Ui.Text(c, "These runs have no curve to draw.", 14, Ui.Ink2), Ui.Full(c, 12));
            return;
        }
        var trace = traces.FirstOrDefault(t => t.Key == _traceKey) ?? traces[0];
        var picker = new Picker(_activity, "Chart", index => { _traceKey = traces[index].Key; Refresh(); });
        picker.Show(traces.Select(t => t.Label).ToArray(), Array.IndexOf(traces, trace));
        _detail.AddView(picker.Button, new LinearLayout.LayoutParams(Ui.Dp(c, 320), Ui.Dp(c, 52)) { TopMargin = Ui.Dp(c, 16) });
        var chart = new ChartView(c);
        var b = other?.Traces.FirstOrDefault(t => t.Key == trace.Key);
        chart.Show(Points(trace), b is null ? null : Points(b), trace.XUnit, trace.YUnit, labelA, b is null ? null : labelB);
        _detail.AddView(chart, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, other is null ? 240 : 300)) { TopMargin = Ui.Dp(c, 8) });
    }

    private static (double X, double Y)[] Points(Trace trace) => trace.X.Zip(trace.Y, (x, y) => (x, y)).ToArray();

    private LinearLayout FigureCell(Figure figure)
    {
        var c = _activity;
        var cell = Ui.Row(c);
        cell.SetPadding(0, 0, Ui.Dp(c, 16), 0);
        var label = Ui.Text(c, figure.Label, 14, Ui.Ink2);
        label.SetSingleLine(true);
        label.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
        cell.AddView(label, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        cell.AddView(Ui.Number(c, Value(figure.Value, figure.Decimals), 18, Ui.Ink1), Ui.Wrap(c, 6));
        cell.AddView(Ui.Text(c, figure.Unit, 13, Ui.Ink3), Ui.Sized(c, 44, -1));
        return cell;
    }

    // ---- saved results ----

    private void BuildResults()
    {
        var c = _activity;
        var results = _perf.Results();
        _ticked.IntersectWith(results.Select(header => header.FileName));
        var heading = Ui.Row(c);
        heading.AddView(Ui.Text(c, "Results", 22, Ui.Ink1, bold: true), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _compare = Ui.Button(c, "Compare", () =>
        {
            if (_ticked.Count != 2) return;
            var files = _ticked.ToArray();
            _comparing = (files[0], files[1]);
            _traceKey = null;
            Refresh();
            _scroll.ScrollTo(0, 0);
        }, Ui.ButtonKind.Primary);
        _compare.Enabled = _ticked.Count == 2;
        heading.AddView(_compare, Ui.Wrap(c));
        _detail.AddView(heading, Ui.Full(c));

        if (results.Count == 0)
        {
            _detail.AddView(Ui.Text(c, "No saved runs yet. Finish a test and save it, and it is listed here.", 15, Ui.Ink2), Ui.Full(c, 14));
            return;
        }

        _detail.AddView(Ui.Text(c, "Tick two runs to compare them. Tap a run to open it.", 14, Ui.Ink2), Ui.Full(c, 6));
        _detail.AddView(new View(c), new LinearLayout.LayoutParams(1, Ui.Dp(c, 10)));
        int[][] states = [[global::Android.Resource.Attribute.StateChecked], []];
        foreach (var header in results)
        {
            _detail.AddView(Ui.Rule(c));
            var row = Ui.Row(c);
            var tick = new CheckBox(c) { Checked = _ticked.Contains(header.FileName), ContentDescription = $"Compare {header.Name}" };
            tick.ButtonTintList = new ColorStateList(states, [Ui.Ink1, Ui.Edge]);
            tick.CheckedChange += (_, e) =>
            {
                if (e.IsChecked) _ticked.Add(header.FileName); else _ticked.Remove(header.FileName);
                if (_compare is not null) _compare.Enabled = _ticked.Count == 2;
            };
            row.AddView(tick, Ui.Sized(c, 52, 52));
            var names = Ui.Column(c);
            names.Clickable = true;
            names.Focusable = true;
            names.Background = Ui.Pressable(c, global::Android.Graphics.Color.Transparent, 8);
            names.SetPadding(Ui.Dp(c, 6), Ui.Dp(c, 8), Ui.Dp(c, 6), Ui.Dp(c, 8));
            names.AddView(Ui.Text(c, header.Name.Length > 0 ? header.Name : header.FileName, 16, Ui.Ink1));
            var sub = Ui.Number(c, $"{header.Headline}  ·  {When(header.Created)}{(header.Complete ? string.Empty : "  ·  incomplete")}", 13, Ui.Ink3);
            names.AddView(sub, Ui.Full(c, 3));
            names.Click += (_, _) => { _openFile = header.FileName; _traceKey = null; Refresh(); _scroll.ScrollTo(0, 0); };
            row.AddView(names, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            _detail.AddView(row, Ui.Full(c));
        }
        _detail.AddView(Ui.Rule(c));
    }

    private void BuildResult(string file)
    {
        var c = _activity;
        var back = Ui.Button(c, "Back to the list", () => { _openFile = null; Refresh(); }, Ui.ButtonKind.Quiet);
        back.SetPadding(0, 0, Ui.Dp(c, 12), 0);
        _detail.AddView(back, Ui.Wrap(c));
        if (_perf.Load(file) is not { } result)
        {
            _detail.AddView(Ui.Text(c, _perf.Notice ?? "This result cannot be opened.", 15, Ui.Ink2), Ui.Full(c, 10));
            return;
        }

        _detail.AddView(Ui.Text(c, result.Name.Length > 0 ? result.Name : file, 22, Ui.Ink1, bold: true), Ui.Full(c, 4));
        _detail.AddView(Ui.Text(c, $"{result.Spec.ShortName}  ·  {When(result.Created)}{(result.Complete ? string.Empty : "  ·  incomplete")}", 14, Ui.Ink2), Ui.Full(c, 6));
        AddFigures(_perf.FiguresOf(result), stored: true);
        var actions = Ui.Row(c);
        actions.AddView(Ui.Button(c, "Rename…", () =>
        {
            var name = Ui.TextField(c, "Name");
            name.Text = result.Name;
            name.SetSelection(name.Text?.Length ?? 0);
            var holder = new FrameLayout(c);
            holder.SetPadding(Ui.Dp(c, 20), Ui.Dp(c, 8), Ui.Dp(c, 20), 0);
            holder.AddView(name, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 52)));
            new AlertDialog.Builder(_activity)
                .SetTitle("Rename the saved run")!
                .SetView(holder)!
                .SetPositiveButton("Rename", (_, _) => { HideKeyboard(name); if (_perf.Rename(file, name.Text)) _version++; else Toast.MakeText(_activity, _perf.Notice ?? "Not renamed.", ToastLength.Long)!.Show(); _built = null; Refresh(); })!
                .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
                .Show();
        }), Ui.Wrap(c, 8));
        actions.AddView(Ui.Button(c, "Delete…", () =>
            new AlertDialog.Builder(_activity)
                .SetTitle($"Delete “{result.Name}”?")!
                .SetMessage("The saved run is removed from this device. This cannot be undone.")!
                .SetPositiveButton("Delete", (_, _) => { if (_perf.Delete(file)) _openFile = null; Refresh(); })!
                .SetNegativeButton("Keep", (IDialogInterfaceOnClickListener?)null)!
                .Show()), Ui.Wrap(c));
        _detail.AddView(actions, Ui.Full(c, 18));
    }

    private void BuildComparison(string one, string two)
    {
        var c = _activity;
        var back = Ui.Button(c, "Back to the list", () => { _comparing = null; Refresh(); }, Ui.ButtonKind.Quiet);
        back.SetPadding(0, 0, Ui.Dp(c, 12), 0);
        _detail.AddView(back, Ui.Wrap(c));
        var compared = _perf.Compare(one, two);
        if (compared is null)
        {
            _detail.AddView(Ui.Text(c, _perf.Notice ?? "These two runs cannot be compared.", 15, Ui.Ink2), Ui.Full(c, 10));
            return;
        }
        var (a, b, comparison) = compared.Value;

        _detail.AddView(Ui.Text(c, "A − B", 22, Ui.Ink1, bold: true), Ui.Full(c, 4));
        _detail.AddView(Ui.Text(c, $"A: {a.Name}  ·  {When(a.Created)}", 15, Ui.Ink1), Ui.Full(c, 8));
        _detail.AddView(Ui.Text(c, $"B: {b.Name}  ·  {When(b.Created)}", 15, Ui.Ink2), Ui.Full(c, 4));
        _detail.AddView(Ui.Text(c, "Both recomputed with today's car values and calibration, over the band they share. A is the newer run.", 13, Ui.Ink3), Ui.Full(c, 6));

        foreach (var mismatch in comparison.Mismatches)
        {
            var (banner, text) = Ui.Banner(c, Ui.Caution);
            text.Text = mismatch.Message;
            _detail.AddView(banner, Ui.Full(c, 8));
        }

        // The two curves first: being ahead or behind shows at once. The figures follow.
        AddChart(comparison.A, comparison.B, $"A: {a.Name}", $"B: {b.Name}");

        var head = Ui.Row(c);
        head.AddView(new View(c), new LinearLayout.LayoutParams(0, 1, 1));
        foreach (var title in new[] { "A", "B", "A − B" })
        {
            var cell = Ui.Text(c, title, 13, Ui.Ink3);
            cell.Gravity = GravityFlags.End;
            head.AddView(cell, Ui.Sized(c, Column, -1));
        }
        head.AddView(new View(c), Ui.Sized(c, UnitColumn, 1));
        _detail.AddView(head, Ui.Full(c, 14));
        foreach (var delta in comparison.Deltas.Where(delta => delta.A is not null || delta.B is not null))
        {
            _detail.AddView(Ui.Rule(c));
            var row = Ui.Row(c);
            var label = Ui.Text(c, delta.Label, 14, Ui.Ink2);
            label.SetSingleLine(true);
            label.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            row.AddView(label, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            foreach (var (value, ink, signed) in new[] { (delta.A, Ui.Ink1, false), (delta.B, Ui.Ink2, false), (delta.Delta, Ui.Ink1, true) })
            {
                var cell = Ui.Number(c, Value(value, delta.Decimals, signed), 17, value is null ? Ui.Ink3 : ink, bold: signed && value is not null);
                cell.Gravity = GravityFlags.End;
                row.AddView(cell, Ui.Sized(c, Column, -1));
            }
            var unit = Ui.Text(c, delta.Unit, 13, Ui.Ink3);
            unit.SetPadding(Ui.Dp(c, _narrow ? 4 : 8), 0, 0, 0);
            unit.SetSingleLine(true);
            row.AddView(unit, Ui.Sized(c, UnitColumn, -1));
            _detail.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 40)));
        }
        _detail.AddView(Ui.Rule(c));

        if (comparison.Noise is { } noise)
            _detail.AddView(Ui.Text(c, $"Run-to-run spread of the headline figure on this test: {noise.ToString("0.00", CultureInfo.InvariantCulture)}. A smaller difference than that is noise.", 13, Ui.Ink3), Ui.Full(c, 10));
        else
            _detail.AddView(Ui.Text(c, "With three or more saved runs of this test on one tune, the run-to-run spread is shown here.", 13, Ui.Ink3), Ui.Full(c, 10));

        AddFlags(comparison.A.Flags.Concat(comparison.B.Flags.Where(flag => comparison.A.Flags.All(mine => mine.Code != flag.Code))));
    }

    private static string Value(double? value, int decimals, bool signed = false)
    {
        if (value is not { } v || !double.IsFinite(v)) return "n/a";
        var text = v.ToString("F" + Math.Clamp(decimals, 0, 4), CultureInfo.InvariantCulture);
        return signed && v > 0 ? "+" + text : text;
    }

    private static string Whole(double? value) => value is { } v ? v.ToString("0", CultureInfo.InvariantCulture) : "n/a";

    private static string When(DateTimeOffset time) => time.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture);

    private void HideKeyboard(View view) =>
        (_activity.GetSystemService(Context.InputMethodService) as InputMethodManager)?.HideSoftInputFromWindow(view.WindowToken, HideSoftInputFlags.None);
}
