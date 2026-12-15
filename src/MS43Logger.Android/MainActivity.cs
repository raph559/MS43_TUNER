using System.Globalization;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Hardware.Usb;
using Android.OS;
using Android.Views;
using Android.Widget;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// The one screen: a header (the app mark, the tabs Live, Fun, Live tuning, Performance and Faults, the log, Connect or
/// the link's dot, Settings) over the chosen page. Plugging the K+DCAN cable in opens the app (through
/// <see cref="SetupActivity"/>) and connects. Connect is the primary button until the link is up; then a pill takes its
/// place, a green dot and "Connected" (amber and "Reconnecting" while the link is lost), and a tap on it shows the rate
/// and Disconnect. On a narrow screen (a phone held upright) the tabs move to a bar along the bottom, within the
/// thumb's reach, and the log joins Disconnect in the pill's sheet, the pill saying "Logging" while it runs. Turning
/// the phone builds the screen again for its new shape, on the page it was on.
/// </summary>
[Activity(Label = "@string/app_name", Exported = false, LaunchMode = LaunchMode.SingleTask,
    ScreenOrientation = ScreenOrientation.User, WindowSoftInputMode = SoftInput.AdjustResize | SoftInput.StateHidden,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Keyboard
        | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode | ConfigChanges.Density | ConfigChanges.SmallestScreenSize)]
public sealed class MainActivity : Activity
{
    private enum Page { Live, Fun, Tuning, Performance, Faults, Settings }

    private const string LayoutKey = "live_layout";
    private CarApp _app = null!;
    private LivePage _live = null!;
    private FunPage _fun = null!;
    private TuningPage _tuning = null!;
    private PerformancePage _performance = null!;
    private SettingsPage _settings = null!;
    private FaultsPage _faults = null!;
    private GearDrawable _gear = null!;
    private ImageButton _settingsButton = null!;
    private View _warnBanner = null!, _warnStripe = null!;
    private TextView _warnText = null!;
    private FrameLayout _content = null!;
    private MarkView _mark = null!;
    private View _banner = null!, _bannerStripe = null!;
    private TextView _bannerText = null!;
    private Button _connect = null!, _log = null!, _edit = null!, _reset = null!, _arrange = null!;
    private View _linkSpot = null!;
    private TextView _linkWord = null!;
    private global::Android.Graphics.Drawables.GradientDrawable _linkDot = null!, _linkHalo = null!;
    private bool? _dotGood;
    private readonly Dictionary<Page, Tab> _tabs = new();
    private ISharedPreferences _prefs = null!;
    private readonly Handler _ui = new(Looper.MainLooper!);
    private bool _resumed;
    private Page _page = Page.Live;
    private static Page? _reopen;
    private LinkState? _styledFor;
    private bool _narrow;
    private (int Width, int Height) _builtFor;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        // The XDF first: the app is built on it. Without one (it was never chosen), the way in asks for it.
        if (!File.Exists(SetupActivity.DefinitionPath(this)))
        {
            base.OnCreate(savedInstanceState);
            StartActivity(new Intent(this, typeof(SetupActivity)));
            Finish();
            return;
        }
        // The theme next: the views take its tokens as they are built.
        _app = CarApp.Get(this);
        Ui.Apply(_app.Settings.IsDay);
        SetTheme(Ui.IsDay ? Resource.Style.AppThemeDay : Resource.Style.AppTheme);
        base.OnCreate(savedInstanceState);
        ApplyScreenOn();

        var root = Ui.Column(this);
        root.SetBackgroundColor(Ui.Pane);
        var shape = Resources!.Configuration!;
        _builtFor = (shape.ScreenWidthDp, shape.ScreenHeightDp);
        _narrow = Ui.Narrow(this);

