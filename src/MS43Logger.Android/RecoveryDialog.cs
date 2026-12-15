using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Views;
using Android.Widget;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// Recovery: a whole image written back into the ECU, program and calibration (<see cref="PermanentWriteController.FullWriteAsync"/>),
/// for getting the car back without the laptop. Images are added beforehand with Android's file picker (a full read made
/// with MS4x Flasher, or the bin last flashed) and checked whole as they come in; a write also checks that the image is
/// this ECU's. While a write runs the card cannot be closed, the screen stays on and the CPU stays awake.
/// </summary>
internal sealed class RecoveryDialog
{
    public const int PickRequest = 4711;

    private static RecoveryDialog? _open;

    private readonly Activity _activity;
    private readonly CarApp _app;
    private readonly PermanentWriteController _write;
    private readonly Dialog _dialog;
    private readonly Handler _main = new(Looper.MainLooper!);
    private readonly LinearLayout _images;
    private readonly TextView _status, _took, _why;
    private readonly ProgressBar _bar;
    private readonly (LinearLayout View, TextView Text) _banner;
    private readonly Button _add, _close;
    private PowerManager.WakeLock? _awake;
    private bool _shown;

    private RecoveryDialog(Activity activity, CarApp app)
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
        card.AddView(Ui.Text(c, "Recovery: write a whole image", 20, Ui.Ink1, bold: true), Ui.Full(c));
        var intro = Ui.Text(c, "Writes a whole image back into the ECU, the program and then the calibration, as MS4x Flasher's full write does: "
            + "to get the car back without the laptop. Only images added here, checked whole as they come in, and only onto the ECU they come from. "
            + "About 6 minutes, key on, engine off.", 14, Ui.Ink2);
        intro.SetLineSpacing(Ui.Dp(c, 3), 1);
        card.AddView(intro, Ui.Full(c, 6));

