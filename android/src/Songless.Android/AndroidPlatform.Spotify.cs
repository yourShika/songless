using Android.App;
using Android.Content;
using Avalonia.Threading;
using Songless.Mobile.App;

namespace Songless.Droid;

public sealed partial class AndroidPlatform
{
    private const string SpotifyPackage = "com.spotify.music";
    private bool _left;

    public override bool HasSpotify
    {
        get
        {
            try { return _context.PackageManager!.GetApplicationInfo(SpotifyPackage, 0) is not null; }
            catch (Android.Content.PM.PackageManager.NameNotFoundException) { return false; }
        }
    }

    public override async Task<bool> WakeSpotifyAsync(string link) => await Dispatcher.UIThread.InvokeAsync(() =>
    {
        if (!MainActivity.IsOnScreen || MainActivity.Current is not { } activity || !HasSpotify) return false;
        try
        {
            activity.StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(link)).SetPackage(SpotifyPackage).AddFlags(ActivityFlags.NewTask));
            return _left = true;
        }
        catch (ActivityNotFoundException e)
        {
            Log.Error("opening Spotify", e);
            return false;
        }
    });

    /// <summary>Android allows it for some seconds after Songless was in front; later Spotify stays there, and the song plays
    /// all the same.</summary>
    public override void ComeBack() => Dispatcher.UIThread.Post(() =>
    {
        if (!_left) return;
        _left = false;
        if (MainActivity.IsOnScreen) return;
        try { ((ActivityManager)_context.GetSystemService(Context.ActivityService)!).AppTasks?.FirstOrDefault()?.MoveToFront(); }
        catch (Java.Lang.Exception e) { Log.Error("coming back from Spotify", e); }
    });
}
