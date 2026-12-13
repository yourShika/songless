using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Songless.Mobile.App;
using Songless.Mobile.Design;

namespace Songless.Droid;

/// <summary>Keeps the app running while songs download and the screen is off or another app in front. Without it Android
/// stops them after a moment, and they go on when Songless is opened again.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class DownloadService : Service
{
    private const string Channel = "downloads";
    private const int NoticeId = 3;

    private static string _line = "";
    private static bool _running, _up, _unwanted;
    private PowerManager.WakeLock? _awake;

    public static void Begin(Context context, string line)
    {
        _line = line;
        _unwanted = false;
        if (_running)
        {
            if (_up) ((NotificationManager)context.GetSystemService(NotificationService)!).Notify(NoticeId, Notice(context));
            return;
        }
        try
        {
            context.StartForegroundService(new Intent(context, typeof(DownloadService)));
            _running = true;
        }
        catch (Exception e)
        {
            // Not allowed from the background: they go on as long as Android lets the app live.
            Log.Info("download service: " + e.GetType().Name);
        }
    }

    public static void End(Context context)
    {
        if (!_running) return;
        // Between asking for it and having it, it may not be stopped (Android ends the app).
        if (!_up) { _unwanted = true; return; }
        (_running, _up) = (false, false);
        context.StopService(new Intent(context, typeof(DownloadService)));
    }

    private static Notification Notice(Context context)
    {
        ((NotificationManager)context.GetSystemService(NotificationService)!).CreateNotificationChannel(new NotificationChannel(Channel, L.T("Downloads"), NotificationImportance.Low));
        return new Notification.Builder(context, Channel)
            .SetSmallIcon(Resource.Drawable.ic_notice)!.SetContentTitle(L.T("Songs are downloading"))!.SetContentText(_line)!.SetOngoing(true)!.SetShowWhen(false)!
            .SetContentIntent(PendingIntent.GetActivity(context, 0, new Intent(context, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent))!
            .Build()!;
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        (_running, _up) = (true, true);
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(NoticeId, Notice(this), ForegroundService.TypeDataSync);
        else StartForeground(NoticeId, Notice(this));
        if (_awake is null)
        {
            _awake = ((PowerManager)GetSystemService(PowerService)!).NewWakeLock(WakeLockFlags.Partial, "songless:downloads")!;
            _awake.Acquire(6 * 3600 * 1000L);
        }
        if (_unwanted)
        {
            _unwanted = false;
            End(this);
        }
        return StartCommandResult.NotSticky;
    }

    /// <summary>Android 15 allows six hours a day.</summary>
    public override void OnTimeout(int startId, ForegroundService fgsType) => End(this);

    public override void OnDestroy()
    {
        (_running, _up) = (false, false);
        if (_awake is { IsHeld: true }) _awake.Release();
        _awake = null;
        base.OnDestroy();
    }
}
