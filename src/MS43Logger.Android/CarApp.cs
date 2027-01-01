using Android.App;
using Android.Content;
using Android.Hardware.Usb;
using Android.OS;
using MS43Logger.Core;
using MS43Logger.Core.LiveTuning;
using MS43Logger.Mobile;

namespace MS43Logger.Android;

/// <summary>
/// What outlives the screen: the link, the Fun controller and the one-second keep-alive, built once per process. The
/// screen can be rebuilt (a turn of the phone, the head unit's sleep) without dropping the link. The cable is looked up on every
/// connect, so one that comes back after a sleep or a replug is found again; a detached cable fails the port at once.
/// </summary>
public sealed class CarApp
{
    public const string PermissionAction = "com.ms43tuner.headunit.USB_PERMISSION";

    private static CarApp? _instance;
    private readonly Context _context;
    private readonly Handler _main = new(Looper.MainLooper!);
    private readonly UsbManager _usb;
    private UsbSerialPort? _port;
    private bool _asked;
    private Core.LiveTuning.IDs2Line? _attached;

    private CarApp(Context context)
    {
        _context = context.ApplicationContext!;
        _usb = (UsbManager)_context.GetSystemService(Context.UsbService)!;
        var files = _context.GetExternalFilesDir(null)?.AbsolutePath ?? _context.FilesDir!.AbsolutePath;
        _prefs = _context.GetSharedPreferences("ms43", FileCreationMode.Private)!;
        Settings = HeadUnitSettings.Load(_prefs.GetString(SettingsKey, null));
        Version = "MS43 Tuner for Android " + (_context.PackageManager?.GetPackageInfo(_context.PackageName!, 0)?.VersionName ?? string.Empty);
        Link = new CarLink(OpenPort, action => _main.Post(action), Path.Combine(files, "logs"));
        Perf = new PerfController(Link.Definition, CarLink.Variant, Settings, SaveSettings, Path.Combine(files, "results"),
            () => Link.State == LinkState.Connected, Version);
        Channels = LiveChannels.Load(Link.Definition, CarLink.Variant);
        Watch = new LiveWatch(Settings, SaveSettings);
        Perf.Changed += (_, _) => ShowService();
        Overlay = new OverlayWindow(_context, this);
        Faults = new FaultsController(() => Link.Line);
        // Every sample goes to the tests and the watch on the UI thread, in order: a run misses none.
        Link.SampleReceived += (_, sample) => _main.Post(() => { Perf.Push(sample); Watch.Push(sample.Values); });
        // The page's edits are kept in the PC app's own file format, so they come back after the key was off.
        KeptEditsPath = Path.Combine(files, "live-edits.json");
        Fun = new FunController(MobileDefinition.Load(SetupActivity.DefinitionPath(_context)), store: new LiveEditStore(KeptEditsPath),
            speedPerRpm: () => Settings.SpeedometerKmhPerRpm);
        Maps = new LiveMapsController(Fun);
        Write = new PermanentWriteController(Fun, Maps, new CarLinkWriteHost(Link, Fun), Path.Combine(files, "calibration"), action => _main.Post(action));
        Cursor = new LiveMapCursor(Maps, Link.Definition) { Watch = () => Link.Watch };
        Link.SampleReceived += (_, sample) =>
        {
            Cursor.Knock.Add(sample);                    // on the polling thread, with the app behind another one too
            _main.Post(() => Cursor.Push(sample));
        };
        Fun.SessionStopped += (_, _) => _main.Post(() => Link.QuietOverlay(true));
        Fun.SessionRestarted += (_, _) => _main.Post(() => Link.QuietOverlay(false));
        Link.LiveMaps = () => LiveMapsCell;
        Link.Changed += (_, _) => OnLinkChanged();

        var filter = new IntentFilter();
        filter.AddAction(UsbManager.ActionUsbDeviceDetached);
        filter.AddAction(UsbManager.ActionUsbDeviceAttached);
        filter.AddAction(PermissionAction);
        _receiver = new UsbReceiver(this);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            _context.RegisterReceiver(_receiver, filter, ReceiverFlags.NotExported);
        else
            _context.RegisterReceiver(_receiver, filter);
        _main.PostDelayed(Tick, 1000);
    }

    private readonly UsbReceiver _receiver;

    public static CarApp Get(Context context) => _instance ??= new CarApp(context);