        var body = Ui.Column(c);
        _banner = Ui.Banner(c, true);
        _banner.Text.Text = "A full write did not finish: the ECU waits in its boot block and the engine will not start. Keep the ignition on, then write the same image again.";
        body.AddView(_banner.View, Ui.Full(c, 12));
        body.AddView(Ui.Text(c, "Images on this device", 13, Ui.Ink2, bold: true), Ui.Full(c, 14));
        _images = Ui.Column(c);
        body.AddView(_images, Ui.Full(c, 4));
        _why = Ui.Text(c, string.Empty, 14, Ui.Ink2);
        body.AddView(_why, Ui.Full(c, 10));
        _status = Ui.Text(c, string.Empty, 15, Ui.Ink1);
        body.AddView(_status, Ui.Full(c, 14));
        _bar = new ProgressBar(c, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal) { Max = 1000, Indeterminate = false };
        _bar.ProgressTintList = global::Android.Content.Res.ColorStateList.ValueOf(Ui.Ink1);
        _bar.ProgressBackgroundTintList = global::Android.Content.Res.ColorStateList.ValueOf(Ui.Track);
        body.AddView(_bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 10)) { TopMargin = Ui.Dp(c, 8) });
        _took = Ui.Number(c, string.Empty, 14, Ui.Ink2);
        body.AddView(_took, Ui.Full(c, 6));

        var scroll = new ScrollView(c) { VerticalScrollBarEnabled = true };
        scroll.AddView(body);
        card.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1) { TopMargin = Ui.Dp(c, 2) });

        var buttons = Ui.Row(c);
        _add = Ui.Button(c, "Add an image…", Pick, Ui.ButtonKind.Secondary);
        buttons.AddView(_add, Ui.Wrap(c));
        buttons.AddView(new View(c), new LinearLayout.LayoutParams(0, 1, 1));
        _close = Ui.Button(c, "Close", _dialog.Dismiss, Ui.ButtonKind.Secondary);
        buttons.AddView(_close, Ui.Wrap(c));
        card.AddView(buttons, Ui.Full(c, 12));

        _dialog.SetContentView(card);
        _dialog.SetCanceledOnTouchOutside(false);
        var window = _dialog.Window!;
        window.SetBackgroundDrawable(new ColorDrawable(global::Android.Graphics.Color.Transparent));
        var screen = c.Resources!.DisplayMetrics!;
        window.SetLayout(Math.Min(Ui.Dp(c, 720), screen.WidthPixels - Ui.Dp(c, 32)), (int)(screen.HeightPixels * 0.9));
        window.SetDimAmount(0.6f);
        _dialog.DismissEvent += (_, _) =>
        {
            _activity.RequestedOrientation = ScreenOrientation.User;
            _shown = false;
            _write.Changed -= OnChanged;
            Awake(false);
            if (ReferenceEquals(_open, this)) _open = null;
        };
    }

    public static void Show(Activity activity, CarApp app)
    {
        var dialog = new RecoveryDialog(activity, app);
        // A turn of the phone would build the screen again and drop this card mid-write: the screen holds still while it is open.
        activity.RequestedOrientation = ScreenOrientation.Locked;
        _open = dialog;
        dialog._shown = true;
        dialog._write.Changed += dialog.OnChanged;
        dialog.Refresh();
        dialog._dialog.Show();
        dialog.Tick();
    }

    /// <summary>The file Android's picker returned (MainActivity.OnActivityResult): checked and added, or why not.</summary>
    public static void Picked(Activity activity, global::Android.Net.Uri? uri)
    {
        if (uri is null || _open is not { } open) return;
        string? problem;
        try
        {
            using var stream = activity.ContentResolver!.OpenInputStream(uri) ?? throw new IOException("The file could not be opened.");
            problem = open._write.AddRecoveryImage(stream, uri.LastPathSegment ?? "image");
        }
        catch (Exception error) when (error is IOException or Java.Lang.Exception)
        {
            problem = $"Not added: {error.Message}";
        }
        if (problem is not null)
            new AlertDialog.Builder(activity).SetTitle("Image not added")!.SetMessage(problem)!
                .SetPositiveButton("Close", (IDialogInterfaceOnClickListener?)null)!.Show();
        open.Refresh();
    }

    private void Pick()
    {
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("*/*");
        _activity.StartActivityForResult(intent, PickRequest);
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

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
        var pending = _write.PendingFull;
        _banner.View.Visibility = pending is not null && !working ? ViewStates.Visible : ViewStates.Gone;

        _images.RemoveAllViews();
        var images = _write.RecoveryImages;
        if (images.Count == 0)
            _images.AddView(Ui.Text(c, "None yet. Add the full read you made with MS4x Flasher, and the bin you last flashed.", 15, Ui.Ink2), Ui.Full(c));
        foreach (var image in images)
        {
            // Narrow, the image's name and date take the width and its buttons the line under them.
            var narrow = Ui.Narrow(c);
            var block = Ui.Column(c);
            var row = Ui.Row(c);
            var names = Ui.Column(c);
            var title = Ui.Text(c, image.Name, 15, Ui.Ink1);
            title.SetSingleLine(true);
            title.Ellipsize = global::Android.Text.TextUtils.TruncateAt.Middle;
            names.AddView(title);
            var added = Ui.Number(c, $"added {image.Added:d MMM yyyy, HH:mm} · SHA-256 {image.Sha256[..8]}…", 13, Ui.Ink3);
            added.Ellipsize = global::Android.Text.TextUtils.TruncateAt.End;
            names.AddView(added, Ui.Full(c, 2));
            if (narrow)
            {
                block.AddView(names, Ui.Full(c));
                block.AddView(row, Ui.Full(c, 6));
                row.AddView(new View(c), new LinearLayout.LayoutParams(0, 1, 1));
            }
            else row.AddView(names, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { MarginEnd = Ui.Dp(c, 10) });
            var delete = Ui.Button(c, "Delete", () => Delete(image), Ui.ButtonKind.Quiet);
            delete.Enabled = !working && pending?.Path != image.Path;
            row.AddView(delete, Ui.Wrap(c, 6));
            var write = Ui.Button(c, pending?.Path == image.Path ? "Write again…" : "Write…", () => Confirm(image),
                pending?.Path == image.Path ? Ui.ButtonKind.Primary : Ui.ButtonKind.Secondary);
            write.Enabled = !working && (pending is null || pending.Path == image.Path) && _write.WhyNotFullWrite is null;
            row.AddView(write, Ui.Wrap(c));
            if (narrow) _images.AddView(block, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(c, 8) });
            else _images.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 64)));
        }

        _why.Text = !working && _write.WhyNotFullWrite is { } why ? why : string.Empty;
        _why.Visibility = _why.Text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        _status.Text = working ? $"{_write.StatusText}\nDon't turn off the ignition." : _write.StatusText;
        _status.SetTextColor(_write.State == PermanentWriteState.Failed ? Ui.Warn : Ui.Ink1);
        _status.Visibility = _status.Text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        _bar.Visibility = working || _write.State == PermanentWriteState.Done ? ViewStates.Visible : ViewStates.Gone;
        _bar.Progress = (int)Math.Round(_write.Progress * 1000);
        _took.Text = _write.Took is { } took ? $"Took {(int)took.TotalMinutes} min {took.Seconds:00} s" : string.Empty;
        _took.Visibility = _took.Text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        _add.Enabled = !working;
        _close.Enabled = !working;
        _dialog.SetCancelable(!working);
        Awake(working);
    }

    private void Confirm(RecoveryImage image)
    {
        new AlertDialog.Builder(_activity)
            .SetTitle("Write this whole image?")!
            .SetMessage($"{image.Name} goes into the ECU: the program, then the calibration. Everything flashed now is replaced. "
                + "The image is first compared with the ECU's boot area, and nothing is written if they differ. "
                + "Keep the ignition on and the engine off until it says done: about 6 minutes. Then turn the key off and on.")!
            .SetPositiveButton("Write", (_, _) => _ = _write.FullWriteAsync(image))!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Show();
    }

    private void Delete(RecoveryImage image)
    {
        new AlertDialog.Builder(_activity)
            .SetTitle("Delete this image?")!
            .SetMessage($"{image.Name} is removed from this device. The file you added it from is not touched.")!
            .SetPositiveButton("Delete", (_, _) =>
            {
                if (_write.DeleteRecoveryImage(image) is { } problem) Toast.MakeText(_activity, problem, ToastLength.Long)!.Show();
                Refresh();
            })!
            .SetNegativeButton("Cancel", (IDialogInterfaceOnClickListener?)null)!
            .Show();
    }

    private void Awake(bool on)
    {
        var window = _activity.Window!;
        if (on)
        {
            window.AddFlags(WindowManagerFlags.KeepScreenOn);
            if (_awake is null)
            {
                var power = (PowerManager)_activity.GetSystemService(Context.PowerService)!;
                _awake = power.NewWakeLock(WakeLockFlags.Partial, "ms43tuner:full-write");
                _awake!.Acquire(20 * 60 * 1000);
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
