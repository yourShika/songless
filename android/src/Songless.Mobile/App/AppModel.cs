using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using OpenMusic.Providers.SoundCloud;
using OpenMusic.Providers.Spotify;
using OpenMusic.Providers.YouTube;
using OpenMusic.Providers.YouTube.Auth;

namespace Songless.Mobile.App;

public enum AppTab { Home, Library, History, Search }

public sealed record Toast(string Text, string Symbol, Action? Undo = null, string? Action = null);

/// <summary>The app's long-lived objects and what its pages ask for (AppModel.swift): the services, the player, the
/// listener's own playlists and plays, where each tab is, and what a tap does. Everything on the UI thread.</summary>
public sealed partial class AppModel
{
    public static AppModel Current { get; private set; } = null!;

    public bool IsDemo { get; }
    public MobileSettings Settings { get; }
    public IReadOnlyList<IMusicProvider> Providers { get; }
    public PlayerController Player { get; } = new();
    public MixStore Mixes { get; }
    public PlayLog PlayLog { get; }
    public PrivateSession Private { get; }
    public LyricsCenter Lyrics { get; }
    public LiveLyrics LiveLyrics { get; private set; } = null!;
    public QueuePersistence? Persistence { get; }
    public YouTubeMusicProvider? YouTube { get; }
    public SoundCloudProvider? SoundCloud { get; }
    public SpotifyProvider? Spotify { get; }
    public IPlaybackEngine Engine { get; private set; }

    public event Action<Toast>? ToastShown;
    /// <summary>Signed in, out, or another account: pages showing a service's content load again.</summary>
    public event Action? SessionChanged;
    /// <summary>A heart changed, or is known now: the song's id.</summary>
    public event Action<string>? LikeChanged;

