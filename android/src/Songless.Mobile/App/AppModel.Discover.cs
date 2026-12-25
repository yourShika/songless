using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>What Home suggests, and what that needs: the earlier queues, the liked songs as far as they are known.</summary>
public sealed partial class AppModel
{
    private EarlierQueueStore? _earlierQueues;

    public OwnLoads OwnLoads { get; private set; } = null!;
    public SuggestionCenter Suggestions { get; private set; } = null!;

    /// <summary>Called once, when the player, the plays and the playlists are there.</summary>
    /// <summary>The shuffle button: off, on, Shuffle &amp; Discover.</summary>
    public void NextShuffle()
    {
        Player.ShuffleMode = Player.ShuffleMode switch { ShuffleMode.Off => ShuffleMode.On, ShuffleMode.On => ShuffleMode.Discover, _ => ShuffleMode.Off };
        if (Player.ShuffleMode == ShuffleMode.Discover) SayDiscover();
    }

    /// <summary>The repeat button: off, all, one.</summary>
    public void NextRepeat()
    {
        Player.RepeatMode = Player.RepeatMode switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        if (Player.DiscoverRests) SayDiscover();
    }

    private void SayDiscover() => Show(L.T(Player.DiscoverRests ? "Shuffle & Discover: rests while the playlist repeats"
        : "Shuffle & Discover: a new song that fits after every one or two."), "sparkles");

    /// <summary>The shuffle button's name, with what it does now.</summary>
    public string ShuffleName => L.T(Player.DiscoverRests ? "Shuffle & Discover: rests while the playlist repeats"
        : Player.ShuffleMode == ShuffleMode.Discover ? "Shuffle & Discover" : "Shuffle");

    private bool _signInNoted;

    /// <summary>Once per run: YouTube didn't confirm the saved sign-in. It stays; its page in Settings has Check Again.</summary>
    private void NoteSignInCheck()
    {
        if (_signInNoted || YouTube is not { SignInNeedsCheck: true } youtube) return;
        _signInNoted = true;
        Show(L.T(youtube.SignInCheckUnreadable ? "YouTube changed something. Songless needs an update." : "Check your YouTube Music sign-in"), "person.crop.circle.badge.exclamationmark");
    }

