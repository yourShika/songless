using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using Avalonia.Threading;
using Songless.Mobile.App;
using Songless.Mobile.Design;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    // MARK: What holds back loading that nobody asked for

    private ConnectivityManager Net => (ConnectivityManager)_context.GetSystemService(Context.ConnectivityService)!;

    public override bool IsMetered => Net.IsActiveNetworkMetered;
    public override bool SavesEnergy => ((PowerManager)_context.GetSystemService(Context.PowerService)!).IsPowerSaveMode;
    public override bool IsInForeground => MainActivity.IsOnScreen;

    public override void WatchConditions(Action changed)
    {
        // Android tells every change of the signal too: one look for a burst of them.
        var due = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (timer, _) => { ((DispatcherTimer)timer!).Stop(); changed(); });
        due.Stop();
        void Later() => Dispatcher.UIThread.Post(() => { if (!due.IsEnabled) due.Start(); });
        Net.RegisterDefaultNetworkCallback(new LineWatch(Later));
        _context.RegisterReceiver(new SaverWatch(Later), new IntentFilter(PowerManager.ActionPowerSaveModeChanged));
    }

    private sealed class LineWatch(Action changed) : ConnectivityManager.NetworkCallback
    {
        private bool? _metered;

        public override void OnCapabilitiesChanged(Network network, NetworkCapabilities capabilities)
        {
            var metered = !capabilities.HasCapability(NetCapability.NotMetered);
            if (metered == _metered) return;
            _metered = metered;
            changed();
        }

        public override void OnLost(Network network)
        {
            _metered = null;
            changed();
        }
    }

    private sealed class SaverWatch(Action changed) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent) => changed();
    }

    // MARK: Notifications

    private const string NewsChannel = "news";
    private const int NewsId = 20;

    public override Task<bool> AllowNoticesAsync()
    {
        var notices = (NotificationManager)_context.GetSystemService(Context.NotificationService)!;
        if (notices.AreNotificationsEnabled()) return Task.FromResult(true);
        return OperatingSystem.IsAndroidVersionAtLeast(33) && MainActivity.Current is { } activity
            ? activity.AskAsync(Android.Manifest.Permission.PostNotifications) : Task.FromResult(false);
    }

    public override void Tell(string title, string text, string opens)
    {
        var notices = (NotificationManager)_context.GetSystemService(Context.NotificationService)!;
        if (!notices.AreNotificationsEnabled()) return;
        notices.CreateNotificationChannel(new NotificationChannel(NewsChannel, L.T("Release Radar"), NotificationImportance.Default));
        var open = PendingIntent.GetActivity(_context, NewsId, new Intent(_context, typeof(MainActivity)).SetFlags(ActivityFlags.SingleTop).PutExtra(MainActivity.Opens, opens),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        notices.Notify(NewsId, new Notification.Builder(_context, NewsChannel).SetSmallIcon(Resource.Drawable.ic_notice)!
            .SetContentTitle(title)!.SetContentText(text)!.SetContentIntent(open)!.SetAutoCancel(true)!.Build());
    }
}
