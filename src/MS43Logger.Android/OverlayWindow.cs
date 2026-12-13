using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.OS;
using Android.Views;
using Android.Widget;
using MS43Logger.Mobile;

[assembly: Android.App.UsesPermission(Android.Manifest.Permission.SystemAlertWindow)]

namespace MS43Logger.Android;

/// <summary>
/// The strip over other apps: up to four readings on top of whatever is in front (CarPlay) while the car is connected
/// and MS43 Tuner is not on screen. A reading outside its limits is red, one approaching a limit is amber, and the
/// strip says which in words. Drag it to
/// move it (the place is kept), tap it to open the app, hold it to hide it until the app has been opened again. It
/// redraws twice a second. Android must allow "display over other apps" first.
/// </summary>
internal sealed class OverlayWindow
{
    private readonly Context _context;
    private readonly CarApp _app;
    private readonly IWindowManager _windows;
    private readonly Handler _main = new(Looper.MainLooper!);
    private LinearLayout? _view;
    private WindowManagerLayoutParams? _params;
    private TextView? _warning;
    private readonly List<(TextView Value, TextView Unit)> _cells = new();
    private string? _builtFor;
    private bool _dismissed;
    private bool _ticking;

    public OverlayWindow(Context context, CarApp app)
    {
        _context = context;
        _app = app;
        _windows = context.GetSystemService(Context.WindowService).JavaCast<IWindowManager>()!;
    }

    /// <summary>Whether Android lets the app draw over others.</summary>
    public bool Allowed => global::Android.Provider.Settings.CanDrawOverlays(_context);

    /// <summary>The app came to the front: a hidden strip may show again next time.</summary>
    public void AppOpened() => _dismissed = false;

    /// <summary>Shows, refreshes or removes the strip as the link, the setting, the permission and the screen say.</summary>
    public void Sync()
    {
        var link = _app.Link.State;
        var wanted = _app.Settings.ShowOverlay && !_app.InFront && !_dismissed && Allowed
            && link is LinkState.Connected or LinkState.Reconnecting && _app.Settings.OverlayChannels.Count > 0;
        if (!wanted)
        {
            Remove();
            return;
        }

        var ids = _app.Settings.OverlayChannels;
        var key = string.Join(',', ids) + (Ui.IsDay ? "|day" : "|night");
        if (_view is null || key != _builtFor) Build(key);
        Refresh();
        if (!_ticking)
        {
            _ticking = true;
            _main.PostDelayed(Tick, 500);
        }
    }

    private void Tick()
    {
        _ticking = false;
        if (_view is not null) Sync();
    }

