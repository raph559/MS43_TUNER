using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Hardware.Usb;
using Android.OS;
using Android.Widget;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

[Activity(Label = "@string/app_name", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.SensorLandscape)]
[IntentFilter([UsbManager.ActionUsbDeviceAttached])]
[MetaData(UsbManager.ActionUsbDeviceAttached, Resource = "@xml/device_filter")]
public sealed class SetupActivity : Activity
{
    private const int SelectFile = 1;
    private TextView _message = null!;
    internal static string DefinitionPath(Context context) => Path.Combine(context.FilesDir!.AbsolutePath, MobileDefinition.FileName);

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        column.SetPadding(32, 24, 32, 24);
        _message = new TextView(this) { TextSize = 18, Text =
            $"MS43 Tuner needs your copy of {MobileDefinition.FileName}. It stays on this device." };
        var choose = new Button(this) { Text = "Choose MS43X001 XDF" };
        choose.Click += (_, _) =>
        {
            var pick = new Intent(Intent.ActionOpenDocument);
            pick.AddCategory(Intent.CategoryOpenable);
            pick.SetType("*/*");
            try { StartActivityForResult(pick, SelectFile); }
            catch (ActivityNotFoundException) { _message.Text = "Enable the Android system file picker to select your XDF."; }
        };
        column.AddView(_message);
        column.AddView(choose);
        var scroll = new ScrollView(this);
        scroll.AddView(column);
        SetContentView(scroll);

        if (!File.Exists(DefinitionPath(this))) return;
        try
        {
            using var source = File.OpenRead(DefinitionPath(this));
            MobileDefinition.ReadVerified(source);
            OpenTuner();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _message.Text = "The saved definition is unreadable. Select the original MS43X001 XDF again.";
        }
    }

    protected override async void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != SelectFile || resultCode != Result.Ok || data?.Data is not { } uri) return;
        try
        {
            _message.Text = "Checking the XDF...";
            var bytes = await Task.Run(() =>
            {
                using var source = ContentResolver!.OpenInputStream(uri) ?? throw new IOException();
                return MobileDefinition.ReadVerified(source);
            });
            if (IsFinishing || IsDestroyed) return;
            var temporary = DefinitionPath(this) + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, DefinitionPath(this), overwrite: true);
            OpenTuner();
        }
        catch (InvalidDataException ex) { _message.Text = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.Lang.Exception)
        {
            _message.Text = "Could not read or save the XDF. Check file access and available storage.";
        }
    }

    private void OpenTuner()
    {
        var next = new Intent(this, typeof(MainActivity));
        if (Intent?.Action == UsbManager.ActionUsbDeviceAttached) next.SetAction(UsbManager.ActionUsbDeviceAttached);
        StartActivity(next);
        Finish();
    }
}
