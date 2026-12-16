using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Widget;
using MS43Logger.Mobile;

[assembly: UsesPermission(Android.Manifest.Permission.WakeLock)]

namespace MS43Logger.Android;

/// <summary>
/// "Make my edits permanent": the edited maps written into the ECU's calibration (<see cref="PermanentWriteController"/>).
/// One card: what changes, what is left out, the checks ticked live, then the write with its progress. While a write
/// runs the card cannot be closed, the screen stays on and the CPU stays awake. A write that did not finish turns the
/// primary button into Write again; Restore writes the newest backup back. Both ask first.
/// </summary>
internal sealed class PermanentDialog
{
    private readonly Activity _activity;
    private readonly CarApp _app;
    private readonly PermanentWriteController _write;
    private readonly Dialog _dialog;
    private readonly Handler _main = new(Looper.MainLooper!);
    private readonly LinearLayout _changes, _checks;
    private readonly TextView _leftOut, _status, _took;
    private readonly ProgressBar _bar;
    private readonly (LinearLayout View, TextView Text) _banner;
    private readonly Button _primary, _restore, _close;
    private PowerManager.WakeLock? _awake;
    private bool _shown;

    private PermanentDialog(Activity activity, CarApp app)
    {
        _activity = activity;
        _app = app;
        _write = app.Write;
        var c = activity;
        _dialog = new Dialog(activity);
        _dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);

        var card = Ui.Column(c);
        card.Background = Ui.Box(c, Ui.Pane, 14, Ui.ButtonEdge);
        card.SetPadding(Ui.Dp(c, 22), Ui.Dp(c, 20), Ui.Dp(c, 22), Ui.Dp(c, 14));
        card.AddView(Ui.Text(c, "Make my edits permanent", 20, Ui.Ink1, bold: true), Ui.Full(c));
        var intro = Ui.Text(c, "Writes the edited maps into the ECU's calibration, so the car runs them without this app. "
            + "A backup of the calibration is saved on this device first. About 4 minutes, key on, engine off.", 14, Ui.Ink2);
        intro.SetLineSpacing(Ui.Dp(c, 3), 1);
        card.AddView(intro, Ui.Full(c, 6));

        var body = Ui.Column(c);
        body.AddView(Heading(c, "What changes"), Ui.Full(c, 14));
        _changes = Ui.Column(c);
        body.AddView(_changes, Ui.Full(c, 4));
        _leftOut = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        _leftOut.SetLineSpacing(Ui.Dp(c, 3), 1);
        body.AddView(_leftOut, Ui.Full(c, 8));
        body.AddView(Heading(c, "Before writing"), Ui.Full(c, 16));
        _checks = Ui.Column(c);
        body.AddView(_checks, Ui.Full(c, 4));

