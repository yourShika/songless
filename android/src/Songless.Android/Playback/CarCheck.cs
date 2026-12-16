#if DEMO
using Android.Content;
using Android.Media.Browse;
using Android.Media.Session;
using OpenMusic.Core;
using Songless.Mobile.App;
using MediaController = Android.Media.Session.MediaController;

namespace Songless.Droid.Playback;

/// <summary>Demo builds: browses <see cref="CarService"/> as Android Auto would and logs what it offers ("car",
/// "car recent"), and controls the session as the car does ("carplay liked", "carsearch words").</summary>
internal static class Car
{
    private static MediaBrowser? _browser;

    public static MediaController.TransportControls? Controls() =>
        MediaCenter.Current is { } center ? new MediaController(Android.App.Application.Context, center.Token).GetTransportControls() : null;

    public static void Browse(string? parent)
    {
        var context = Android.App.Application.Context;
        _browser?.Disconnect();
        var connected = new Connected();
        _browser = new MediaBrowser(context, new ComponentName(context, Java.Lang.Class.FromType(typeof(CarService))), connected, null);
        connected.Ready = () =>
        {
            var browser = _browser!;
            Log.Info($"car: connected, root {browser.Root}, session {(browser.SessionToken is null ? "missing" : "there")}");
            browser.Subscribe(parent ?? browser.Root, new Listed());
        };
        _browser.Connect();
    }

    private sealed class Connected : MediaBrowser.ConnectionCallback
    {
        public Action? Ready;
        public override void OnConnected() => Ready?.Invoke();
        public override void OnConnectionFailed() => Log.Info("car: connection failed");
    }

    private sealed class Listed : MediaBrowser.SubscriptionCallback
    {
        public override void OnChildrenLoaded(string parentId, IList<MediaBrowser.MediaItem> children)
        {
            Log.Info($"car: {parentId} has {children.Count}");
            foreach (var item in children.Take(12))
                Log.Info($"car:   {(item.IsBrowsable ? "folder" : "play")} {item.MediaId} | {item.Description.Title} | {item.Description.Subtitle}");
        }

        public override void OnError(string parentId) => Log.Info($"car: {parentId} failed");
    }
}
#endif
