using Android.Content;
using Android.Net;
using Android.OS;
using Avalonia.Threading;
using Songless.Mobile.App;

namespace Songless.Droid;

/// <summary>The connection, the battery and the free space for downloads, and keeping the app alive while they run.</summary>
public sealed partial class AndroidPlatform
{
    public override bool IsMetered => ((ConnectivityManager)_context.GetSystemService(Context.ConnectivityService)!).IsActiveNetworkMetered;

    private Connection? _connection;

    /// <summary>Android says when the connection comes, goes or changes; nothing is asked in between. Heard on the main thread: this starts before Avalonia does, and whoever posts to its dispatcher first from
    /// another thread makes that one the owner, which ends the app at once.</summary>
    private void WatchNetwork()
    {
        _connection = new Connection(TellNetwork, TellNetworkCame);
        try { ((ConnectivityManager)_context.GetSystemService(Context.ConnectivityService)!).RegisterDefaultNetworkCallback(_connection, new Handler(Looper.MainLooper!)); }
        catch (Exception e) when (e is Java.Lang.RuntimeException) { Log.Error("network", e); }
    }

    private sealed class Connection(Action changed, Action came) : ConnectivityManager.NetworkCallback
    {
        private void Tell(int milliseconds) => Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(changed, TimeSpan.FromMilliseconds(milliseconds)));

        public override void OnAvailable(Network network)
        {
            Tell(100);
            came();
        }
        // Android still names the lost network for a moment.
        public override void OnLost(Network network) => Tell(500);
        public override void OnCapabilitiesChanged(Network network, NetworkCapabilities capabilities) => Tell(100);
    }

    public override (double? Level, bool Charging, bool Saving) Battery
    {
        get
        {
            var battery = (BatteryManager)_context.GetSystemService(Context.BatteryService)!;
            var level = battery.GetIntProperty((int)BatteryProperty.Capacity);
            return (level is > 0 and <= 100 ? level / 100.0 : null, battery.IsCharging, ((PowerManager)_context.GetSystemService(Context.PowerService)!).IsPowerSaveMode);
        }
    }

    public override long? FreeBytes
    {
        get
        {
            try { return new StatFs(DataDirectory).AvailableBytes; }
            catch (Java.Lang.IllegalArgumentException) { return null; }
        }
    }

    private bool _askedNotices;

    public override void KeepDownloading(string? line)
    {
        if (line is null)
        {
            DownloadService.End(_context);
            return;
        }
        // Android 13 on: without the right to notify, the downloads' notice (how far they are) isn't seen. Asked once a run,
        // when the app is in front; Android itself stops asking after a second no.
        if (!_askedNotices && MainActivity.Current is not null)
        {
            _askedNotices = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = AllowNoticesAsync());
        }
        DownloadService.Begin(_context, line);
    }
}
