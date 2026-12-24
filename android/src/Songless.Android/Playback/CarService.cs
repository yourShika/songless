using Android.App;
using Android.Content;
using Android.Media.Browse;
using Android.OS;
using Android.Runtime;
using Android.Service.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Devices;
using CarItem = Android.Media.Browse.MediaBrowser.MediaItem;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary>Android Auto: what a car's screen offers to play (Recently Played, Liked Songs, Your Mix, the playlists), and
/// the session its buttons and the voice assistant control (<see cref="MediaCenter"/>). Android Auto lists an app that
/// wasn't installed from Google Play only with "Unknown sources" on in its developer settings.</summary>
[Service(Exported = true, Label = "Songless")]
[IntentFilter(["android.media.browse.MediaBrowserService"])]
public sealed class CarService : MediaBrowserService
{
    private const string Root = "root", Recent = "recent", Liked = "liked", Mix = "mix", Lists = "playlists";
    /// <summary>The system's media controls after a restart: the song last played, to go on with (Play brings the queue back).</summary>
    private const string Resume = "resume";

    /// <summary>Who may see the library: Songless itself, Android Auto, its voice assistant and the system's media
    /// controls. Any other app gets nothing.</summary>
    private static readonly HashSet<string> Callers =
    [
        "com.google.android.projection.gearhead", "com.google.android.carassistant", "com.google.android.googlequicksearchbox",
        "com.google.android.autosimulator", "com.android.systemui",
    ];

    /// <summary>The playlists last shown, by their media ID, to play the one picked.</summary>
    private static readonly Dictionary<string, Playlist> Shown = [];

    public override void OnCreate()
    {
        base.OnCreate();
        // A car can start the app without its screen: the model and the media session come first.
        SonglessApp.EnsureModel();
        if (MediaCenter.Current is { } center) SessionToken = center.Token;
    }

    public override BrowserRoot? OnGetRoot(string clientPackageName, int clientUid, Bundle? rootHints)
    {
        if (clientPackageName != PackageName && !Callers.Contains(clientPackageName)) return null;
        // The system's "resume the last app" offer after a restart: the song last played, with the queue behind it.
        if (rootHints?.GetBoolean(BrowserRoot.ExtraRecent) == true)
        {
            var recent = new Bundle();
            recent.PutBoolean(BrowserRoot.ExtraRecent, true);
            return new BrowserRoot(Resume, recent);
        }
        var extras = new Bundle();
        extras.PutBoolean("android.media.browse.CONTENT_STYLE_SUPPORTED", true);
        extras.PutInt("android.media.browse.CONTENT_STYLE_BROWSABLE_HINT", 1);
        extras.PutInt("android.media.browse.CONTENT_STYLE_PLAYABLE_HINT", 1);
        return new BrowserRoot(Root, extras);
    }

    public override void OnLoadChildren(string parentId, Result result)
    {
        result.Detach();
        Dispatcher.UIThread.Post(async () =>
        {
            List<CarItem> items;
            try
            {
                // Started by the car alone: the sign-ins and the last queue first (else they come back later over what plays).
                if (AppModel.Current is { } model) await model.ReadyAsync();
                items = AppModel.Current is { } ready ? await ChildrenAsync(ready, parentId) : [];
            }
            catch (Exception e)
            {
                Log.Error("android auto", e);
                items = [];
            }
            result.SendResult(new JavaList<CarItem>(items));
        });
    }