    /// <summary>Whether the saved theme is Day now, for a screen shown before the app is built (the XDF import).</summary>
    internal static bool SavedIsDay(Context context) =>
        HeadUnitSettings.Load(context.GetSharedPreferences("ms43", FileCreationMode.Private)!.GetString(SettingsKey, null)).IsDay;

    public CarLink Link { get; }

    public FunController Fun { get; }

    /// <summary>The file the live page's edits are kept in between drives.</summary>
    public string KeptEditsPath { get; }

    /// <summary>The live maps of the Live tuning tab, on the Fun controller's session.</summary>
    public LiveMapsController Maps { get; }

    /// <summary>"Make my edits permanent": the edited maps written into the ECU's calibration, with its backups.</summary>
    public PermanentWriteController Write { get; }

    /// <summary>The engine's position on the map the Live tuning tab shows.</summary>
    public LiveMapCursor Cursor { get; }

    public PerfController Perf { get; }

    /// <summary>Peaks and warning limits, fed every sample.</summary>
    public LiveWatch Watch { get; }

    public FaultsController Faults { get; }

    /// <summary>The strip of readings over other apps.</summary>
    internal OverlayWindow Overlay { get; }

    /// <summary>Whether MS43 Tuner's own screen is in front; the strip shows only when it is not.</summary>
    public bool InFront { get; private set; }

    public void SetInFront(bool inFront)
    {
        InFront = inFront;
        if (inFront) Overlay.AppOpened();
        Overlay.Sync();
    }

    /// <summary>Every channel of the logging definition, as Live shows them.</summary>
    public IReadOnlyList<LiveChannel> Channels { get; }

    public HeadUnitSettings Settings { get; }

    /// <summary>"MS43 Tuner for Android 0.6.5": shown in Settings and stored with every saved run.</summary>
    public string Version { get; }

    private const string SettingsKey = "settings";
    private readonly ISharedPreferences _prefs;
    private bool _held;
    private LinkState _lastState;