    private void StartDiscover()
    {
        if (!IsDemo)
        {
            _earlierQueues = new EarlierQueueStore(Path.Combine(Platform.Current.DataDirectory, "earlier-queues.json"));
            Player.SetEarlierQueues(_earlierQueues.Load());
            Player.OnEarlierQueuesChanged = _earlierQueues.Save;
        }
        Player.OnQueueReplaced = kept => Show(L.T("Queue replaced"), "music.note.list", L.T("Previous Queue"), () => Player.RestoreEarlierQueue(kept.Id));
        OpenMusic.Core.Support.TracklistStore.Shared = new(IsDemo ? null : Path.Combine(Platform.Current.DataDirectory, "tracklists.json")) { IsPrivate = () => IsPrivateNow };
        var looped = OpenMusic.Core.Support.LoopedUploads.Shared = new(IsDemo ? null : Path.Combine(Platform.Current.DataDirectory, "looped.json")) { IsPrivate = () => IsPrivateNow };
        looped.Found += (id, seconds) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Player.LearnLength(seconds, id));
        // Saved lists and the queue may still have the length of the whole file.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { foreach (var (id, seconds) in looped.All) Player.LearnLength(seconds, id); });
        // Also when the group opens again: what came meanwhile isn't kept.
        PrivacyChanged += () => { if (!IsPrivateNow) OpenMusic.Core.Support.TracklistStore.Shared.DropPrivate(); };
        Private.Changed += WatchPrivateEnd;
        WatchPrivateEnd();
        L.Changed += OfferShortcuts;
        Avalonia.Threading.Dispatcher.UIThread.Post(OfferShortcuts, Avalonia.Threading.DispatcherPriority.ApplicationIdle);
        OwnLoads = new OwnLoads(this);
        Suggestions = new SuggestionCenter(this) { IsHere = PlaysOffline };
        SessionChanged += _listStarts.Clear;
    }

    private void FlushDiscover()
    {
        _earlierQueues?.Flush();
        _shared?.Flush();
    }

    private PlayImports? _imports;
    /// <summary>The listening histories brought in from files.</summary>
    public PlayImports PlayImports => _imports ??= OpenImports();

    private PlayImports OpenImports()
    {
        var imports = new PlayImports(IsDemo ? null : Path.Combine(Platform.Current.DataDirectory, "play-imports.json"), PlayLog);
        imports.SaveError += Log.Info;
        imports.ProblemFound += problem => Log.Info($"imported plays: {problem.Error}");
        return imports;
    }

    /// <summary>Every play known here, the imported ones too, as Stats counts them.</summary>
    public async Task<IReadOnlyList<PlayLog.Play>> CountedPlaysAsync() => PlayImports.IsEmpty ? [.. PlayLog.Plays] : (await PlayImports.JoinedAsync()).Plays;

    /// <summary>The demo's history: what is in a Songless playlist was played from it, some of the rest from its album.</summary>
    private PlayedTrack DemoPlayed(PlayLog.Play play)
    {
        var mix = Mixes.All.FirstOrDefault(m => m.Tracks.Any(t => t.Id == play.Track.Id));
        return new PlayedTrack(play.Track, play.At, mix?.Context
            ?? (play.Track.Album is { Id: { } id } album ? new PlaybackContext(PlaybackContextKind.Album, album.Title, id, play.Track.Provider) : null));
    }

    private void SeedDiscover(IReadOnlyList<Track> own, IReadOnlyList<Track> other)
    {
        Suggestions.SeedFinds([other[5], own[9], other[11]]);
        Suggestions.SeedReleases(Providers.OfType<OpenMusic.Core.Mock.MockProvider>().SelectMany(p => p.SampleTracks(40)).Where(t => t.Album?.Id is not null && t.Artists.Count > 0)
            .DistinctBy(t => t.Album!.Id).Take(14).Select(t => new Album { ProviderID = t.Album!.Id!, Provider = t.Provider, Title = t.Album.Title, Artists = [t.Artists[0]], Artwork = t.Artwork, Kind = t.Duration > 200 ? AlbumKind.Album : AlbumKind.Single }));
    }

    /// <summary>Songless is on screen again.</summary>
    public void CameBack()
    {
        Shell.Current?.NowPlaying.Watch();
        OwnLoads.Look();
        Downloads.CameBack();
        Own.CameBack();
        Suggestions.NewDay();
        BackfillHistory();
        Returned?.Invoke();
    }

    /// <summary>The app is in front again (<see cref="CameBack"/>): pages may load what went stale.</summary>
    public event Action? Returned;

    /// <summary>A toast with a button that does something else than Undo.</summary>
    public void Show(string text, string symbol, string action, Action run) => ToastShown?.Invoke(new Toast(text, symbol, run, action));

    /// <summary>Opens what a notification or a shortcut on the app's icon stands for.</summary>
    public void OpenFrom(string what)
    {
        switch (what)
        {
            case "radar": Open(new Pages.ReleaseRadarPage()); break;
            case "search": ShowSearch(); break;
        }
    }

    // MARK: The start of a service's list, for what Songless does by itself

    private readonly Dictionary<string, List<MediaItem>> _listStarts = [];

    /// <summary>A service's list without asking for much: its first pages until there are <paramref name="enough"/> items, a
    /// second apart. Kept, so it is asked once a day.</summary>
    private async Task<List<MediaItem>> StartOfAsync(IMusicProvider service, LibraryKind kind, int enough, string day)
    {
        var key = $"{kind}:{day}:{service.Id.RawValue()}";
        if (_listStarts.TryGetValue(key, out var known)) return known;
        var start = new List<MediaItem>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        string? next = null;
        do
        {
            if (next is not null) await Task.Delay(1000);
            var page = await service.LibraryAsync(kind, next);
            start.AddRange(page.Items);
            next = page.Continuation is { } c && used.Add(c) ? c : null;
        } while (next is not null && start.Count < enough);
        return _listStarts[key] = start;
    }

    /// <summary>The newest liked songs of each service. One that fails is left out.</summary>
    public async Task<List<Track>> KnownLikedSongsAsync(string day)
    {
        var all = new List<Track>();
        foreach (var service in LibraryProviders.ToList())
        {
            try { all.AddRange((await StartOfAsync(service, LibraryKind.LikedSongs, 1, day)).OfType<MediaItem.TrackItem>().Select(t => t.Track)); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Error("your mix: liked songs from " + service.Id.RawValue(), e); }
        }
        return all;
    }

    /// <summary>The artists followed on a service, as many as Release Radar looks at.</summary>
    public async Task<IEnumerable<OpenMusic.Core.Suggestions.ReleaseRadar.Artist>> FollowedAsync(IMusicProvider service, string day) =>
        (await StartOfAsync(service, LibraryKind.Artists, OpenMusic.Core.Suggestions.ReleaseRadar.ArtistLimit, day)).OfType<MediaItem.ArtistItem>()
            .Select(a => new OpenMusic.Core.Suggestions.ReleaseRadar.Artist(a.Artist.Name, a.Artist.Provider, a.Artist.ProviderID));

    /// <summary>A heart known here, or one the song's own listing came with.</summary>
    public bool IsKnownLiked(Track track) => _likes.TryGetValue(LikeKey(track), out var liked) ? liked : track.Extra.GetValueOrDefault("likeStatus") == "LIKE";

    // MARK: Going on in a list

    /// <summary>Plays a service's album or playlist, or the liked songs, from <paramref name="song"/> on. When it isn't in there
    /// any more, the list plays from its start, and that is said.</summary>
    public async Task GoOnAsync(PlaybackContext list, Track song)
    {
        const int pages = 60;
        var ticket = Player.BeginStart();
        int? Find(IReadOnlyList<Track> songs) => OpenMusic.Core.Suggestions.ContinueListening.IndexOf(song, songs);
        void Say(int? at)
        {
            if (at is null) Show(L.F("Couldn't find “%@” there any more, so it plays from the start", song.DisplayTitle), "music.note.list");
        }
        try
        {
            if (list is { Kind: PlaybackContextKind.Album, Provider: { } service, Id: { } id })
            {
                var (tracks, context) = await TracksAsync(MediaItem.Of(new Album { ProviderID = id, Provider = service, Title = list.Title }));
                if (!Player.IsLatestStart(ticket)) return;
                var at = Find(tracks);
                Play(tracks, context, at ?? 0);
                Say(at);
            }
            else if (list is { Kind: PlaybackContextKind.Playlist, Provider: { } of, Id: { } playlist } && Provider(of) is { } provider)
            {
                var detail = await provider.PlaylistAsync(playlist);
                for (var page = 0; page < pages && Find(detail.Tracks) is null && detail.Continuation is { } next; page++)
                {
                    var more = await provider.PlaylistTracksAsync(next);
                    detail = detail with { Tracks = [.. detail.Tracks, .. more.Items], Continuation = more.Continuation == next ? null : more.Continuation };
                }
                if (!Player.IsLatestStart(ticket)) return;
                var at = Find(detail.Tracks);
                PlayPlaylist(detail, at ?? 0);
                Say(at);
            }
            else if (list.Kind == PlaybackContextKind.LikedSongs)
            {
                // Every service's newest first, as Liked Songs lists them; the rest follows what plays.
                var songs = new List<Track>();
                var left = new Queue<(IMusicProvider Service, string Token)>();
                foreach (var each in LibraryProviders.ToList())
                {
                    var page = await each.LibraryAsync(LibraryKind.LikedSongs, null);
                    songs.AddRange(page.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track));
                    if (page.Continuation is { } more) left.Enqueue((each, more));
                }
                async Task<List<Track>> More()
                {
                    var (each, token) = left.Dequeue();
                    var page = await each.LibraryAsync(LibraryKind.LikedSongs, token);
                    if (page.Continuation is { } more && more != token) left.Enqueue((each, more));
                    return [.. page.Items.OfType<MediaItem.TrackItem>().Select(t => t.Track)];
                }
                for (var page = 0; page < pages && Find(songs) is null && left.Count > 0; page++) songs.AddRange(await More());
                songs = await OnceEachAsync(songs, song);
                if (!Player.IsLatestStart(ticket)) return;
                var at = Find(songs);
                Play(songs, list, at ?? 0, pagesFollow: left.Count > 0);
                Say(at);
                var started = Player.Started;
                try
                {
                    for (var page = 0; page < pages && left.Count > 0; page++)
                    {
                        var more = await More();
                        var fresh = await Task.Run(() => SameSongs.WithoutCopies(more, songs, IsHere));
                        if (!Player.Append(fresh, started, list)) return;
                        songs.AddRange(fresh);
                    }
                }
                finally { Player.PagesEnd(started); }
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }
}