    private void Build(string key)
    {
        Remove();
        _builtFor = key;
        var c = _context;
        var content = OverlayStrip.Build(_app.Channels, _app.Settings.OverlayChannels, null, _app.Watch);
        var column = Ui.Column(c);
        column.Background = Ui.Box(c, Ui.Frame, 12, Ui.ButtonEdge);
        column.SetPadding(Ui.Dp(c, 6), Ui.Dp(c, 6), Ui.Dp(c, 6), Ui.Dp(c, 6));
        column.ContentDescription = "MS43 Tuner readings. Tap to open the app.";

        var row = Ui.Row(c);
        _cells.Clear();
        for (var i = 0; i < content.Cells.Count; i++)
        {
            if (i > 0) row.AddView(Ui.Rule(c, vertical: true), new LinearLayout.LayoutParams(Math.Max(1, Ui.Dp(c, 1)), Ui.Dp(c, 40)));
            var cell = Ui.Column(c);
            cell.SetPadding(Ui.Dp(c, 12), Ui.Dp(c, 2), Ui.Dp(c, 12), Ui.Dp(c, 2));
            cell.SetMinimumWidth(Ui.Dp(c, 92));
            cell.AddView(Ui.Text(c, content.Cells[i].Title, 12, Ui.Ink2));
            var line = Ui.Row(c);
            line.SetGravity(GravityFlags.Bottom);
            var value = Ui.Number(c, "n/a", 26, Ui.Ink1);
            line.AddView(value, Ui.Wrap(c, 4));
            var unit = Ui.Text(c, content.Cells[i].Unit, 12, Ui.Ink3);
            unit.SetPadding(0, 0, 0, Ui.Dp(c, 4));
            line.AddView(unit, Ui.Wrap(c));
            cell.AddView(line);
            row.AddView(cell, Ui.Wrap(c));
            _cells.Add((value, unit));
        }
        column.AddView(row, Ui.Wrap(c));
        _warning = Ui.Text(c, string.Empty, 13, Ui.Warn, bold: true);
        _warning.SetPadding(Ui.Dp(c, 12), Ui.Dp(c, 4), Ui.Dp(c, 12), Ui.Dp(c, 2));
        _warning.Visibility = ViewStates.Gone;
        column.AddView(_warning, Ui.Wrap(c));

        var metrics = c.Resources!.DisplayMetrics!;
        _params = new WindowManagerLayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent,
            WindowManagerTypes.ApplicationOverlay, WindowManagerFlags.NotFocusable | WindowManagerFlags.LayoutNoLimits, Format.Translucent)
        {
            Gravity = GravityFlags.Top | GravityFlags.Start,
            // By default at the top right, under the head unit's status bar.
            X = _app.Settings.OverlayX ?? Math.Max(0, metrics.WidthPixels - Ui.Dp(c, 12 + 12 + 116 * content.Cells.Count)),
            Y = _app.Settings.OverlayY ?? Ui.Dp(c, 34),
        };
        Touch(column);
        try
        {
            _windows.AddView(column, _params);
            _view = column;
        }
        catch (Java.Lang.Exception)
        {
            // Android withdrew the permission between the check and the call: no strip.
            _view = null;
        }
    }

    private void Refresh()
    {
        if (_view is null) return;
        var link = _app.Link;
        var live = link.State == LinkState.Connected;
        var content = OverlayStrip.Build(_app.Channels, _app.Settings.OverlayChannels, link.LastSample, _app.Watch);
        for (var i = 0; i < _cells.Count && i < content.Cells.Count; i++)
        {
            var (value, _) = _cells[i];
            var cell = content.Cells[i];
            if (value.Text != cell.Value) value.Text = cell.Value;
            var none = cell.Value == "n/a";
            value.Typeface = none ? Ui.UiFace : cell.Breach && live ? Ui.DataBold : Ui.Data;
            value.SetTextSize(global::Android.Util.ComplexUnitType.Sp, none ? 16 : 26);
            value.SetTextColor(none || !live ? Ui.Ink3 : cell.Breach ? Ui.Warn : cell.Near ? Ui.Caution : Ui.Ink1);
        }

        // A lost link is said in words too; a warning takes that line while the link is up.
        var said = !live ? "Reconnecting to the car…" : content.Warning ?? content.Caution;
        var amber = live && content.Warning is null && content.Caution is not null;
        if (_warning is not null)
        {
            if (_warning.Text != (said ?? string.Empty)) _warning.Text = said ?? string.Empty;
            _warning.SetTextColor(!live ? Ui.Ink2 : amber ? Ui.Caution : Ui.Warn);
            _warning.Visibility = said is null ? ViewStates.Gone : ViewStates.Visible;
        }
        _view.Background = Ui.Box(_context, Ui.Frame, 12, live && content.Warning is not null ? Ui.Warn : amber ? Ui.Caution : Ui.ButtonEdge);
    }

    private void Remove()
    {
        if (_view is null) return;
        try { _windows.RemoveView(_view); } catch (Java.Lang.Exception) { }
        _view = null;
        _cells.Clear();
        _warning = null;
    }

    /// <summary>A drag moves the strip and keeps its place; a tap opens the app; a hold hides the strip.</summary>
    private void Touch(View view)
    {
        var slop = ViewConfiguration.Get(_context)!.ScaledTouchSlop;
        float downX = 0, downY = 0;
        int startX = 0, startY = 0;
        var moved = false;
        var held = false;
        Action hold = () =>
        {
            held = true;
            _dismissed = true;
            Remove();
            Toast.MakeText(_context, "Hidden until you open MS43 Tuner again.", ToastLength.Short)!.Show();
        };
        view.Touch += (_, e) =>
        {
            e.Handled = true;
            if (e.Event is not { } motion || _params is null || _view is null) return;
            switch (motion.ActionMasked)
            {
                case MotionEventActions.Down:
                    (downX, downY, startX, startY, moved, held) = (motion.RawX, motion.RawY, _params.X, _params.Y, false, false);
                    _main.PostDelayed(hold, 700);
                    break;
                case MotionEventActions.Move:
                    if (!moved && Math.Abs(motion.RawX - downX) < slop && Math.Abs(motion.RawY - downY) < slop) break;
                    moved = true;
                    _main.RemoveCallbacks(hold);
                    var metrics = _context.Resources!.DisplayMetrics!;
                    _params.X = Math.Clamp(startX + (int)(motion.RawX - downX), 0, Math.Max(0, metrics.WidthPixels - _view.Width));
                    _params.Y = Math.Clamp(startY + (int)(motion.RawY - downY), 0, Math.Max(0, metrics.HeightPixels - _view.Height));
                    _windows.UpdateViewLayout(_view, _params);
                    break;
                case MotionEventActions.Up:
                    _main.RemoveCallbacks(hold);
                    if (held) break;
                    if (moved)
                    {
                        (_app.Settings.OverlayX, _app.Settings.OverlayY) = (_params.X, _params.Y);
                        _app.SaveSettings();
                    }
                    else
                    {
                        _context.StartActivity(new Intent(_context, typeof(MainActivity)).AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop));
                    }
                    break;
                case MotionEventActions.Cancel:
                    _main.RemoveCallbacks(hold);
                    break;
            }
        };
    }
}