    /// <summary>
    /// While the car is connected (or being reconnected) the link is in Android's status bar: the samples a second as
    /// the icon, the state, the log and a running test in the notification. With "Keep running under CarPlay" on,
    /// Android is also told the app is in use, so the link outlives another app coming to the front.
    /// </summary>
    /// <summary>
    /// The link in words for Settings and the link's sheet: "Connected · 19 samples a second · logging, 1,204 rows",
    /// "Reconnecting", or "Not connected".
    /// </summary>
    public string LinkLine
    {
        get
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var text = Link.State switch
            {
                LinkState.Connected => Link.SampleRate is { } hz ? $"Connected · {Math.Round(hz).ToString("0", culture)} samples a second" : "Connected",
                LinkState.Reconnecting => "Reconnecting",
                LinkState.Connecting => "Connecting",
                _ => "Not connected",
            };
            if (Link.IsLogging) text += $" · logging, {Link.LogRows.ToString("N0", culture)} rows";
            return text;
        }
    }

    public void ShowService()
    {
        Overlay.Sync();
        var up = Link.State is LinkState.Connected or LinkState.Reconnecting;
        if (!up)
        {
            LinkService.Hide(_context);
            return;
        }
        var reconnecting = Link.State == LinkState.Reconnecting;
        var rate = reconnecting ? null : Link.SampleRate;
        var text = reconnecting ? "Reconnecting to the car"
            : rate is { } hz ? $"Connected · {Math.Round(hz).ToString("0", System.Globalization.CultureInfo.InvariantCulture)} samples/s" : "Connected";
        if (Link.IsLogging) text += $" · logging, {Link.LogRows.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} rows";
        if (Perf.Run is { Stage: Core.Performance.RunStage.Waiting or Core.Performance.RunStage.Running } run) text += $" · {run.Spec.ShortName} armed";
        var badge = reconnecting ? "--" : rate is { } r ? Math.Min(999, Math.Round(r)).ToString("0", System.Globalization.CultureInfo.InvariantCulture) : "··";
        LinkService.Show(_context, text, badge, Settings.RunInBackground);
    }

    public void SaveSettings() => _prefs.Edit()!.PutString(SettingsKey, Settings.Save())!.Apply();

    /// <summary>The Connect button: connects whatever the cable setting says.</summary>
    public void Connect()
    {
        _held = false;
        _ = Link.ConnectAsync();
    }

    /// <summary>The Disconnect button: the link stays down until Connect or until the cable is plugged in again.</summary>
    public void Disconnect()
    {
        _held = true;
        Link.Disconnect();
    }

    /// <summary>The cable's chip as last found, for the status line; null when none is plugged in.</summary>
    public string? CableText { get; private set; }

    /// <summary>The CSV's live_maps cell: each feature whose live settings are on and each live map with its version, or "flashed".</summary>
    private string LiveMapsCell => Volatile.Read(ref _liveCell);

    private string _liveCell = "flashed";

    /// <summary>
    /// Connects when a supported cable is there and the link is idle, if the setting says so. <paramref name="plugged"/>
    /// is the cable just being plugged in, which also ends a Disconnect.
    /// </summary>
    public void ConnectIfCable(bool plugged = false)
    {
        if (plugged) _held = false;
        var device = FindDevice();
        if (_held || !Settings.ConnectOnCable) return;
        if (Link.State == LinkState.Disconnected && device is not null) _ = Link.ConnectAsync();
    }

    private UsbDevice? FindDevice()
    {
        var device = _usb.DeviceList?.Values.FirstOrDefault(d => UsbSerialMath.ChipOf(d.VendorId, d.ProductId) != UsbSerialChip.Unknown);
        CableText = device is null ? null : $"{UsbSerialMath.ChipOf(device.VendorId, device.ProductId)} cable";
        return device;
    }

    /// <summary>The port for a connect: null while no cable is there, or until the user allows it.</summary>
    private ISerialPortAdapter? OpenPort()
    {
        UsbDevice? device = null;
        var found = new ManualResetEventSlim();
        // The USB manager is asked on the main thread; the link calls from a pool thread on reconnects.
        if (Looper.MyLooper() == Looper.MainLooper) device = FindDevice();
        else
        {
            _main.Post(() => { device = FindDevice(); found.Set(); });
            found.Wait(2000);
        }
#if EMULATOR
        if (device is null && Task.Run(EmulatorPort.Reachable).Result) return new EmulatorPort();
#endif
        if (device is null) return null;
        if (!_usb.HasPermission(device))
        {
            if (!_asked)
            {
                _asked = true;
                var flags = OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0;
                var intent = new Intent(PermissionAction).SetPackage(_context.PackageName);
                _usb.RequestPermission(device, PendingIntent.GetBroadcast(_context, 0, intent, flags));
            }
            return null;
        }
        _asked = false;
        _port = new UsbSerialPort(_usb, device);
        return _port;
    }

    private void OnLinkChanged()
    {
        var state = Link.State;
        if (state != _lastState)
        {
            // A drop ends a running test with what it measured; a fresh connect starts the log when the setting says so.
            if (_lastState == LinkState.Connected) { Perf.LinkLost(); Watch.LinkLost(); Cursor.Clear(); }
            if (state == LinkState.Connected && _lastState == LinkState.Connecting && Settings.LogOnConnect && !Link.IsLogging) Link.StartLog();
            _lastState = state;
        }
        ShowService();

        var line = Link.Line;
        if (ReferenceEquals(line, _attached)) return;
        _attached = line;
        if (line is not null) Link.QuietOverlay(false);
        _ = Fun.AttachAsync(line);
    }

    private void Tick()
    {
        _main.PostDelayed(Tick, 1000);
        if (Link.Line is not null) _ = Fun.TickAsync();
        ShowService();                                                      // the status bar's number, once a second
        var live = FunFeatures.Order.Where(Fun.IsOn).Select(key => key + "=on").Concat(Maps.CsvTags).ToArray();
        Volatile.Write(ref _liveCell, live.Length == 0 ? "flashed" : string.Join(";", live));
    }

    private void OnDetached(UsbDevice device)
    {
        if (_port is { } port && port.Is(device)) port.MarkDetached();
        CableText = null;
    }

    private sealed class UsbReceiver(CarApp app) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            var device = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent?.GetParcelableExtra(UsbManager.ExtraDevice, Java.Lang.Class.FromType(typeof(UsbDevice))) as UsbDevice
#pragma warning disable CA1422 // the head unit runs Android 10, where only this overload exists
                : intent?.GetParcelableExtra(UsbManager.ExtraDevice) as UsbDevice;
#pragma warning restore CA1422
            switch (intent?.Action)
            {
                case UsbManager.ActionUsbDeviceDetached when device is not null:
                    app.OnDetached(device);
                    break;
                case UsbManager.ActionUsbDeviceAttached:
                case PermissionAction:
                    app._asked = false;
                    app.ConnectIfCable(plugged: true);
                    break;
            }
        }
    }
}