    public AppModel(bool demo, string? dataDirectory = null, MockDataset dataset = MockDataset.Demo)
    {
        Current = this;
        IsDemo = demo;
        var platform = Platform.Current;
        var data = dataDirectory ?? platform.DataDirectory;
        Settings = MobileSettings.Load(demo ? null : Path.Combine(data, "settings.json"));
        Frost.IsOff = Settings.ReduceTransparency;
        L.Apply(Settings.Language);
        TitleNoise.Enabled = Settings.CleanTitles;
        var streams = Streams;
        // The demo's go with it.
        Choices = new OpenMusic.Core.Library.StandInChoices(Path.Combine(data, demo ? "stand-in-choices-demo.json" : "stand-in-choices.json"));
        if (demo)
        {
            if (File.Exists(Choices.Path)) File.Delete(Choices.Path);
            Engine = platform.MakeEngine(streams);
            var youtube = new MockProvider(ProviderId.YouTubeMusic, dataset: dataset, engine: Engine);
            var spotify = new MockProvider(ProviderId.Spotify, dataset: dataset, engine: Engine);
            var soundcloud = new MockProvider(ProviderId.SoundCloud, signedIn: false, dataset: dataset, engine: Engine);
            Providers = [youtube, spotify, soundcloud];
        }
        else
        {
            ArtworkLoader.Shared.CacheDirectory = Path.Combine(platform.CacheDirectory, "artwork");
            var secrets = platform.Seal is { } seal && platform.Unseal is { } unseal ? new SecretStore(Path.Combine(data, "secrets"), seal, unseal) : null;
            IPlaybackEngine? engine = null;
            YouTubeBotCheck.Log = Log.Info;
            YouTube = new YouTubeMusicProvider(new YouTubeMusicProviderOptions
            {
                Store = secrets is null ? new MemoryCredentialStore() : new ProtectedFileCredentialStore(Path.Combine(data, "secrets"), secrets),
                PlaybackEngineFactory = resolver => engine = platform.MakeEngine(streams.With(ProviderId.YouTubeMusic, resolver)),
                ClearWebSignIn = () => platform.ClearWebSignInAsync(ProviderId.YouTubeMusic),
                MemoryFile = Path.Combine(platform.CacheDirectory, "youtube.json"),
            });
            Engine = engine!;
            YouTube.Log = Log.Info;
            YouTube.StandInChoices = Choices;
            SoundCloud = new SoundCloudProvider(new SoundCloudProviderOptions
            {
                Store = secrets is null ? null : new SoundCloudSecrets(secrets),
                PlaybackEngineFactory = resolver => { streams.With(ProviderId.SoundCloud, resolver); return Engine; },
                ClearWebSignIn = () => platform.ClearWebSignInAsync(ProviderId.SoundCloud),
                Log = Log.Info,
                UnavailablePath = Path.Combine(data, "soundcloud-unavailable.json"),
            });
            Spotify = new SpotifyProvider(new SpotifyProviderOptions
            {
                Store = secrets is null ? null : new SpotifySecrets(secrets),
                UseConnect = () => Settings.SpotifyPlayback != "youtube",
                Here = new(platform.DeviceName, IsPhone: true),
                ChosenDevice = () => Settings.SpotifyDevice,
                WakeApp = platform.WakeSpotifyAsync,
                Woken = platform.ComeBack,
                Log = Log.Info,
            });
            Providers = [YouTube, Spotify, SoundCloud];
        }
        foreach (var provider in Providers) Player.Register(provider);
        Player.Substitute = StandInAsync;
        // Also while the Spotify song before already plays from there: Spotify can't play here now, and the next one is ready in time.
        Player.StandInAhead = (next, current) => next.IsOwn ? PlaysElsewhere(next) ? OwnStandInAsync(next, tells: false) : Task.FromResult<Track?>(null)
            : PlaysElsewhere(next) ? StandInAsync(next, new PlaysElsewhereException("another service plays it"))
            : next.Provider == ProviderId.Spotify && Settings.YouTubeStandIn && current.Extra.GetValueOrDefault("substituteFrom") == ProviderId.Spotify.RawValue()
            ? StandInForAsync(next) : Task.FromResult<Track?>(null);
        // Another service is the Main Service, or its own only shows songs (Settings › Playback): the copy plays at once.
        Player.PlaysElsewhere = PlaysElsewhere;
        Player.PlaysItself = song => song.IsOwn ? Own.IsHere(song) : MainService.PlaysItself(song.Provider, ShownOnly(song));
        FollowFailures();
        Player.Autoplay = Settings.Autoplay;
        Player.NormalizationEnabled = Settings.Normalize;
        StartSound(data, streams);

        Mixes = new MixStore(demo ? null : Path.Combine(data, "mixes.json"));
        PlayLog = new PlayLog(demo ? null : Path.Combine(data, "play-log.json"), TimeSpan.FromSeconds(2));
        Player.OnTrackPlayed = PlayLog.Record;
        Player.OnHistoryMerged = PlayLog.Merge;
        Private = new PrivateSession(demo ? null : Path.Combine(data, "private-session.json"));
        Player.IsPrivate = Private.IsOn;
        Private.Changed += () => Player.IsPrivate = Private.IsOn;
        Private.Changed += () => PrivacyChanged?.Invoke();
        StartOwnFiles(data, streams);
        OpenLists(demo ? null : data);
        Lyrics = new LyricsCenter(this, demo ? Path.Combine(data, "lyrics-demo") : Path.Combine(data, "lyrics"));
        LiveLyrics = new LiveLyrics(this);
        SetUpDownloads(data);
        StartDiscover();
        if (demo) SeedDemo();
        else Persistence = new QueuePersistence(Player, new QueueStore(Path.Combine(data, "queue.json")));
        JoinParts();
        OpenHub(data);
        StartSharing();
        Discord = new DiscordPresence(this);

        foreach (var provider in Providers)
        {
            var known = provider.Session.Identity;
            provider.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is not (nameof(IMusicProvider.Session) or nameof(IMusicProvider.AuthStatus)) || provider.Session.Identity == known) return;
                known = provider.Session.Identity;
                _likes.Clear();
                _cache.Clear();
                _cacheGeneration++;
                SessionChanged?.Invoke();
            };
        }
        Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerController.Autoplay) && Settings.Autoplay != Player.Autoplay)
            {
                Settings.Autoplay = Player.Autoplay;
                Settings.Save();
            }
            if (e.PropertyName == nameof(PlayerController.Current)) NotePlayingCover();
            if (e.PropertyName == nameof(PlayerController.Current) && Player.Current is { } now)
            {
                _ = CheckLikedAsync(now);
                FollowSongColor(now);
            }
        };
    }

    private Updates? _updates;
    public Updates Updates => _updates ??= new Updates(this);
    /// <summary>The offer of a newer version, unless something else is open right now.</summary>
    public void ShowUpdate(OpenMusic.Core.Support.UpdateRelease update)
    {
        if (Shell.Current.IsQuiet) SheetAsked?.Invoke(new UpdateSheet(this, update));
    }

    private Task? _restoring;

    /// <summary>The saved sign-ins and the last queue; pages wait for the sign-ins, so Home loads for the right accounts.</summary>
    public Task ReadyAsync() => _restoring ??= RestoreAsync();

    private async Task RestoreAsync()
    {
        if (Persistence is { } queue)
        {
            try { await queue.RestoreAsync(); } catch (Exception e) { Log.Error("queue", e); }
            queue.Start();
        }
        Hub.Start();
        await Task.WhenAll(Providers.Select(async p =>
        {
            try { await p.RestoreSessionAsync(); } catch (Exception e) { Log.Error("restore " + p.Id.RawValue(), e); }
        }));
        Downloads.Start();
        Backups.Start();
        if (!IsDemo) _ = Task.Run(ArtworkLoader.Shared.Trim);
        StartLists();
        Suggestions.StartDay();
        BackfillHistory();
        NoteSignInCheck();
        CheckOwnFiles();
    }

    /// <summary>The app goes to the background, or ends: nothing is lost.</summary>
    public void Flush()
    {
        Settings.Flush();
        PlayLog.Flush();
        FlushSound();
        Own.Flush();
        SharedRecords.Flush();
        Downloads.Flush();
        FlushDiscover();
        Persistence?.FlushSynchronously();
    }

    // MARK: Services

    public IMusicProvider? Provider(ProviderId id) => Providers.FirstOrDefault(p => p.Id == id);
    public bool Can(ProviderCapabilities what, ProviderId id) => Provider(id)?.Capabilities.HasFlag(what) ?? false;
    public static bool WorksSignedOut(ProviderId id) => id != ProviderId.Spotify;
    public IEnumerable<IMusicProvider> BrowseProviders(ProviderCapabilities what) => Providers.Where(p => p.Capabilities.HasFlag(what) && (p.IsSignedIn || WorksSignedOut(p.Id)));
    /// <summary>Those of them whose music the listener wants suggested, the Main Service first.</summary>
    public IReadOnlyList<IMusicProvider> SuggestingProviders(ProviderCapabilities what) => MainService.Shown(BrowseProviders(what), p => p.Id);
    public IEnumerable<IMusicProvider> LibraryProviders => Providers.Where(p => p.IsSignedIn && p.Capabilities.HasFlag(ProviderCapabilities.Library));

    // MARK: Navigation

    private AppTab _tab;
    public AppTab Tab
    {
        get => _tab;
        set
        {
            if (_tab == value) { TabAgain?.Invoke(value); return; }
            _tab = value;
            TabChanged?.Invoke(value);
        }
    }

    public event Action<AppTab>? TabChanged;
    /// <summary>The tab shown was tapped: back to its first page, then to its top.</summary>
    public event Action<AppTab>? TabAgain;
    /// <summary>A page for the current tab; the shell closes what covers it first.</summary>
    public event Action<Control>? Opened;
    public event Action<bool>? NowPlayingAsked;
    public event Action<Control>? SheetAsked;

    public void Open(Control page) => Opened?.Invoke(page);
    public void ShowNowPlaying(bool on = true) => NowPlayingAsked?.Invoke(on);
    public void ShowSheet(Control sheet) => SheetAsked?.Invoke(sheet);

    public void Open(MediaItem item)
    {
        switch (item)
        {
            case MediaItem.AlbumItem or MediaItem.ArtistItem when item.Provider == ProviderId.Local: Open(new Pages.OwnGroupPage(item)); break;
            case MediaItem.AlbumItem a: Open(new Pages.AlbumPage(a.Album)); break;
            case MediaItem.ArtistItem a: Open(new Pages.ArtistPage(a.Artist)); break;
            case MediaItem.PlaylistItem p: Open(new Pages.PlaylistPage(p.Playlist)); break;
            case MediaItem.TrackItem t: Play([t.Track], null); break;
        }
    }

    public async void GoToAlbum(Track track)
    {
        // An own song's album is its file's, also while its match plays for it.
        if (OwnOf(track) is { } own) { GoInsideOwn(own, album: true); return; }
        try
        {
            if (track.Album?.Id is null && Provider(track.Provider) is { } provider) track = await provider.LinkedTrackAsync(track);
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException) { Log.Error("album link", e); }
        if (track.Album is not { Id: { } id } album) { Show(L.T("No album for this song"), "square.stack"); return; }
        Open(new Pages.AlbumPage(new Album { ProviderID = id, Provider = track.Provider, Title = album.Title, Artists = track.Artists, Artwork = track.Artwork }));
    }

    public async void GoToArtist(Track track)
    {
        if (OwnOf(track) is { } own) { GoInsideOwn(own, album: false); return; }
        try
        {
            if (track.Artists.All(a => a.Id is null) && Provider(track.Provider) is { } provider) track = await provider.LinkedTrackAsync(track);
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException) { Log.Error("artist link", e); }
        if (track.Artists.FirstOrDefault(a => a.Id is not null) is not { } artist) { Show(L.T("No artist page for this song"), "music.mic"); return; }
        Open(new Pages.ArtistPage(new Artist { ProviderID = artist.Id!, Provider = track.Provider, Name = artist.Name }));
    }

    /// <summary>A pasted or shared Spotify, YouTube or SoundCloud link: a song plays, the rest opens.</summary>
    public async void Open(ServiceLink link)
    {
        try
        {
            if (await FollowedAsync(link) is not { } found)
            {
                Show(L.T("This link doesn't lead to music Songless can open."), "link");
                return;
            }
            switch (found)
            {
                case ServiceLink.Item { What: ServiceLink.Kind.Track } t when Provider(t.Service) is { } provider: Play([await provider.TrackAsync(t.Id)], null); break;
                case ServiceLink.Item { What: ServiceLink.Kind.Album } a: Open(new Pages.AlbumPage(new Album { ProviderID = a.Id, Provider = a.Service, Title = "" })); break;
                case ServiceLink.Item { What: ServiceLink.Kind.Playlist } p: Open(new Pages.PlaylistPage(new Playlist { ProviderID = p.Id, Provider = p.Service, Title = "" })); break;
                case ServiceLink.Item { What: ServiceLink.Kind.Artist } a: Open(new Pages.ArtistPage(new Artist { ProviderID = a.Id, Provider = a.Service, Name = "" })); break;
                case ServiceLink.SoundCloudPage(var url) when SoundCloud is { } soundcloud: Open(await soundcloud.ResolveLinkAsync(url)); break;
            }
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    /// <summary>Where a short link leads; every other one is itself. Null: not to music.</summary>
    private static async Task<ServiceLink?> FollowedAsync(ServiceLink link)
    {
        if (link is not ServiceLink.Short(var shortened)) return link;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var answer = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, shortened));
        return answer.RequestMessage?.RequestUri is { } end && ServiceLink.Parse(end) is { } found and not ServiceLink.Short ? found : null;
    }

    // MARK: Telling

    public void Show(string text, string symbol, Action? undo = null) => ToastShown?.Invoke(new Toast(text, symbol, undo));

    public void Report(Exception error)
    {
        if (error is OperationCanceledException) return;
        Log.Error("shown", error);
        Show(Describe(error), "exclamationmark.triangle");
    }

    public static string Describe(Exception error) => error switch
    {
        ProviderException { Kind: ProviderErrorKind.Network } or HttpRequestException => L.T("You're offline. Check your connection and try again."),
        _ => L.T(error.Message),
    };

    // MARK: Colors

    private async void FollowSongColor(Track track)
    {
        if (Settings.Accent != AccentShades.Automatic) return;
        var palette = await ArtworkPalette.LoadAsync(track.Artwork);
        if (Player.Current?.Id == track.Id && Settings.Accent == AccentShades.Automatic) Look.Follow(palette);
    }

    /// <summary>The playing song's cover is tried again when it didn't come, and its color follows it.</summary>
    private void NotePlayingCover() => ArtworkLoader.Shared.Playing = Player.Current?.Artwork is { } artwork
        ? [.. new[] { ArtworkLoader.AddressOf(artwork, 64), ArtworkLoader.AddressOf(artwork, 600) }.OfType<Uri>()] : [];

    private void CoverCame(Uri url)
    {
        if (Player.Current is { } now && ArtworkPalette.IsOf(now.Artwork, url)) FollowSongColor(now);
    }

    public void FollowSong() { if (Player.Current is { } now) FollowSongColor(now); }

    public void ApplyLook(bool systemIsDark)
    {
        Look.SetDark(Settings.Theme switch { "light" => false, "dark" => true, _ => systemIsDark });
        Look.SetAccent(Settings.Accent);
        // Now Playing and Auto Mode are dark in every theme.
        Platform.Current.SetBars(Look.IsDark || Auto?.IsShown == true || Shell.Current?.NowPlaying is { IsShown: true });
        if (Player.Current is { } now) FollowSongColor(now);
    }
}