        // The header. At this width the wordmark gives way to the tabs, as on the PC below 1280 px; the mark stays.
        // Narrow, the tabs are in the bottom bar instead, and the header keeps the mark, the link and Settings.
        var bar = Ui.Row(this);
        bar.SetBackgroundColor(Ui.Frame);
        bar.SetPadding(Ui.Dp(this, 6), 0, Ui.Dp(this, 8), 0);
        // The mark takes back to Live, the app's main page, from any tab: a 48 dp target around the 26 dp mark.
        _mark = new MarkView(this);
        var markHit = new FrameLayout(this) { Clickable = true, Focusable = true, ContentDescription = "MS43 Tuner: back to Live" };
        markHit.AddView(_mark, new FrameLayout.LayoutParams(Ui.Dp(this, 26), Ui.Dp(this, 26), GravityFlags.Center));
        markHit.Background = Ui.Pressable(this, global::Android.Graphics.Color.Transparent, 8);
        markHit.Click += (_, _) => Show(Page.Live);
        bar.AddView(markHit, Ui.Sized(this, 48, 52, 2));
        // Below the head unit's width "Live tuning" is "Tuning", so a phone on its side keeps every tab in view.
        var tuningTitle = Ui.Wide(this) ? "Live tuning" : "Tuning";
        var tabs = new[] { (Page.Live, "Live"), (Page.Fun, "Fun"), (Page.Tuning, tuningTitle), (Page.Performance, "Performance"), (Page.Faults, "Faults") };
        foreach (var (page, title) in tabs)
        {
            var tab = new Tab(this, title, () => Show(page), bottom: _narrow);
            if (!_narrow) bar.AddView(tab.View, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.MatchParent));
            _tabs[page] = tab;
        }

        // The rate is in Settings and in the link pill's sheet (FYT's status bar shows the app icon, not the rate): the header keeps the room for the tabs.
        bar.AddView(new View(this), Ui.Weight(1));

        _arrange = Ui.Button(this, "Dials", () => _live.ChooseArrangement());
        _arrange.ContentDescription = "Choose the dial arrangement";
        bar.AddView(_arrange, Ui.Wrap(this, 6));
        _reset = Ui.Button(this, "Reset", () => _live.Reset(), Ui.ButtonKind.Quiet);
        _reset.ContentDescription = "Reset the Live layout";
        bar.AddView(_reset, Ui.Wrap(this, 2));
        _edit = Ui.Button(this, "Edit", () => SetEditing(!_live.IsEditing), Ui.ButtonKind.Quiet);
        _edit.ContentDescription = "Edit the Live layout";
        bar.AddView(_edit, Ui.Wrap(this, 6));
        _log = Ui.Button(this, "Start log", ToggleLog);
        if (!_narrow) bar.AddView(_log, Ui.Wrap(this, 6));
        _connect = Ui.Button(this, "Connect", ToggleConnect, Ui.ButtonKind.Primary);
        bar.AddView(_connect, Ui.Wrap(this, 2));
        // The link while it is up: a pill with a dot and its word ("Connected", "Reconnecting") where Connect was;
        // Disconnect is one tap further, in its sheet. The dot carries a soft ring of its own colour, so it reads as a
        // lamp and not as a bullet; it does not pulse.
        _linkHalo = new global::Android.Graphics.Drawables.GradientDrawable();
        _linkHalo.SetShape(global::Android.Graphics.Drawables.ShapeType.Oval);
        _linkDot = new global::Android.Graphics.Drawables.GradientDrawable();
        _linkDot.SetShape(global::Android.Graphics.Drawables.ShapeType.Oval);
        var lamp = new global::Android.Graphics.Drawables.LayerDrawable([_linkHalo, _linkDot]);
        lamp.SetLayerInset(1, Ui.Dp(this, 3), Ui.Dp(this, 3), Ui.Dp(this, 3), Ui.Dp(this, 3));
        var dot = new View(this) { Background = lamp };
        _linkWord = Ui.Text(this, "Connected", 15, Ui.Ink1);
        _linkWord.Typeface = Ui.UiBold;
        _linkWord.SetSingleLine(true);
        var spot = Ui.Row(this);
        spot.Clickable = true;
        spot.Focusable = true;
        spot.Visibility = ViewStates.Gone;
        spot.SetGravity(GravityFlags.CenterVertical);
        spot.Background = Ui.Pressable(this, Ui.ButtonFill, 22, Ui.ButtonEdge);
        spot.SetPadding(Ui.Dp(this, 12), 0, Ui.Dp(this, 16), 0);
        spot.AddView(dot, Ui.Sized(this, 14, 14, 9));
        spot.AddView(_linkWord, Ui.Wrap(this));
        spot.Click += (_, _) => ShowLink();
        _linkSpot = spot;
        bar.AddView(spot, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 44)) { MarginEnd = Ui.Dp(this, 6) });
        _gear = new GearDrawable(Ui.Dp(this, 22)) { Ink = Ui.Ink2 };
        _settingsButton = Ui.IconButton(this, _gear, "Settings", () => Show(Page.Settings));
        bar.AddView(_settingsButton, Ui.Sized(this, 52, 52));
        // The row scrolls sideways rather than clip a control when the system's text is set large.
        var header = new HorizontalScrollView(this) { FillViewport = true, HorizontalScrollBarEnabled = false };
        header.SetBackgroundColor(Ui.Frame);
        header.AddView(bar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.MatchParent));
        root.AddView(header, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, Ui.Short(this) ? 56 : 68)));
        root.AddView(Ui.Rule(this));

        var (banner, bannerText) = Ui.Banner(this, warning: true);
        _banner = banner;
        _bannerStripe = banner.GetChildAt(0)!;
        _bannerText = bannerText;
        root.AddView(banner, Ui.Full(this));

        // What is outside its warning limits, in words, on every tab.
        var (warn, warnText) = Ui.Banner(this, warning: true);
        _warnBanner = warn;
        _warnStripe = warn.GetChildAt(0)!;
        _warnText = warnText;
        _warnBanner.Visibility = ViewStates.Gone;
        root.AddView(warn, Ui.Full(this));

        _content = new FrameLayout(this);
        root.AddView(_content, Ui.Weight(1, horizontal: false));
        if (_narrow)
        {
            // The tabs along the bottom, evenly spread, each as tall as a finger needs.
            root.AddView(Ui.Rule(this));
            var nav = Ui.Row(this);
            nav.SetBackgroundColor(Ui.Frame);
            foreach (var (page, _) in tabs) nav.AddView(_tabs[page].View, Ui.Weight(1));
            root.AddView(nav, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 58)));
        }
        SetContentView(Ui.ClearOfSystemBars(this, root));

        _prefs = GetSharedPreferences("ms43", FileCreationMode.Private)!;
        var channels = _app.Channels;
        var layout = LiveLayout.Load(_prefs.GetString(LayoutKey, null), channels.Select(channel => channel.Id));
        _live = new LivePage(this, channels, layout, () => _prefs.Edit()!.PutString(LayoutKey, layout.Save())!.Apply(),
            _app.Watch, () => _app.Settings.ShowPeaks) { EditRequested = on => { if (on != _live!.IsEditing) SetEditing(on); } };
        _fun = new FunPage(this, _app.Fun);
        _tuning = new TuningPage(this, _app);
        _performance = new PerformancePage(this, _app.Perf);
        _faults = new FaultsPage(this, _app.Faults);
        // A new theme builds the screen again, on the page it was changed from.
        _settings = new SettingsPage(this, _app, () => { ApplyScreenOn(); _app.ShowService(); }, () => { _reopen = Page.Settings; Recreate(); });
        _app.Faults.Changed += OnFaultsChanged;
        _app.Link.Changed += OnLinkChanged;
        _app.Fun.Changed += OnFunChanged;
        _app.Perf.Changed += OnPerfChanged;
        Show(_reopen ?? Page.Live);
        _reopen = null;
        UpdateBar();
        _app.ConnectIfCable();
        AskForNotifications();
    }

    /// <summary>
    /// Android 13 and later show the notification of the link running behind other apps only once it is allowed: asked
    /// once, when that setting is on. A refusal is kept; the link runs either way.
    /// </summary>
    private void AskForNotifications()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || !_app.Settings.RunInBackground) return;
        const string permission = "android.permission.POST_NOTIFICATIONS";
        if (CheckSelfPermission(permission) == Permission.Granted || _prefs.GetBoolean("asked_notifications", false)) return;
        _prefs.Edit()!.PutBoolean("asked_notifications", true)!.Apply();
        RequestPermissions([permission], 1);
    }

    /// <summary>The phone was turned (or the window resized): the screen is built again for its shape, on the same page.</summary>
    public override void OnConfigurationChanged(global::Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        if (_app is null || (newConfig.ScreenWidthDp, newConfig.ScreenHeightDp) == _builtFor) return;
        _reopen = _page;
        Recreate();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent?.Action == LinkService.OpenLive) Show(Page.Live);
        _app.ConnectIfCable(plugged: intent?.Action == UsbManager.ActionUsbDeviceAttached);
    }

    private bool _pendingShown;

    /// <summary>Android's file picker answers here: a recovery image to add.</summary>
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == RecoveryDialog.PickRequest && resultCode == Result.Ok) RecoveryDialog.Picked(this, data?.Data);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (!_resumed)
        {
            _resumed = true;
            _ui.Post(Redraw);
        }
        _app.SetInFront(true);
        // A write that did not finish: the ECU waits in its boot block, so the card that finishes it comes up.
        if (!_pendingShown && _app.Write.State != PermanentWriteState.Working)
        {
            if (_app.Write.PendingFull is not null)
            {
                _pendingShown = true;
                _ui.Post(() => RecoveryDialog.Show(this, _app));
            }
            else if (_app.Write.Pending is not null)
            {
                _pendingShown = true;
                _ui.Post(() => PermanentDialog.Show(this, _app));
            }
        }
        if (_page == Page.Settings) _settings.Refresh();
        if (_page == Page.Tuning) _tuning.Opened();
        _app.ConnectIfCable();
    }

    protected override void OnPause()
    {
        _resumed = false;
        // Behind another app the map is not looked at: the ECU's watch on it stops.
        _tuning.Hidden();
        // Not while the theme is being applied: the screen is back at once.
        if (!IsChangingConfigurations && _reopen is null) _app.SetInFront(false);
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        if (_app is null)
        {
            base.OnDestroy();
            return;
        }
        _app.Link.Changed -= OnLinkChanged;
        _app.Fun.Changed -= OnFunChanged;
        _app.Perf.Changed -= OnPerfChanged;
        _app.Faults.Changed -= OnFaultsChanged;
        base.OnDestroy();
    }

    private void ApplyScreenOn()
    {
        if (_app.Settings.KeepScreenOn) Window!.AddFlags(WindowManagerFlags.KeepScreenOn);
        else Window!.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    /// <summary>Edit mode for the Live layout: the places are outlined, Edit reads Done, Dials and Reset show in place of the log.</summary>
    private void SetEditing(bool editing)
    {
        _live.SetEditing(editing);
        _edit.Text = editing ? "Done" : "Edit";
        Ui.Style(this, _edit, editing ? Ui.ButtonKind.Primary : Ui.ButtonKind.Quiet);
        ShowHeaderButtons();
        _styledFor = null;
        UpdateBar();
    }

    private void ShowHeaderButtons()
    {
        var editing = _live.IsEditing;
        static ViewStates When(bool on) => on ? ViewStates.Visible : ViewStates.Gone;
        _edit.Visibility = When(_page == Page.Live);
        _arrange.Visibility = When(editing);
        _reset.Visibility = When(editing);
        _log.Visibility = When(!editing);
        _settingsButton.Visibility = When(!editing);
        _styledFor = null;
    }

    private void Show(Page page)
    {
        if (page != Page.Live && _live.IsEditing) SetEditing(false);
        if (page != Page.Tuning) _tuning.Hidden();
        _page = page;
        _content.RemoveAllViews();
        _content.AddView(page switch { Page.Fun => _fun.View, Page.Tuning => _tuning.View, Page.Performance => _performance.View, Page.Faults => _faults.View, Page.Settings => _settings.View, _ => _live.View });
        foreach (var (key, tab) in _tabs) tab.Select(key == page);
        _gear.Ink = page == Page.Settings ? Ui.Ink1 : Ui.Ink2;
        ShowHeaderButtons();
        if (page == Page.Fun) _fun.Refresh();
        if (page == Page.Tuning) _tuning.Opened();
        if (page == Page.Performance) _performance.Invalidate();
        if (page == Page.Settings) _settings.Refresh();
        if (page == Page.Faults) _faults.Opened(_app.Link.State == LinkState.Connected);
        _styledFor = null;
        UpdateBar();
    }

    // Five redraws a second while the screen is in front; the samples arrive faster and are only read here.
    private void Redraw()
    {
        if (!_resumed) return;
        // The automatic theme follows the clock: the screen is built again in the other theme, on the page it was on.
        if (_app.Settings.IsDay != Ui.IsDay && !_live.IsEditing)
        {
            _reopen = _page;
            Recreate();
            return;
        }
        ShowSample();
        if (_page == Page.Performance) _performance.Refresh();
        if (_page == Page.Settings) _settings.ShowLink();
        UpdateBar();
        _ui.PostDelayed(Redraw, 200);
    }

    private void ShowSample()
    {
        var link = _app.Link;
        var sample = link.State is LinkState.Connected or LinkState.Reconnecting ? link.LastSample : null;
        var live = link.State == LinkState.Connected;
        if (_page == Page.Live)
        {
            _live.SetRevLimit(_app.Fun.FlashedRevLimit);
            _live.Refresh(sample, live);
        }
        _mark.Show(live ? _app.Perf.LastFrame?.Rpm : null);
    }

    private void OnLinkChanged(object? sender, EventArgs e)
    {
        ShowSample();
        if (_page == Page.Performance) _performance.Invalidate();
        if (_page == Page.Settings) _settings.Refresh();
        UpdateBar();
    }

    private void OnFunChanged(object? sender, EventArgs e)
    {
        if (_page == Page.Fun) _fun.Refresh();
        if (_page == Page.Tuning) _tuning.Refresh();
    }

    private void OnFaultsChanged(object? sender, EventArgs e)
    {
        if (_page == Page.Faults) _faults.Refresh();
    }

    private void OnPerfChanged(object? sender, EventArgs e)
    {
        if (_page == Page.Performance) _performance.Invalidate();
    }

    private void UpdateBar()
    {
        var link = _app.Link;
        var connected = link.State == LinkState.Connected;

        var logging = link.IsLogging;
        _log.Text = logging ? "Stop log" : "Start log";
        _log.Enabled = logging || connected;

        // One primary button on the screen: Connect until the link is up; while the layout is edited, Done is.
        // Narrow, the header has room for Dials, Reset and Done only while the layout is edited: the link steps aside.
        var up = link.State is LinkState.Connected or LinkState.Reconnecting;
        var linkAside = _narrow && _live.IsEditing;
        _connect.Visibility = up || linkAside ? ViewStates.Gone : ViewStates.Visible;
        _linkSpot.Visibility = up && !linkAside ? ViewStates.Visible : ViewStates.Gone;
        var word = !connected ? "Reconnecting" : _narrow && logging ? "Logging" : "Connected";
        if (up && (_dotGood != connected || _linkWord.Text != word))
        {
            _dotGood = connected;
            var colour = connected ? Ui.Good : Ui.Caution;
            _linkDot.SetColor(colour);
            _linkHalo.SetColor(global::Android.Graphics.Color.Argb(70, colour.R, colour.G, colour.B));
            _linkWord.Text = word;
            _linkSpot.ContentDescription = !connected ? "Reconnecting to the car. Tap for Disconnect."
                : _narrow ? $"{word} to the car. Tap for the rate, the log and Disconnect." : "Connected to the car. Tap for the rate and Disconnect.";
        }
        if (_styledFor != link.State)
        {
            _styledFor = link.State;
            _connect.Text = up ? "Disconnect" : link.State == LinkState.Connecting ? "Connecting…" : "Connect";
            _connect.Enabled = link.State != LinkState.Connecting;
            Ui.Style(this, _connect, up ? Ui.ButtonKind.Quiet : _live.IsEditing ? Ui.ButtonKind.Secondary : Ui.ButtonKind.Primary);
        }

        // A banner for what needs reading: a failure (warning stripe) or a note; plain states stay in the header.
        var plain = link.StatusText is "Not connected." or "Disconnected." or "Connected" or "Connecting…";
        var editing = _live.IsEditing;
        _banner.Visibility = plain && !editing ? ViewStates.Gone : ViewStates.Visible;
        var notice = editing ? "Tap a reading to change it, its scale or its warning limits. Hold one and drop it on another to swap them. Dials changes the arrangement. It is all saved as you go." : link.StatusText;
        if (_bannerText.Text != notice) _bannerText.Text = notice;
        _bannerStripe.SetBackgroundColor(!editing && link.IsProblem ? Ui.Warn : Ui.Edge);

        // Readings outside their limits, named: two at most, then how many more.
        // Those past a limit first (Warn stripe); with none, those approaching one (Caution stripe).
        var warnings = connected ? _app.Watch.Warnings(_app.Channels) : [];
        var named = warnings.Count > 0 ? warnings : connected ? _app.Watch.Cautions(_app.Channels) : [];
        var said = named.Count == 0 ? string.Empty
            : string.Join("   ·   ", named.Take(2)) + (named.Count > 2 ? $"   ·   and {named.Count - 2} more" : string.Empty);
        if (_warnText.Text != said) _warnText.Text = said;
        _warnStripe.SetBackgroundColor(warnings.Count > 0 ? Ui.Warn : Ui.Caution);
        _warnBanner.Visibility = named.Count == 0 ? ViewStates.Gone : ViewStates.Visible;
    }

    /// <summary>The link's sheet, from its dot: what it is doing, and Disconnect.</summary>
    private void ShowLink()
    {
        var link = _app.Link;
        if (link.State is not (LinkState.Connected or LinkState.Reconnecting)) return;
        var actions = new List<SheetAction>();
        // Narrow, the log has no button in the header: it is started and stopped here.
        if (_narrow && (link.IsLogging || link.State == LinkState.Connected))
            actions.Add(new SheetAction(link.IsLogging ? "Stop log" : "Start log", ToggleLog,
                link.IsLogging ? $"{link.LogRows} rows so far" : "A CSV file in the logs folder"));
        actions.Add(new SheetAction("Disconnect", ToggleConnect, Danger: true));
        Sheet.Show(this, link.State == LinkState.Connected ? "Connected to the car" : "Reconnecting to the car", actions, _app.LinkLine);
    }

    private void ToggleConnect()
    {
        if (_app.Link.State is LinkState.Connected or LinkState.Reconnecting) _app.Disconnect();
        else _app.Connect();
        UpdateBar();
    }

    private void ToggleLog()
    {
        if (_app.Link.IsLogging)
        {
            var path = _app.Link.LogPath;
            var rows = _app.Link.LogRows;
            _app.Link.StopLog();
            Toast.MakeText(this, $"{Path.GetFileName(path)} saved with {rows} rows", ToastLength.Long)!.Show();
        }
        else if (_app.Link.StartLog() is { } problem)
        {
            Toast.MakeText(this, problem, ToastLength.Long)!.Show();
        }
        UpdateBar();
    }

    /// <summary>
    /// A text tab, as tall as its bar: selected is Ink1 and bolder, with an Ink1 line on the edge that meets the page
    /// (the header's bottom edge; the bottom bar's top edge). A bottom tab shares the width evenly and shrinks its label
    /// to fit rather than cut it.
    /// </summary>
    private sealed class Tab
    {
        private readonly TextView _label;
        private readonly View _underline;

        public Tab(Context context, string text, Action onClick, bool bottom = false)
        {
            // A column as wide as its label: the line takes the label's width, not the bar's.
            var column = new LinearLayout(context) { Orientation = global::Android.Widget.Orientation.Vertical, Clickable = true, Focusable = true, ContentDescription = text };
            column.Background = Ui.Pressable(context, global::Android.Graphics.Color.Transparent, 0);
            column.Click += (_, _) => onClick();
            _label = Ui.Text(context, text, bottom ? 14 : 16, Ui.Ink2);
            _label.Gravity = GravityFlags.Center;
            // One line; a bottom tab uses MaxLines, since a single-line (sideways-scrolling) label is never shrunk to fit.
            if (bottom) _label.SetMaxLines(1);
            else _label.SetSingleLine(true);
            _underline = new View(context);
            _underline.SetBackgroundColor(Ui.Ink1);
            var line = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(context, 2));
            if (bottom)
            {
                _label.SetPadding(Ui.Dp(context, 2), 0, Ui.Dp(context, 2), 0);
                _label.SetAutoSizeTextTypeUniformWithConfiguration(7, 14, 1, (int)global::Android.Util.ComplexUnitType.Sp);
                line.LeftMargin = line.RightMargin = Ui.Dp(context, 14);
                column.AddView(_underline, line);
                column.AddView(_label, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
            }
            else
            {
                _label.SetPadding(Ui.Dp(context, 12), Ui.Dp(context, 2), Ui.Dp(context, 12), 0);
                _label.SetMinWidth(Ui.Dp(context, 60));
                column.AddView(_label, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, 0, 1));
                column.AddView(_underline, line);
            }
            View = column;
        }

        public LinearLayout View { get; }

        public void Select(bool selected)
        {
            _label.SetTextColor(selected ? Ui.Ink1 : Ui.Ink2);
            _label.Typeface = selected ? Ui.UiBold : Ui.UiFace;
            _underline.Visibility = selected ? ViewStates.Visible : ViewStates.Invisible;
        }
    }
}
