using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;

[assembly: UsesPermission(Android.Manifest.Permission.ForegroundService)]
[assembly: UsesPermission("android.permission.FOREGROUND_SERVICE_CONNECTED_DEVICE")]
[assembly: UsesPermission(Android.Manifest.Permission.PostNotifications)]

namespace MS43Logger.Android;

/// <summary>
/// The link in Android's status bar, and the app kept in use while the car is connected. Android lets an app show
/// only its notification's small icon up there, so the icon is the link's state: the samples a second while
/// connected, two dashes while reconnecting; the notification beside it says the rest. The icons are resources
/// (ic_rate_00..99, ic_rate_dash, written by tools/make_rate_icons.py), not drawn bitmaps: the FYT head unit's status
/// bar showed the app's gauge for a bitmap icon, as status bars that read only a notification's resource icon do. With "Keep running under
/// CarPlay" on, the notification belongs to a foreground service, so the link, the log and a running test go on when
/// another app is in front; off, it is a plain ongoing notification and only the status bar changes. Tapping it opens
/// the app. The service does no work itself: the link lives in <see cref="CarApp"/>.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class LinkService : Service
{
    private const string Channel = "link";
    private const int NotificationId = 1;
    private static bool _running, _posted;
    private static string _text = string.Empty, _badge = string.Empty;

    /// <summary>
    /// Shows the link in the status bar with <paramref name="badge"/> as its icon ("31", "--") and
    /// <paramref name="text"/> in the notification; <paramref name="foreground"/> keeps the app running behind other
    /// apps. A no-op when nothing changed.
    /// </summary>
    public static void Show(Context context, string text, string badge, bool foreground)
    {
        if (text == _text && badge == _badge && _posted && _running == foreground) return;
        (_text, _badge) = (text, badge);
        var manager = Manager(context);
        if (foreground && !_running)
        {
            try
            {
                context.StartForegroundService(new Intent(context, typeof(LinkService)));
                _running = true;
                _posted = true;
                return;                                                   // the service posts it as it starts
            }
            catch (Java.Lang.Exception)
            {
                // Android refused (the app is not in front and may not start one now): a plain notification still shows it.
            }
        }
        else if (!foreground && _running)
        {
            _running = false;
            context.StopService(new Intent(context, typeof(LinkService)));
        }
        manager.Notify(NotificationId, Build(context));
        _posted = true;
    }

    public static void Hide(Context context)
    {
        if (_running)
        {
            _running = false;
            context.StopService(new Intent(context, typeof(LinkService)));
        }
        if (_posted) Manager(context).Cancel(NotificationId);
        _posted = false;
        _text = _badge = string.Empty;
    }

    private static NotificationManager Manager(Context context)
    {
        var manager = (NotificationManager)context.GetSystemService(NotificationService)!;
        if (manager.GetNotificationChannel(Channel) is null)
            manager.CreateNotificationChannel(new NotificationChannel(Channel, "Car link", NotificationImportance.Low)
            {
                Description = "The car link in the status bar: samples a second while connected.",
            });
        return manager;
    }

    private static Notification Build(Context context)
    {
        var open = PendingIntent.GetActivity(context, 0, new Intent(context, typeof(MainActivity)).SetAction(OpenLive).AddFlags(ActivityFlags.SingleTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        return new Notification.Builder(context, Channel)
            .SetContentTitle("MS43 Tuner")!
            .SetContentText(_text)!
            .SetSmallIcon(Badge(context, _badge))!
            .SetContentIntent(open)!
            .SetOngoing(true)!
            .SetOnlyAlertOnce(true)!
            .SetShowWhen(false)!
            .Build()!;
    }

    /// <summary>The status bar icon's resource: the rate's two digits (99 at most), the dashes, or the gauge.</summary>
    private static int Badge(Context context, string text)
    {
        var name = text == "--" ? "ic_rate_dash"
            : int.TryParse(text, out var rate) ? $"ic_rate_{Math.Clamp(rate, 0, 99):00}"
            : null;
        var id = name is null ? 0 : context.Resources!.GetIdentifier(name, "drawable", context.PackageName);
        return id != 0 ? id : Resource.Drawable.ic_stat;
    }

    /// <summary>The intent of a tap on the notification: the app, on Live.</summary>
    public const string OpenLive = "com.ms43tuner.headunit.OPEN_LIVE";

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        Manager(this);
        StartForeground(NotificationId, Build(this), ForegroundService.TypeConnectedDevice);
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        _running = false;
        base.OnDestroy();
    }
}
