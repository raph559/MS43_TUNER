using Android.App;
using Android.Content;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// Settings, as rows divided by hairlines: how the app behaves around the cable, the car values the Performance tests
/// use, the calibrations as they stand, and where the app keeps its files. Every change is saved at once. On a narrow
/// screen (a phone held upright) a row's name and caption take the full width and its controls the line under them;
/// a switch stays beside its name.
/// </summary>
internal sealed class SettingsPage
{
    private readonly Activity _activity;
    private readonly CarApp _app;
    private readonly LinearLayout _column;
    private readonly TextView _mass, _tyre, _pedal, _calibration, _cable, _warnings, _drop, _cableTrouble, _overlayLink, _link;
    private readonly Picker _gearbox, _theme;
    private readonly View _themeTimes, _themeTimesRule;
    private readonly EditText _dayFrom, _nightFrom;
    private readonly TextView _overlayReadings, _overlayState;
    private readonly Button _overlayAllow;
    private readonly bool _narrow;

    public SettingsPage(Activity activity, CarApp app, Action applied, Action themeChanged)
    {
        _activity = activity;
        _app = app;
        var c = activity;
        var settings = app.Settings;
        _narrow = Ui.Narrow(c);
        _column = Ui.Column(c);
        var side = _narrow ? 16 : 32;
        _column.SetPadding(Ui.Dp(c, side), Ui.Dp(c, 18), Ui.Dp(c, side), Ui.Dp(c, 32));

        void Changed()
        {
            app.SaveSettings();
            applied();
            Refresh();
        }

        Section("Connection");
        _link = Info("Link");
        Toggle("Connect when the cable is plugged in", "Also when the app opens with the cable already in.", settings.ConnectOnCable, on => { settings.ConnectOnCable = on; Changed(); });
        Toggle("Start a log with every connect", "A CSV file per drive, in the logs folder below.", settings.LogOnConnect, on => { settings.LogOnConnect = on; Changed(); });
        Toggle("Keep the screen on", "While MS43 Tuner is in front.", settings.KeepScreenOn, on => { settings.KeepScreenOn = on; Changed(); });
        Toggle("Keep running behind other apps", "The link, the log and a running test go on while another app (CarPlay, maps) is in front. Android shows a notification meanwhile.",
            settings.RunInBackground, on => { settings.RunInBackground = on; Changed(); });

        Section("Over other apps");
        Toggle("Show readings over other apps", "A small strip on top of other apps (CarPlay, maps) while the car is connected. Drag it to move it, tap it to open MS43 Tuner, hold it to hide it.",
            settings.ShowOverlay, on => { settings.ShowOverlay = on; Changed(); if (on && !app.Overlay.Allowed) AskOverlay(); });
        var allowRow = Row("Android's permission", "Android must allow MS43 Tuner to display over other apps.", stack: true);
        _overlayState = Ui.Text(c, string.Empty, 15, Ui.Ink2);
        allowRow.AddView(_overlayState, Ui.Wrap(c, 12));
        _overlayAllow = Ui.Button(c, "Allow…", AskOverlay);
        allowRow.AddView(_overlayAllow, Ui.Wrap(c));
        var readingsRow = Row("Readings on the strip", "Up to four.", stack: true);
        _overlayReadings = Ui.Text(c, string.Empty, 15, Ui.Ink2);
        _overlayReadings.Gravity = _narrow ? GravityFlags.Start : GravityFlags.End;
        readingsRow.AddView(_overlayReadings, _narrow ? new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 12) } : Ui.Sized(c, 330, -1, 12));
        readingsRow.AddView(Ui.Button(c, "Choose…", () => ChooseOverlay(Changed)), Ui.Wrap(c));

        Section("Display");
        var themeRow = Row("Theme", "Night for the dark, Day for sunlight, or Automatic by the clock. The layout is the same.", stack: true);
        _theme = new Picker(activity, "Theme", index =>
        {
            var before = settings.IsDay;
            settings.Theme = index switch { 1 => "day", 2 => "auto", _ => "night" };
            app.SaveSettings();
            if (settings.IsDay != before) themeChanged();
            else Refresh();
        });
        themeRow.AddView(_theme.Button, Wide220(c));
        var timesRow = Row("Automatic theme", "Day from the first time, Night from the second, on this device's clock.", stack: true);
        _dayFrom = Ui.TextField(c, "07:00");
        _dayFrom.ContentDescription = "Day starts at";
        // Narrow, "Day" and "Night": the caption above already says from when, and the line fits a 360 dp phone.
        timesRow.AddView(Ui.Text(c, _narrow ? "Day" : "Day from", 14, Ui.Ink2), Ui.Wrap(c, 8));
        timesRow.AddView(_dayFrom, Ui.Sized(c, _narrow ? 72 : 92, 52, _narrow ? 10 : 14));
        _nightFrom = Ui.TextField(c, "18:00");
        _nightFrom.ContentDescription = "Night starts at";
        if (_narrow) { Ui.Compact(c, _dayFrom); Ui.Compact(c, _nightFrom); }
        timesRow.AddView(Ui.Text(c, _narrow ? "Night" : "Night from", 14, Ui.Ink2), Ui.Wrap(c, 8));
        timesRow.AddView(_nightFrom, Ui.Sized(c, _narrow ? 72 : 92, 52, 8));
        timesRow.AddView(Ui.Button(c, "Set", () =>
        {
            if (settings.SetThemeTimes(_dayFrom.Text ?? string.Empty, _nightFrom.Text ?? string.Empty) is { } problem)
            {
                Toast.MakeText(_activity, problem, ToastLength.Long)!.Show();
                return;
            }
            (_activity.GetSystemService(Context.InputMethodService) as InputMethodManager)?.HideSoftInputFromWindow(_dayFrom.WindowToken, HideSoftInputFlags.None);
            _timesShown = null;
            app.SaveSettings();
            if (settings.IsDay != Ui.IsDay) themeChanged();
            else Refresh();
        }), Ui.Wrap(c));
        // Narrow, the row is the block over the controls line Row returned.
        _themeTimes = _narrow ? (View)timesRow.Parent! : timesRow;
        _themeTimesRule = _column.GetChildAt(_column.ChildCount - 1)!;
        Toggle("Mark the highest value on dials", "A short mark at each dial's peak. Tap a reading on Live to see its lowest and highest and to reset them.",
            settings.ShowPeaks, on => { settings.ShowPeaks = on; Changed(); });
        _warnings = Info("Warning limits");
        _column.AddView(Ui.Text(c, "Set them on Live: Edit, tap a dial or a row, then Warning limits.", 13, Ui.Ink3), Ui.Full(c, 8));

        Section("Live tuning");
        Toggle("Follow the engine on the grid", "The map scrolls by itself to keep the engine's position in view, except under your finger.",
            settings.FollowEngine, on => { settings.FollowEngine = on; Changed(); });
        Toggle("Mark the cells the engine has been on", "A bar under every cell the engine's position crossed while the Live tuning tab was in front, since the app started. More clears them.",
            settings.MarkVisited, on => { settings.MarkVisited = on; Changed(); });
        Toggle("Mark knock on the ignition maps", "An amber bar under every cell where the ECU took timing back for knock, from the whole drive since the app started: thick where knock started, thin where timing was only still held back, longer for more degrees. More clears them.",
            settings.MarkKnock, on => { settings.MarkKnock = on; Changed(); });
        Info("Kept edits").Text = "Edits to maps and Fun settings are kept when the key goes off, and come back unsent at the next connect. File: " + app.KeptEditsPath;
        var permanentRow = Row("Make my edits permanent", "Writes the edited maps into the ECU's calibration, with a backup on this device first. Also finishes a write that was cut, and restores a backup. Backups: " + app.Write.BackupFolder);
        permanentRow.AddView(Ui.Button(c, "Open…", () => PermanentDialog.Show(_activity, app)), Ui.Wrap(c));
        var recoveryRow = Row("Recovery: write a whole image", "Puts a whole image back into the ECU, program and calibration, to get the car back without the laptop. Only images added here, and only onto the ECU they come from. Images: " + app.Write.RecoveryFolder);
        recoveryRow.AddView(Ui.Button(c, "Open…", () => RecoveryDialog.Show(_activity, app)), Ui.Wrap(c));

        Section("Car, for the Performance tests");
        _mass = Value("Test mass", "The car with its driver, in kg. The power estimate scales with it.", "kg", text => settings.SetMass(text), Changed, signed: false);
        _tyre = Value("Tyre size", "As on the sidewall, for example 225/45 R17.", string.Empty, text => settings.SetTyre(text), Changed, text: true);
        var gearboxRow = Row("Gearbox", "An automatic's converter slips, so its pulls are flagged.", stack: true);
        _gearbox = new Picker(activity, "Gearbox", index => { settings.Automatic = index == 1; Changed(); });
        gearboxRow.AddView(_gearbox.Button, Wide220(c));

        Section("Calibrations");
        _pedal = Info("Pedal");
        _calibration = Info("Speed per engine speed");
        _column.AddView(Ui.Text(c, "Both are made on the Performance tab: the Pedal test and the Speed calibration.", 13, Ui.Ink3), Ui.Full(c, 8));

        Section("About");
        Info("Version").Text = app.Version;
        _column.AddView(Ui.Button(c, "View licenses…", () => Sheet.Show(activity, "Licenses",
        [
            new("MS43 Tuner", () => ShowLicense("MS43 Tuner", "LICENSE")),
            new("Third-party notices", () => ShowLicense("Third-party notices", "NOTICE.md")),
            new("MS43X001 definitions", () => ShowLicense("GNU GPL v3", "LICENSES/GPL-3.0-only.txt"), "GPL v3")
        ])), Ui.Wrap(c, 0, 8));
        _column.AddView(Ui.Button(c, "Support MS43 Tuner on Ko-fi", () =>
        {
            const string page = "https://ko-fi.com/raph559";
            try { _activity.StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(page))); }
            catch (ActivityNotFoundException) { Toast.MakeText(c, page, ToastLength.Long)!.Show(); }
        }), Ui.Wrap(c, 0, 8));
        _cable = Info("Cable");
        _cableTrouble = Info("Last cable trouble");
        _drop = Info("Last link drop");
        _overlayLink = Info("Overlay link");
        Info("Logs").Text = app.Link.LogFolder;
        Info("Saved runs").Text = app.Perf.Store.Folder;
        Info("Flashing").Text = "The calibration, with Make my edits permanent (Live tuning); a whole image for recovery, from the images added under Live tuning. Other bins and firmware changes stay with MS4x Flasher on the laptop.";

        var scroll = new ScrollView(c) { FillViewport = true };
        scroll.SetBackgroundColor(Ui.Pane);
        scroll.AddView(_column);
        View = scroll;
        Refresh();
    }

    public View View { get; }

    private void ShowLicense(string title, string file)
    {
        using var reader = new StreamReader(_activity.Assets!.Open(file));
        new AlertDialog.Builder(_activity).SetTitle(title)!.SetMessage(reader.ReadToEnd())!
            .SetPositiveButton("Close", (IDialogInterfaceOnClickListener?)null)!.Show();
    }

    private string? _timesShown;

    /// <summary>Shows the values as they are now (a calibration may have been made since).</summary>
    public void Refresh()
    {
        var settings = _app.Settings;
        _mass.Text = settings.TestMassKg.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        _tyre.Text = settings.TyreSize;
        _gearbox.Show(["Manual", "Automatic"], settings.Automatic ? 1 : 0);
        _theme.Show(["Night", "Day", "Automatic"], settings.Theme switch { "day" => 1, "auto" => 2, _ => 0 });
        var automatic = settings.Theme == "auto";
        _themeTimes.Visibility = _themeTimesRule.Visibility = automatic ? ViewStates.Visible : ViewStates.Gone;
        // The fields show the saved times, but never over what is being typed.
        var times = settings.DayFrom + settings.NightFrom;
        if (_timesShown != times)
        {
            _timesShown = times;
            _dayFrom.Text = settings.DayFrom;
            _nightFrom.Text = settings.NightFrom;
        }
        var allowed = _app.Overlay.Allowed;
        _overlayState.Text = allowed ? "Allowed" : "Not allowed yet";
        _overlayAllow.Visibility = allowed ? ViewStates.Gone : ViewStates.Visible;
        var titles = settings.OverlayChannels.Select(id => _app.Channels.FirstOrDefault(channel => channel.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Title)
            .OfType<string>().ToArray();
        _overlayReadings.Text = titles.Length == 0 ? "None" : string.Join(", ", titles);
        var limits = _app.Channels.Where(channel => _app.Watch.LimitOf(channel.Id) is not null)
            .Select(channel => $"{channel.Title}: {_app.Watch.LimitText(channel)}").ToArray();
        _warnings.Text = limits.Length == 0 ? "None set." : string.Join("\n", limits);
        _pedal.Text = _app.Perf.PedalText;
        var lines = _app.Perf.CalibrationLines();
        _calibration.Text = lines.Count == 0 ? "No gear is calibrated yet." : string.Join("\n", lines);
        var counters = UsbSerialPort.Counters;
        _cable.Text = (_app.CableText is { } cable ? $"{cable} found" : "No cable found") + (counters.Frames > 0 ? "\n" + counters.Text : string.Empty);
        _cableTrouble.Text = counters.LastTrouble ?? "None since the app started.";
        _overlayLink.Text = _app.Fun.LastStop is { } stop
            ? $"Last stop {stop}\nStarted again {_app.Fun.Restarts} time{(_app.Fun.Restarts == 1 ? string.Empty : "s")} since the app started."
            : "No stop since the app started.";
        _drop.Text = _app.Link.LastDrop ?? "None since the app started.";
        ShowLink();
    }

    /// <summary>The link line, kept current while Settings is in front (the header calls it five times a second).</summary>
    public void ShowLink()
    {
        var text = _app.LinkLine;
        if (_link.Text != text) _link.Text = text;
    }

    /// <summary>Opens Android's "display over other apps" screen for this app; the head unit may name it differently.</summary>
    private void AskOverlay()
    {
        try
        {
            _activity.StartActivity(new Intent(global::Android.Provider.Settings.ActionManageOverlayPermission,
                global::Android.Net.Uri.Parse("package:" + _activity.PackageName)));
        }
        catch (ActivityNotFoundException)
        {
            Toast.MakeText(_activity, "Open Android's settings, Apps, MS43 Tuner, and allow it to display over other apps.", ToastLength.Long)!.Show();
        }
    }

    /// <summary>The strip's readings: any channel, four at most, found by search or by group.</summary>
    private void ChooseOverlay(Action changed) =>
        ChannelChooser.ShowMany(_activity, "Readings on the strip", _app.Channels, _app.Settings.OverlayChannels, OverlayStrip.MaxCells, picked =>
        {
            _app.Settings.OverlayChannels = picked.Select(channel => channel.Id).ToList();
            changed();
        });

    private void Section(string title)
    {
        var c = _activity;
        var label = Ui.Text(c, title, 18, Ui.Ink1, bold: true);
        _column.AddView(label, Ui.Full(c, _column.ChildCount == 0 ? 0 : 28));
        _column.AddView(new View(c), new LinearLayout.LayoutParams(1, Ui.Dp(c, 8)));
        _column.AddView(Ui.Rule(c));
    }

    /// <summary>
    /// A row with its name and a caption on the left; the caller adds the control on the right. With
    /// <paramref name="stack"/> on a narrow screen the controls go on a line under the name instead, and that line is
    /// what is returned.
    /// </summary>
    private LinearLayout Row(string title, string caption, bool stack = false)
    {
        var c = _activity;
        var names = Ui.Column(c);
        names.SetPadding(0, Ui.Dp(c, 8), Ui.Dp(c, 16), Ui.Dp(c, 8));
        names.AddView(Ui.Text(c, title, 16, Ui.Ink1));
        if (caption.Length > 0) names.AddView(Ui.Text(c, caption, 13, Ui.Ink3), Ui.Full(c, 3));
        if (stack && _narrow)
        {
            var block = Ui.Column(c);
            block.AddView(names, Ui.Full(c));
            var controls = Ui.Row(c);
            block.AddView(controls, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Ui.Dp(c, 10) });
            _column.AddView(block, Ui.Full(c));
            _column.AddView(Ui.Rule(c));
            return controls;
        }
        var row = Ui.Row(c);
        row.SetMinimumHeight(Ui.Dp(c, 68));
        row.AddView(names, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _column.AddView(row, Ui.Full(c));
        _column.AddView(Ui.Rule(c));
        return row;
    }

    /// <summary>A picker's place: 220 dp beside its name, or the whole line under it when narrow.</summary>
    private LinearLayout.LayoutParams Wide220(Context c) => _narrow ? new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) : Ui.Sized(c, 220, 52);

    private void Toggle(string title, string caption, bool on, Action<bool> changed)
    {
        var row = Row(title, caption);
        var toggle = Ui.Toggle(_activity, string.Empty);
        toggle.Checked = on;
        toggle.ContentDescription = title;
        toggle.CheckedChange += (_, e) => changed(e.IsChecked);
        row.AddView(toggle, Ui.Wrap(_activity));
    }

    /// <summary>A value with a field to type a new one; a refused entry says why and stays for correction.</summary>
    private TextView Value(string title, string caption, string unit, Func<string, string?> set, Action changed, bool signed = false, bool text = false)
    {
        var c = _activity;
        var row = Row(title, caption, stack: true);
        var reading = Ui.Number(c, string.Empty, 20, Ui.Ink1);
        reading.Gravity = _narrow ? GravityFlags.Start : GravityFlags.End;
        row.AddView(reading, Ui.Sized(c, _narrow ? 96 : 130, -1));
        var units = Ui.Text(c, unit, 13, Ui.Ink3);
        units.SetPadding(Ui.Dp(c, 6), 0, 0, 0);
        row.AddView(units, Ui.Sized(c, 34, -1, 8));
        var input = text ? Ui.TextField(c, "New size") : Ui.NumberField(c, signed);
        if (!text) input.Hint = "New value";
        row.AddView(input, _narrow ? new LinearLayout.LayoutParams(0, Ui.Dp(c, 52), 1) { MarginEnd = Ui.Dp(c, 6) } : Ui.Sized(c, 150, 52, 6));
        void Apply()
        {
            if (set(input.Text ?? string.Empty) is { } problem)
            {
                Toast.MakeText(_activity, problem, ToastLength.Long)!.Show();
                return;
            }
            input.Text = string.Empty;
            (_activity.GetSystemService(Context.InputMethodService) as InputMethodManager)?.HideSoftInputFromWindow(input.WindowToken, HideSoftInputFlags.None);
            changed();
        }
        input.EditorAction += (_, e) => { if (e.ActionId == ImeAction.Done) Apply(); };
        row.AddView(Ui.Button(c, "Set", Apply), Ui.Wrap(c));
        return reading;
    }

    private TextView Info(string title)
    {
        var c = _activity;
        // Narrow, the value goes under its name, so a long path or list keeps the full width.
        var row = _narrow ? Ui.Column(c) : Ui.Row(c);
        row.SetMinimumHeight(Ui.Dp(c, 52));
        var name = Ui.Text(c, title, 16, Ui.Ink1);
        if (_narrow) name.SetPadding(0, Ui.Dp(c, 10), 0, 0);
        row.AddView(name, _narrow ? Ui.Full(c) : Ui.Sized(c, 220, -1));
        var value = Ui.Number(c, string.Empty, 15, Ui.Ink2);
        value.SetSingleLine(false);
        value.SetPadding(0, Ui.Dp(c, _narrow ? 4 : 10), 0, Ui.Dp(c, 10));
        row.AddView(value, _narrow ? Ui.Full(c) : new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
        _column.AddView(row, Ui.Full(c));
        _column.AddView(Ui.Rule(c));
        return value;
    }
}