    private static async Task<List<CarItem>> ChildrenAsync(AppModel model, string parentId)
    {
        switch (parentId)
        {
            case Resume:
                return model.Player.Current is { } last ? [Item(Resume, last.DisplayTitle, last.ArtistLine, ArtworkLoader.AddressOf(last.Artwork, 300))] : [];
            case Root:
                List<CarItem> top = [Item(Recent, L.T("Recently Played"), null, browsable: true), Item(Liked, L.T("Liked Songs"), null)];
                if (model.Suggestions.Mix is not null) top.Add(Item(Mix, L.T("Your Mix"), null));
                top.Add(Item(Lists, L.T("Playlists"), null, browsable: true));
                return top;
            case Recent:
                return [.. model.Player.RecentlyPlayed.Take(50).Select((played, i) => Item($"{Recent}:{i}", played.Track.DisplayTitle, played.Track.ArtistLine, ArtworkLoader.AddressOf(played.Track.Artwork, 300)))];
            case Lists:
                var lists = model.Mixes.Sorted.Select(mix => Item("own:" + mix.Id, mix.Title, "Songless", mix.Covers(300).FirstOrDefault())).ToList();
                foreach (var service in model.LibraryProviders.ToList())
                {
                    var known = model.KnownPlaylists(service.Id);
                    if (known.Count == 0)
                    {
                        try { known = [.. (await service.LibraryAsync(LibraryKind.Playlists, null)).Items.OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist)]; }
                        catch (Exception e) { Log.Error("android auto playlists", e); }
                    }
                    foreach (var playlist in known)
                    {
                        var id = $"list:{service.Id.RawValue()}:{playlist.ProviderID}";
                        Shown[id] = playlist;
                        lists.Add(Item(id, playlist.Title, service.Id.DisplayName(), ArtworkLoader.AddressOf(playlist.Artwork, 300)));
                    }
                }
                return lists;
            default:
                return [];
        }
    }

    private static CarItem Item(string id, string title, string? subtitle, Uri? art = null, bool browsable = false)
    {
        var about = new Android.Media.MediaDescription.Builder().SetMediaId(id)!.SetTitle(title)!.SetSubtitle(subtitle)!;
        if (art is not null) about.SetIconUri(Android.Net.Uri.Parse(art.AbsoluteUri));
        return new CarItem(about.Build()!, browsable ? MediaItemFlags.Browsable : MediaItemFlags.Playable);
    }

    /// <summary>Plays what was picked on the car's screen; also Play on a headset, the widget or the tile with nothing loaded.</summary>
    public static async void Play(AppModel model, string? mediaId)
    {
        HubService.StartsHere();
        // A cold start (the car, the widget, a headset): the last queue is put back first, or it would replace this later.
        await model.ReadyAsync();
        switch (mediaId)
        {
            case Resume: model.Player.Resume(); return;
            case Liked: model.Run(new SonglessCommand.Liked(false)); return;
            case Mix: model.Run(new SonglessCommand.YourMix(false)); return;
            case { } id when id.StartsWith(Recent + ":", StringComparison.Ordinal) && int.TryParse(id[(Recent.Length + 1)..], out var at):
                List<Track> recent = [.. model.Player.RecentlyPlayed.Take(50).Select(p => p.Track)];
                if (at < recent.Count) model.Play(recent, new PlaybackContext(PlaybackContextKind.Library, L.T("Recently Played")), at);
                return;
            case { } id when id.StartsWith("own:", StringComparison.Ordinal):
                if (model.Mixes.All.FirstOrDefault(m => "own:" + m.Id == id) is { } mix) model.Play(mix);
                return;
            case { } id when Shown.TryGetValue(id, out var playlist):
                model.Play(MediaItem.Of(playlist));
                return;
        }
    }

    /// <summary>"Play … on Songless": the words as Search would take them; no words, the music goes on.</summary>
    public static async void PlaySearch(AppModel model, string? query)
    {
        HubService.StartsHere();
        await model.ReadyAsync();
        if (query is { Length: > 0 } words && words.Trim().Length > 0) model.Run(new SonglessCommand.PlaySearch(words.Trim()));
        else if (model.Player.Current is not null) model.Player.Resume();
        else Play(model, Something(model).MediaId);
    }

    /// <summary>What plays when nothing is loaded and just "play" is asked for (here and on the Home screen widget):
    /// Your Mix, else the song heard last, else Liked Songs; with what to call it.</summary>
    public static (string MediaId, string Name) Something(AppModel model) =>
        model.Suggestions.Mix is not null ? (Mix, L.T("Your Mix"))
        : model.Player.RecentlyPlayed.FirstOrDefault() is { } last ? (Recent + ":0", last.Track.DisplayTitle)
        : (Liked, L.T("Liked Songs"));
}
