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
/// The way in: the app needs the MS43X001 XDF before anything else, since every map and Fun setting is read through it.
/// A build that carries its own copy writes it at once and goes straight on; otherwise this screen asks for the
/// user's copy through Android's file picker, checks that it is the release the catalogue is built on, keeps it in the
/// app's private folder and opens the tuner. Plugging the cable in comes here first, and the tuner then connects.
/// </summary>
[Activity(Label = "@string/app_name", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.User)]
[IntentFilter([UsbManager.ActionUsbDeviceAttached])]
[MetaData(UsbManager.ActionUsbDeviceAttached, Resource = "@xml/device_filter")]
public sealed class SetupActivity : Activity
{
    private const int SelectFile = 1;
    private TextView _message = null!;
    private Button _choose = null!;

    internal static string DefinitionPath(Context context) => Path.Combine(context.FilesDir!.AbsolutePath, MobileDefinition.FileName);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Ui.Apply(CarApp.SavedIsDay(this));
        SetTheme(Ui.IsDay ? Resource.Style.AppThemeDay : Resource.Style.AppTheme);
        base.OnCreate(savedInstanceState);
        if (Ready()) return;

        var c = this;
        var column = Ui.Column(c);
        column.SetBackgroundColor(Ui.Pane);
        var side = Ui.Narrow(c) ? 24 : 48;
        column.SetPadding(Ui.Dp(c, side), Ui.Dp(c, 40), Ui.Dp(c, side), Ui.Dp(c, 32));
        column.AddView(Ui.Text(c, "One file before the first drive", 22, Ui.Ink1, bold: true));
        var why = Ui.Text(c, $"MS43 Tuner reads every live map and Fun setting through the MS43X001 definition, {MobileDefinition.FileName}. "
            + "Choose your copy of it once: the app checks that it is that exact file and keeps it in its own folder on this device. "
            + "Nothing is sent anywhere.", 16, Ui.Ink2);
        why.SetLineSpacing(Ui.Dp(c, 4), 1);
        column.AddView(why, Ui.Full(c, 14));
        _choose = Ui.Button(c, "Choose the XDF file", Pick, Ui.ButtonKind.Primary);
        column.AddView(_choose, Ui.Narrow(c) ? Ui.Full(c, 28) : Ui.Wrap(c, 0, 28));
        _message = Ui.Text(c, string.Empty, 15, Ui.Ink1);
        _message.SetLineSpacing(Ui.Dp(c, 3), 1);
        _message.Visibility = ViewStates.Gone;
        column.AddView(_message, Ui.Full(c, 18));

        var scroll = new ScrollView(c) { FillViewport = true };
        scroll.SetBackgroundColor(Ui.Pane);
        scroll.AddView(column);
        SetContentView(Ui.ClearOfSystemBars(this, scroll));
    }

    /// <summary>Opens the tuner when the XDF is already here, or can be written from the copy this build carries.</summary>
    private bool Ready()
    {
        try
        {
            if (File.Exists(DefinitionPath(this)))
            {
                using var source = File.OpenRead(DefinitionPath(this));
                MobileDefinition.ReadVerified(source);
                OpenTuner();
                return true;
            }
            if (MobileDefinition.Bundled() is { } bundled)
            {
                Save(bundled);
                OpenTuner();
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // An unreadable copy: the screen asks for the file again, below.
        }
        return false;
    }

    private void Pick()
    {
        var pick = new Intent(Intent.ActionOpenDocument);
        pick.AddCategory(Intent.CategoryOpenable);
        pick.SetType("*/*");
        try { StartActivityForResult(pick, SelectFile); }
        catch (ActivityNotFoundException) { Say("This device has no file picker. Turn Android's Files app back on, then choose the XDF.", problem: true); }
    }

    protected override async void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != SelectFile || resultCode != Result.Ok || data?.Data is not { } uri) return;
        _choose.Enabled = false;
        Say("Checking the file…", problem: false);
        try
        {
            var bytes = await Task.Run(() =>
            {
                using var source = ContentResolver!.OpenInputStream(uri) ?? throw new IOException();
                return MobileDefinition.ReadVerified(source);
            });
            if (IsFinishing || IsDestroyed) return;
            Save(bytes);
            OpenTuner();
        }
        catch (InvalidDataException)
        {
            Say($"That is not the file MS43 Tuner is built on. Choose {MobileDefinition.FileName}, unchanged.", problem: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.Lang.Exception)
        {
            Say("The file could not be read or saved. Check that it is on this device (not only in the cloud) and that there is free storage.", problem: true);
        }
        finally
        {
            if (!IsFinishing) _choose.Enabled = true;
        }
    }

    private void Say(string text, bool problem)
    {
        _message.Text = text;
        _message.SetTextColor(problem ? Ui.Warn : Ui.Ink2);
        _message.Visibility = ViewStates.Visible;
    }

    private void Save(byte[] bytes)
    {
        var temporary = DefinitionPath(this) + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, DefinitionPath(this), overwrite: true);
    }

    private void OpenTuner()
    {
        var next = new Intent(this, typeof(MainActivity));
        if (Intent?.Action == UsbManager.ActionUsbDeviceAttached) next.SetAction(UsbManager.ActionUsbDeviceAttached);
        StartActivity(next);
        Finish();
    }
}