        _banner = Ui.Banner(c, true);
        body.AddView(_banner.View, Ui.Full(c, 16));
        _status = Ui.Text(c, string.Empty, 15, Ui.Ink1);
        body.AddView(_status, Ui.Full(c, 16));
        _bar = new ProgressBar(c, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal) { Max = 1000, Indeterminate = false };
        _bar.ProgressTintList = global::Android.Content.Res.ColorStateList.ValueOf(Ui.Ink1);
        _bar.ProgressBackgroundTintList = global::Android.Content.Res.ColorStateList.ValueOf(Ui.Track);
        body.AddView(_bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 10)) { TopMargin = Ui.Dp(c, 8) });
        _took = Ui.Number(c, string.Empty, 14, Ui.Ink2);
        body.AddView(_took, Ui.Full(c, 6));

        var scroll = new ScrollView(c) { VerticalScrollBarEnabled = true };
        scroll.AddView(body);
        var screen = c.Resources!.DisplayMetrics!.HeightPixels;
        card.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1) { TopMargin = Ui.Dp(c, 2) });

        // Narrow, the write takes the full width over Restore and Close.
        var narrow = Ui.Narrow(c);
        var buttons = Ui.Row(c);
        _restore = Ui.Button(c, "Restore the backup…", ConfirmRestore, Ui.ButtonKind.Quiet);
        buttons.AddView(_restore, Ui.Wrap(c));
        buttons.AddView(new View(c), new LinearLayout.LayoutParams(0, 1, 1));
        _close = Ui.Button(c, "Close", _dialog.Dismiss, Ui.ButtonKind.Secondary);
        buttons.AddView(_close, Ui.Wrap(c, narrow ? 0 : 10));
        _primary = Ui.Button(c, "Write to the ECU…", ConfirmPrimary, Ui.ButtonKind.Primary);
        if (narrow) card.AddView(_primary, Ui.Full(c, 12));
        else buttons.AddView(_primary, Ui.Wrap(c));
        card.AddView(buttons, Ui.Full(c, narrow ? 6 : 12));

        _dialog.SetContentView(card);
        _dialog.SetCanceledOnTouchOutside(false);
        var window = _dialog.Window!;
        window.SetBackgroundDrawable(new ColorDrawable(global::Android.Graphics.Color.Transparent));
        window.SetLayout(Math.Min(Ui.Dp(c, 720), c.Resources.DisplayMetrics.WidthPixels - Ui.Dp(c, 32)), (int)(screen * 0.9));
        window.SetDimAmount(0.6f);
        _dialog.DismissEvent += (_, _) =>
        {
            _activity.RequestedOrientation = ScreenOrientation.User;
            _shown = false;
            _write.Changed -= OnChanged;
            Awake(false);
        };
    }

    public static void Show(Activity activity, CarApp app)
    {
        var dialog = new PermanentDialog(activity, app);
        // A turn of the phone would build the screen again and drop this card mid-write: the screen holds still while it is open.
        activity.RequestedOrientation = ScreenOrientation.Locked;
        dialog._shown = true;
        dialog._write.Changed += dialog.OnChanged;
        dialog.Refresh();
        dialog._dialog.Show();
        dialog.Tick();
    }

    private static TextView Heading(Context c, string text) => Ui.Text(c, text, 13, Ui.Ink2, bold: true);

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    /// <summary>The checks follow the engine and the battery: once a second while the card is open.</summary>
    private void Tick()
    {
        if (!_shown) return;
        Refresh();
        _main.PostDelayed(Tick, 1000);
    }

    private void Refresh()
    {
        var c = _activity;
        var working = _write.State == PermanentWriteState.Working;

        _changes.RemoveAllViews();
        var changes = _write.Changes;
        if (changes.Count == 0)
            _changes.AddView(Ui.Text(c, _write.Pending is null ? "No edited map: every map is as flashed." : "The write that did not finish.", 15, Ui.Ink2), Ui.Full(c));
        foreach (var change in changes)
        {
            var row = Ui.Row(c);
            var title = Ui.Text(c, change.Title, 15, Ui.Ink1);
            title.SetSingleLine(true);
            title.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            row.AddView(title, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            row.AddView(Ui.Number(c, change.Cells == 1 ? "1 cell" : $"{change.Cells} cells", 15, Ui.Ink2), Ui.Wrap(c));
            _changes.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 32)));
        }
        var leftOut = _write.LeftOut;
        _leftOut.Text = leftOut.Count == 0 ? string.Empty
            : $"Not included: {string.Join(", ", leftOut)}. These settings are stored with the program, which a calibration write never touches; they stay live edits.";
        _leftOut.Visibility = leftOut.Count == 0 ? ViewStates.Gone : ViewStates.Visible;

        _checks.RemoveAllViews();
        foreach (var gate in _write.Gates)
        {
            var row = Ui.Row(c);
            // The mark is a word as well as a colour, so it reads without colour too.
            var mark = Ui.Text(c, gate.Ok ? "OK" : "NOT YET", 12, gate.Ok ? Ui.Good : Ui.Warn, bold: true);
            row.AddView(mark, new LinearLayout.LayoutParams(Ui.Dp(c, 72), ViewGroup.LayoutParams.WrapContent));
            row.AddView(Ui.Text(c, gate.Text, 15, Ui.Ink1), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            // As tall as its words need: on a phone a check takes two lines.
            row.SetMinimumHeight(Ui.Dp(c, 34));
            row.SetPadding(0, Ui.Dp(c, 4), 0, Ui.Dp(c, 4));
            _checks.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        }

        var waiting = _write.Pending is not null;
        _banner.View.Visibility = waiting && !working ? ViewStates.Visible : ViewStates.Gone;
        _banner.Text.Text = "A write did not finish: the ECU waits to be written and the engine will not start. Keep the ignition on, then Write again.";

        _status.Text = working ? $"{_write.StatusText}\nDon't turn off the ignition." : _write.StatusText;
        _status.SetTextColor(_write.State == PermanentWriteState.Failed ? Ui.Warn : Ui.Ink1);
        _status.Visibility = _status.Text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        _bar.Visibility = working || _write.State == PermanentWriteState.Done ? ViewStates.Visible : ViewStates.Gone;
        _bar.Progress = (int)Math.Round(_write.Progress * 1000);
        _took.Text = _write.Took is { } took ? $"Took {(int)took.TotalMinutes} min {took.Seconds:00} s" : string.Empty;
        _took.Visibility = _took.Text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;

        _primary.Text = waiting ? "Write again…" : "Write to the ECU…";
        _primary.Enabled = !working && (waiting || _write.WhyNotWrite is null);
        _restore.Enabled = !working && _write.LatestBackup is not null;
        _restore.Visibility = _write.LatestBackup is null ? ViewStates.Gone : ViewStates.Visible;
        _close.Enabled = !working;
        _dialog.SetCancelable(!working);
        Awake(working);
        if (!working && _write.State == PermanentWriteState.Ready && _write.WhyNotWrite is { } why && !waiting)
        {
            _status.Text = why;
            _status.SetTextColor(Ui.Ink2);
            _status.Visibility = ViewStates.Visible;
        }
    }

    private void ConfirmPrimary()
    {
        var waiting = _write.Pending is not null;
        var changes = _write.Changes;
        var slotNote = _app.Fun.HasMapSwitch ? $"Switched maps go into Slot {_app.Fun.ActiveSlot} (shared maps apply to all slots). " : string.Empty;
        var message = waiting
            ? "The ECU gets the calibration of the write that did not finish. Keep the ignition on until it says done."
            : $"{changes.Count} map{(changes.Count == 1 ? string.Empty : "s")} go into the ECU's calibration. {slotNote}The calibration is backed up on this device first. "
              + "Keep the ignition on and the engine off until it says done: about 4 minutes. Then turn the key off and on.";
        new AlertDialog.Builder(_activity)
            .SetTitle(waiting ? "Write again?" : "Write the edits into the ECU?")!
            .SetMessage(message)!
            .SetPositiveButton(waiting ? "Write again" : "Write", (_, _) => _ = waiting ? _write.WriteAgainAsync() : _write.WriteEditsAsync())!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Show();
    }

    private void ConfirmRestore()
    {
        if (_write.LatestBackup is not { } path) return;
        new AlertDialog.Builder(_activity)
            .SetTitle("Restore the backup?")!
            .SetMessage($"The ECU gets back the calibration saved on {PermanentWriteController.BackupTime(path)}. Your edits stay on the Live tuning page. "
                + "Keep the ignition on and the engine off until it says done.")!
            .SetPositiveButton("Restore", (_, _) => _ = _write.RestoreAsync())!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Show();
    }

    /// <summary>While a write runs: the screen on and a partial wake lock, so the head unit neither sleeps nor stops the app.</summary>
    private void Awake(bool on)
    {
        var window = _activity.Window!;
        if (on)
        {
            window.AddFlags(WindowManagerFlags.KeepScreenOn);
            if (_awake is null)
            {
                var power = (PowerManager)_activity.GetSystemService(Context.PowerService)!;
                _awake = power.NewWakeLock(WakeLockFlags.Partial, "ms43tuner:calibration-write");
                _awake!.Acquire(15 * 60 * 1000);
            }
            return;
        }
        if (!_app.Settings.KeepScreenOn) window.ClearFlags(WindowManagerFlags.KeepScreenOn);
        if (_awake is { } held)
        {
            if (held.IsHeld) held.Release();
            _awake = null;
        }
    }
}
