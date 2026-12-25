using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using OpenMusic.Providers.SoundCloud;
using OpenMusic.Providers.Spotify;
using OpenMusic.Providers.YouTube.Auth;
using OpenMusic.Providers.YouTube.Playback;
using Microsoft.UI.Dispatching;
using Songless.Devices;

namespace OpenMusic.App.Services;

/// <summary>
/// The app's long-lived objects, created once at launch on the UI thread: the provider, the player and its MediaPlayer
/// engine, queue persistence, lyrics, the browse caches, settings, the Songless Hub and the view models the shell shares.
/// Pages reach it through <see cref="App.Services"/>.
/// <para>Normal runs use YouTube Music (<see cref="YouTube"/>), its sign-in saved with DPAPI. <c>--demo</c> and
/// <c>--snapshot</c> run on the mock catalog instead (<see cref="Mock"/>), with no network or sign-in.</para>
/// </summary>
public sealed partial class AppServices
{
    public static string DataDirectory => AppPaths.Root;

    /// <summary>What this PC is called in demo runs.</summary>
    public const string DemoDeviceName = "Riley's PC";

    public AppOptions Options { get; }
    public DispatcherQueue Dispatcher { get; }
    public AppSettings Settings { get; }
    public bool IsDemo => Options.IsDemo;
    /// <summary>The music service everything browses and plays: YouTube Music, or the mock in demo runs.</summary>
    public IMusicProvider Provider { get; }
    public MockProvider? Mock { get; }

    /// <summary>Every service, the main one (<see cref="Provider"/>) first, then SoundCloud and Spotify when present.</summary>
    public IReadOnlyList<IMusicProvider> Providers => _providers;
    private readonly List<IMusicProvider> _providers = [];

    /// <summary>Hands each track to its service's stream resolver: one engine plays every service.</summary>
    public ServiceStreamResolver Streams { get; } = new();

    /// <summary>The service for <paramref name="id"/>; the main one when it isn't here.</summary>
    public IMusicProvider ProviderFor(ProviderId id) => _providers.FirstOrDefault(p => p.Id == id) ?? Provider;

    public bool Has(ProviderId id) => _providers.Any(p => p.Id == id);

    /// <summary>A page parameter for an album, artist or playlist: the id, with "soundcloud~" or "spotify~" in front
    /// for services other than the main one, so the page knows which service to ask.</summary>
    public static string PageId(ProviderId provider, string id) =>
        provider == App.Services.Provider.Id ? id : $"{provider.RawValue()}~{id}";

    /// <summary>The service and its own id from a <see cref="PageId"/>.</summary>
    public (IMusicProvider Provider, string Id) Resolve(string pageId)
    {
        var tilde = pageId.IndexOf('~');
        if (tilde > 0 && ProviderIdExtensions.Parse(pageId[..tilde]) is { } id && Has(id)) return (ProviderFor(id), pageId[(tilde + 1)..]);
        return (Provider, pageId);
    }
    public YouTubeMusicProvider? YouTube { get; }
    public SoundCloudProvider? SoundCloud { get; }
    public SpotifyProvider? Spotify { get; }
    public PlayerController Player { get; }
    public MediaPlaybackEngine Engine { get; }
    /// <summary>Remember per Output Device: the volume and equalizer of each output (Settings › Equalizer).</summary>
    public OutputMemory Outputs { get; }

    /// <summary>Flow's beat measurements (by song, kept in flow-beats.json).</summary>
    public FlowAnalyzer FlowAnalyzer { get; }
    public FlowDecoder FlowDecoder { get; }

    /// <summary>Flow's settings (in settings.json).</summary>
    public FlowSettings Flow => Settings.Values.Flow;

    /// <summary>When each of Flow's transitions changed or was reset, so they sync through the hub (settings.json
    /// transitionSync).</summary>
    public OpenMusic.Core.Library.TransitionLedger Transitions { get; }
    public QueuePersistence? Persistence { get; }
    public LyricsService Lyrics { get; }
    public LiveLyrics LiveLyrics { get; }
    public BrowseCache Cache { get; } = new();
    public BrowseDiskCache DiskCache { get; } = new(Path.Combine(DataDirectory, "cache", "browse"));
    /// <summary>The copies chosen to stand in for songs (Now Playing's version picker).</summary>
    public OpenMusic.Core.Library.StandInChoices StandInChoices { get; } = new(Path.Combine(DataDirectory, "stand-in-choices.json"));
    public PlayerViewModel PlayerViewModel { get; }
    public UndoStack Undo { get; } = new();
    /// <summary>For a Stream Deck, OBS and own programs on this PC: off until switched on.</summary>
    public LocalInterface LocalInterface { get; }
    public DpapiSecretStore Secrets { get; } = new(Dpapi.SecretsDirectory);
    /// <summary>What plays, for things that show it elsewhere (the local player; a remote device later).</summary>
    public INowPlayingSource NowPlaying { get; }

    /// <summary>Your other devices through the Songless Hub (Settings › Devices).</summary>
    public HubService Hub { get; }

    /// <summary>Guests in the same Wi-Fi wish for songs and vote (Devices › Party).</summary>
    public PartyService Party { get; }
    /// <summary>This PC and other devices play the same song at the same time (Devices › Play in Sync).</summary>
    public SyncService Sync { get; }

    /// <summary>Discord Status through the Discord app on this PC.</summary>
    public DiscordPresence Discord { get; }

    /// <summary>Discord Status via Overtone.</summary>
    public OvertoneClient Overtone { get; }

    /// <summary>New versions from GitHub releases (Settings › About).</summary>
    public AppUpdater Updater { get; }

    /// <summary>Songless's own playlists, which mix services (mixes.json, the iPhone's format).</summary>
    public OpenMusic.Core.Library.MixStore Mixes { get; }

    /// <summary>Every play, for Stats (play-log.json, the iPhone's format); shared with the other devices over the hub.</summary>
    public OpenMusic.Core.Library.PlayLog PlayLog { get; }
    /// <summary>Listening histories from other services, counted in Stats and Recap.</summary>
    public OpenMusic.Core.Library.PlayImports PlayImports { get; }

    /// <summary>Private Session: while on, plays stay out of History, Stats and the Recap, and Discord shows nothing
    /// (private-session.json keeps its end and the earlier private times).</summary>
    public OpenMusic.Core.Library.PrivateSession Private { get; }
    /// <summary>A Private Session here, or on a device this PC plays in sync with: nothing is remembered or shown elsewhere.</summary>
    public bool IsPrivateNow => Private.IsOn || Sync is { IsPrivate: true };

    /// <summary>The account requests are sent as changed (sign-in, sign-out, a switch). Raised
    /// on the UI thread after the caches were emptied.</summary>
    public event Action? SessionChanged;

    /// <summary>Bumped on every account change; cached pages compare it to know their content is another account's.</summary>
    public int SessionVersion { get; private set; }

    private SessionIdentity _identity;

    public AppServices(AppOptions options, DispatcherQueue dispatcher)
    {
        Options = options;
        Dispatcher = dispatcher;
        YouTubeBotCheck.Log = text => Log.Info(text);
        YouTubePageCheck.Log = text => Log.Info(text);
        OpenMusic.Providers.YouTube.Playback.StreamServers.Log = text => Log.Info(text);
        YouTubePageCheck.OnChange = () => dispatcher.TryEnqueue(() =>
            App.MainWindow?.Shell.ShowNotice(Strings.T("YouTube changed something. Songless needs an update."), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational));
        Settings = new AppSettings(Path.Combine(DataDirectory, options.IsDemo ? "settings-demo.json" : "settings.json"));
        ReportFileProblem("Settings", Settings.Problem);
        // Shown titles (Track.DisplayTitle) follow Settings › Now Playing › Clean Up Song Titles; Save raises Changed for the
        // switch and for a restored backup alike.
        TitleNoise.Enabled = Settings.Values.CleanTitles;
        Settings.Changed += () => TitleNoise.Enabled = Settings.Values.CleanTitles;
        // Before the engine's players exist: they attach the equalizer as they're made.
        EqualizerHost.Publish(Settings.Values.Equalizer.Normalize());
        Player = new PlayerController();
        if (options.IsDemo)
        {
            MockArtwork.DemoDirectory = options.DemoArtDirectory;
            Streams.Fallback = new MockAudioResolver(options.MockAudioUrl);
            Engine = new MediaPlaybackEngine(Streams, dispatcher);
            Mock = new MockProvider(ProviderId.YouTubeMusic, dataset: options.Dataset, engine: Engine);
            Provider = Mock;
            _providers.Add(Mock);
            // The demo has all three services, from the mock catalog: SoundCloud signed out, Spotify signed in.
            if (options.LiveSoundCloud)
            {
                // Signed out and with nothing saved: no store, so no token or client_id lands on disk.
                SoundCloud = new SoundCloudProvider(new SoundCloudProviderOptions
                {
                    PlaybackEngineFactory = resolver => { Streams.With(ProviderId.SoundCloud, resolver); return Engine; },
                    Log = text => Log.Info(text),
                });
                _providers.Add(SoundCloud);
            }
            else _providers.Add(new MockProvider(ProviderId.SoundCloud, signedIn: false, dataset: options.Dataset, engine: Engine));
            if (options.LiveSpotify)
            {
                Spotify = new SpotifyProvider(new SpotifyProviderOptions
                {
                    UseConnect = () => Settings.Values.SpotifyPlayback != "youtube",
                    Log = text => Log.Info(text),
                });
                _providers.Add(Spotify);
            }
            else _providers.Add(new MockProvider(ProviderId.Spotify, dataset: options.Dataset, engine: Engine));
            if (options.NoSpotifyConnect) Streams.With(ProviderId.Spotify, new UnplayableResolver("No active Spotify device. Open Spotify on this PC."));
            // win-parity-browse: a few artists on both services, so the artist and album pages have services to merge.
            if (_providers.OfType<MockProvider>().FirstOrDefault(p => p.Id == ProviderId.Spotify) is { } spotifyMock)
            {
                spotifyMock.MirrorArtists(Mock, "Olivia Rodrigo", "Taylor Swift");
                Mock.MirrorArtists(spotifyMock, "Kendrick Lamar");
            }
        }
        else
        {
            MediaPlaybackEngine? engine = null;
            YouTube = new YouTubeMusicProvider(new YouTubeMusicProviderOptions
            {
                Store = new ProtectedFileCredentialStore(Dpapi.SecretsDirectory, new DpapiProtector()),
                PlaybackEngineFactory = resolver => engine = new MediaPlaybackEngine(Streams.With(ProviderId.YouTubeMusic, resolver), dispatcher),
                ClearWebSignIn = YouTubeSignInWindow.ClearWebProfileAsync,
                StreamPreference = Settings.Values.StreamPreference == "hls" ? StreamPreference.Hls : StreamPreference.Direct,
                MemoryFile = Path.Combine(DataDirectory, "cache", "youtube.json"),
            });
            Engine = engine ?? throw new InvalidOperationException("The YouTube provider didn't make its engine.");
            YouTube.Log = text => Log.Info(text);
            YouTube.StandInChoices = StandInChoices;
            Provider = YouTube;
            _providers.Add(YouTube);
            // SoundCloud plays through the same engine: its resolver joins the others, so crossfades cross services.
            SoundCloud = new SoundCloudProvider(new SoundCloudProviderOptions
            {
                Store = new SoundCloudCredentialStore(Secrets),
                PlaybackEngineFactory = resolver => { Streams.With(ProviderId.SoundCloud, resolver); return Engine; },
                ClearWebSignIn = SoundCloudSignInWindow.ClearWebProfileAsync,
                Log = text => Log.Info(text),
                UnavailablePath = Path.Combine(DataDirectory, "soundcloud-unavailable.json"),
            });
            _providers.Add(SoundCloud);
            // Spotify plays through Spotify Connect (its own engine); a song Connect can't play plays its YouTube Music
            // stand-in through the shared engine (Player.Substitute below).
            Spotify = new SpotifyProvider(new SpotifyProviderOptions
            {
                Store = new SpotifyTokenStore(Secrets),
                UseConnect = () => Settings.Values.SpotifyPlayback != "youtube",
                Log = text => Log.Info(text),
                WakeApp = WakeSpotifyAsync,
            });
            _providers.Add(Spotify);
        }
        foreach (var service in _providers) Player.Register(service);
        // The listener's own files play on the same engine; nothing else knows them as a service.
        Player.Register(new OwnFilesProvider(Engine));
        ProviderIdExtensions.YourFiles = () => Strings.T("Your Files");
        Player.Substitute = StandInAsync;
        Player.StandInAhead = StandInAheadAsync;
        // Another service is the Main Service, or its own only shows songs (Settings › Playback): the copy plays at once.
        Player.PlaysElsewhere = PlaysElsewhere;
        Player.PlaysItself = song => song.IsOwn ? OwnGoesOn(song) : MainService.PlaysItself(song.Provider, ShownOnly(song));
        // (before the queue is restored: a copy saved by an older version is checked against it)
        Player.ChosenCopy = StandInChoices.Choice;
        Player.ForgetAnswers = ForgetAnswers;
        ReportPlaybackProblems();
        Player.Autoplay = Settings.Values.Autoplay;
        Player.NormalizationEnabled = Settings.Values.Normalize;
        Player.Volume = (float)Math.Clamp(Settings.Values.Volume, 0, 1);
        Outputs = new OutputMemory(() => Settings.Values.RememberPerOutput, () => Settings.Values.OutputSounds, () => Settings.Values.Equalizer,
            () => Player.Volume, level => Player.Volume = (float)level, () => Settings.Save());
        // Flow: songs measured once (the demo keeps its own file), the engine asks the settings for each transition.
        Settings.Values.Flow = (Settings.Values.Flow ?? new FlowSettings()).Normalize();
        // When each transition changed, for the hub (HubService): every change is looked at before it's saved, and the
        // ledger is saved with the transitions (settings.json transitionSync).
        Transitions = new OpenMusic.Core.Library.TransitionLedger(Settings.Values.TransitionSync ??= new());
        Transitions.Observe(Settings.Values.Flow);
        Settings.Values.Flow.Changed = () =>
        {
            Transitions.Observe(Settings.Values.Flow);
            Settings.Save();
            Player.TransitionsChanged();
        };
        FlowAnalyzer = new FlowAnalyzer(Path.Combine(DataDirectory, options.IsDemo ? "flow-beats-demo.json" : "flow-beats.json"), FlowDecoder = new FlowDecoder(Streams), Log.Info);
        Engine.FlowAnalyzer = FlowAnalyzer;
        // Shuffle lets tempos follow each other where they are known (never measured for it).
        Player.ShuffleTempo = track => FlowAnalyzer.Shown(track)?.Tempo?.Start;
        Engine.Silence = new SilenceAnalyzer(Path.Combine(DataDirectory, options.IsDemo ? "silence-demo.json" : "silence.json"), Streams) { KeyOf = FlowAnalyzer.Key };
        Engine.Transition = (a, b) => Flow.ResolvedTransition(a, b, Player.CurrentContext);
        Engine.Taste = choice => Flow.TasteFor(choice);
        // Pairs are kept under the songs as listed: a stand-in asks with its original's id.
        Engine.FlowWanted = () => Flow.FlowWanted(Player.Current is { } playing ? MediaPlaybackEngine.FlowId(playing) : null, Player.CurrentContext);
        Player.EntersAtPlace = (a, b) => Engine.FlowWanted?.Invoke() == true
            && Flow.ResolvedTransition(MediaPlaybackEngine.FlowId(a), MediaPlaybackEngine.FlowId(b), Player.CurrentContext)?.InAt is not null;
        Engine.HasOwnTransition = Flow.HasOwnTransition;
        Engine.IsPairTransition = Flow.IsPairTransition;
        Engine.MovesAreShared = () => Hub?.SharesLibrary == true;
        // Flow on for the playlist (or album) itself: its songs blend even with Gapless Albums on.
        Engine.FlowOnForContext = () => Flow.IsFlowOn(Player.CurrentContext);
        Engine.AlbumInOrder = () => Player.PlaysAlbumInOrder;
        ApplyPlaybackSettings();
        Settings.Changed += ApplyPlaybackSettings;
        WatchDefaultOutput();
        Mixes = new OpenMusic.Core.Library.MixStore(options.IsDemo ? null : Path.Combine(DataDirectory, "mixes.json"));
        ReportFileProblem("Playlists", Mixes.Problem);
        ReportFileProblem("Your Files", Mixes.OwnProblem);
        if (Mock is { } demoProvider) Mixes.Seed(DemoMixes(demoProvider, _providers.OfType<MockProvider>().ToList()));
        // Stats count every play (iOS AppModel: player.onTrackPlayed = log.record). History's Remove and Clear › History
        // and Statistics take them out (HistoryPage), their Undo (and a restored backup) brings them back.
        PlayLog = new OpenMusic.Core.Library.PlayLog(options.IsDemo ? null : Path.Combine(DataDirectory, "play-log.json"), TimeSpan.FromSeconds(2));
        PlayImports = new OpenMusic.Core.Library.PlayImports(options.IsDemo ? null : Path.Combine(DataDirectory, "play-imports.json"), PlayLog);
        PlayImports.ProblemFound += problem => ReportFileProblem("Imported Listening History", problem);
        PlayImports.SaveError += message => Log.Info($"couldn't save the imported plays: {message}");
        PlayLog.SaveError += message => Log.Info($"couldn't save the play log: {message}");
        ReportFileProblem("Stats", PlayLog.Problem);
        Player.OnTrackPlayed = PlayLog.Record;
        // Neither queue.json.bak nor play-log.json.bak keeps what was taken out on purpose.
        Player.OnHistoryRemoved = _ => Persistence?.HistoryRemoved();
        Player.OnHistoryMerged = PlayLog.Merge;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => PlayLog.Flush();
        Private = new OpenMusic.Core.Library.PrivateSession(options.IsDemo ? null : Path.Combine(DataDirectory, "private-session.json"));
        if (Mock is not null) DemoPlays();
        if (!options.NoRestore)
            Persistence = new QueuePersistence(Player, new QueueStore(Path.Combine(DataDirectory, options.IsDemo ? "queue-demo.json" : "queue.json")));
        (SharedRecords, Folders) = OpenSharedRecords(options.IsDemo);
        Own = StartOwnFiles();
        Smart = new SmartPlaylists(this, options.IsDemo ? null : DataDirectory);
        Links = new PlaylistLinks(this, options.IsDemo ? null : DataDirectory);
        Mixes.FillsItself = id => Smart.IsSmart(id) || Links.IsLinked(id);
        Lyrics = new LyricsService(Player, SharedRecords, Settings, Private, Path.Combine(DataDirectory, options.IsDemo ? "lyrics-demo" : "lyrics"), options.IsDemo);
        Lyrics.Own = Own;
        // Only lyrics that were loaded anyway: Flow then keeps two voices apart.
        Engine.Sung = track => SungLine.Of(Lyrics.Cached(track), Lyrics.Offset(track));
        StartPlayed();
        StartPlayerExtras();
        Suggestions = new SuggestionCenter(this);
        StartSharing();
        PlayerViewModel = new PlayerViewModel(Player, Lyrics);
        LiveLyrics = new LiveLyrics(Player, Lyrics, Settings);
        if (options.DeviceName is { Length: > 0 } deviceName) HubService.NameOverride = deviceName;
        // Screenshots come from the demo: a made-up name there, never this PC's own.
        else if (options.IsDemo) HubService.NameOverride = DemoDeviceName;
        Hub = new HubService(Settings, Player, CanPlay, dispatcher, Secrets, options.IsDemo, allowed: !options.IsDemo || options.Hub, Mixes, PlayLog,
            Transitions, SharedRecords);
        Hub.Follow(PlayerViewModel);
        // While the iPhone plays, a song picked on this PC plays there.
        Player.StartsElsewhere = (songs, index, shuffled) => Transport.PlayThere(songs, index, shuffled: shuffled);
        Player.ShufflesElsewhere = () => Transport.ShufflesThere;
        Player.MoreElsewhere = Transport.SendMore;
        StartPacks();
        Party = new PartyService(Settings, Player, dispatcher, options.IsDemo);
        Sync = new SyncService(Settings, Player, Hub, dispatcher);
        Sync.Changed += PlayerViewModel.RefreshWishes;
        NowPlaying = new DevicesNowPlayingSource(new LocalNowPlayingSource(Player), Player, Hub);
        if (options.OvertonePort is { } port) Settings.Values.OvertonePort = port;
        if (!options.IsSnapshot) _ = new SpeechDucker(Player, Engine, Settings, dispatcher);
        Overtone = new OvertoneClient(NowPlaying, Settings, dispatcher, allowed: !options.IsDemo || options.Overtone);
        Discord = new DiscordPresence(NowPlaying, Settings, Lyrics, dispatcher, allowed: !options.IsDemo, options.DiscordLog);
        Updater = new AppUpdater(Settings, options);
        // Private Session (iOS AppModel: player.isPrivate, discord.privacyChanged), and its end on time.
        Player.IsPrivate = Private.IsOn;
        Overtone.IsPrivate = () => IsPrivateNow;
        Discord.IsPrivate = () => IsPrivateNow;
        var inPrivateGroup = false;
        Sync.Changed += () =>
        {
            if (Sync.IsPrivate == inPrivateGroup) return;
            inPrivateGroup = Sync.IsPrivate;
            if (!IsPrivateNow) TracklistStore.Shared.DropPrivate();
            Overtone.PrivacyChanged();
            Discord.PrivacyChanged();
            LocalInterface?.PrivacyChanged();
            Lyrics.PrivacyChanged();
            Services.CanvasVideos.PrivacyChanged();
        };
        TracklistStore.Shared = new TracklistStore(options.IsDemo ? null : Path.Combine(DataDirectory, "tracklists.json")) { IsPrivate = () => IsPrivateNow };
        LoopedUploads.Shared = new LoopedUploads(options.IsDemo ? null : Path.Combine(DataDirectory, "looped.json")) { IsPrivate = () => IsPrivateNow };
        LoopedUploads.Shared.Found += (id, seconds) => dispatcher.TryEnqueue(() => Player.LearnLength(seconds, id));
        // Saved lists and the queue may still have the length of the whole file.
        dispatcher.TryEnqueue(() => { foreach (var (id, seconds) in LoopedUploads.Shared.All) Player.LearnLength(seconds, id); });
        Lyrics.IsPrivate = () => IsPrivateNow;
        Private.Changed += () =>
        {
            if (!IsPrivateNow) TracklistStore.Shared.DropPrivate();
            Player.IsPrivate = Private.IsOn;
            Sync.SetPrivate(Private.IsOn);
            Overtone.PrivacyChanged();
            Discord.PrivacyChanged();
            Lyrics.PrivacyChanged();
            Services.CanvasVideos.PrivacyChanged();
            SchedulePrivateEnd();
            Log.Info(Private.IsOn ? $"private session until {Private.Until:u}" : "private session off");
        };
        SchedulePrivateEnd();
        LocalInterface = new LocalInterface(this, dispatcher, allowed: !options.IsSnapshot);
        _identity = Provider.Session.Identity;
        Provider.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IMusicProvider.Session) or nameof(IMusicProvider.AuthStatus)) OnSessionMaybeChanged();
        };
        foreach (var other in _providers.Where(p => p != Provider))
        {
            var known = other.Session.Identity;
            other.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is not (nameof(IMusicProvider.Session) or nameof(IMusicProvider.AuthStatus)) || other.Session.Identity == known) return;
                known = other.Session.Identity;
                // Another service's account changed: its cached pages go (keys carry "soundcloud~" or "library:playlists:soundcloud").
                var raw = other.Id.RawValue();
                Cache.ForgetAccount(k => k.Contains(raw, StringComparison.Ordinal));
                SessionChanged?.Invoke();
            };
        }
        Player.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(PlayerController.Autoplay):
                    Settings.Values.Autoplay = Player.Autoplay;
                    Settings.Save();
                    break;
                case nameof(PlayerController.Volume):
                    Settings.Values.Volume = Player.Volume;
                    Outputs.Changed();
                    Settings.SaveQuietly();
                    break;
                case nameof(PlayerController.NormalizationEnabled):
                    Settings.Values.Normalize = Player.NormalizationEnabled;
                    Settings.Save();
                    break;
            }
        };
        LogPlayback();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _privateEnd;

    /// <summary>One timer for the Private Session's end (none while it's off or on until turned off).</summary>
    private void SchedulePrivateEnd()
    {
        _privateEnd?.Stop();
        if (Private.Until is not { } until || until >= OpenMusic.Core.Library.PrivateSession.Forever) return;
        if (_privateEnd is null)
        {
            _privateEnd = Dispatcher.CreateTimer();
            _privateEnd.IsRepeating = false;
            _privateEnd.Tick += (_, _) =>
            {
                // Late after sleep is fine; early (clock changes) just waits again.
                if (!Private.Refresh()) SchedulePrivateEnd();
            };
        }
        var wait = until - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1);
        _privateEnd.Interval = wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait > TimeSpan.FromDays(20) ? TimeSpan.FromDays(20) : wait;
        _privateEnd.Start();
    }

    /// <summary>Demo runs: a year and a half of made-up listening from the sample songs, so Stats and the Recap have
    /// something to show (evenings mostly, a few favourites played often).</summary>
    private void DemoPlays()
    {
        var tracks = _providers.OfType<MockProvider>().SelectMany(p => p.SampleTracks(30)).ToList();
        if (tracks.Count == 0) return;
        var random = new Random(26);
        var now = DateTimeOffset.Now;
        var plays = new List<OpenMusic.Core.Library.PlayLog.Play>();
        int[] hours = [7, 8, 12, 13, 17, 18, 19, 20, 21, 21, 22, 22, 23, 23, 0];
        for (var day = 540; day >= 1; day--)
        {
            if (random.NextDouble() < 0.18) continue; // a day without music now and then
            var date = now.Date.AddDays(-day);
            var count = 2 + random.Next(9);
            for (var i = 0; i < count; i++)
            {
                // Favourites: the first songs far more often (a square bias).
                var pick = (int)(Math.Pow(random.NextDouble(), 2.2) * tracks.Count);
                var track = tracks[Math.Min(pick, tracks.Count - 1)];
                var at = new DateTimeOffset(date.AddHours(hours[random.Next(hours.Length)]).AddMinutes(random.Next(60)));
                plays.Add(new OpenMusic.Core.Library.PlayLog.Play { Track = track, At = at, Seconds = Math.Min(600, track.Duration ?? 180) });
            }
        }
        PlayLog.MergeRemote(plays.OrderBy(p => p.At));
    }

    /// <summary>Where Canvas clips are kept (the newest 60, about 250 MB at most).</summary>
    public static string CanvasDirectory => Path.Combine(DataDirectory, "cache", "canvas");

    /// <summary>Finds Canvas clips in the demo (--live-canvas): the real YouTube Music, anonymous and saving no sign-in.</summary>
    private YouTubeMusicProvider? _canvasSource;

    /// <summary>Where Canvas clips come from (null in the demo unless --live-canvas): YouTube Music, with the listener's
    /// choices and Windows' own video trimming for chosen stretches.</summary>
    internal ICanvasVideos? CanvasVideos
    {
        get
        {
#if DEBUG
            if (Services.CanvasVideos.Mock is { } mock) return mock;
#endif
            var source = YouTube ?? (Options.LiveCanvas ? _canvasSource ??= new YouTubeMusicProvider(new YouTubeMusicProviderOptions()) : null);
            if (source is null) return null;
            source.CanvasLog ??= text => Log.Info(text);
            source.CanvasAfter = TimeSpan.FromSeconds(8);
            source.CanvasCheck ??= CanvasPicture.CheckAsync;
            source.CanvasStoryboardCheck ??= CanvasPicture.StoryboardAsync;
            source.CanvasChoices ??= Services.CanvasVideos.Choices;
            source.CanvasTrim ??= Services.CanvasVideos.TrimAsync;
            source.CanvasMayAsk ??= MayAskForCanvasAsync;
            source.CanvasElsewhere ??= (song, choice, ct) => SongPacks.AskCanvasAsync(Hub?.Packs, song, choice, ct);
            return _canvasVideos is { } known && known.Source == source ? known.Videos : (_canvasVideos = (source, new YouTubeCanvasVideos(source))).Value.Videos;
        }
    }

    private (YouTubeMusicProvider Source, ICanvasVideos Videos)? _canvasVideos;

    /// <summary>Where the Canvas of one of the listener's files may come from: with Look Up Online off or in a Private Session
    /// nobody is asked.</summary>
    internal OpenMusic.Core.Library.OwnCanvas OwnCanvasOf(Track track) => OpenMusic.Core.Library.OwnShare.Canvas(
        isChosen: Services.CanvasVideos.Choice(track) is not null, hasArtist: track.Artists.Any(a => a.Name.Trim().Length > 0),
        // What stands in for a file has no match of its own: the file's counts.
        isRemoved: Own.Links.HasNone(track.Chosen()), looksUp: Own.LooksUp, isPrivate: IsPrivateNow);

    /// <summary>For <see cref="YouTubeMusicProvider.CanvasMayAsk"/>: a lookup of one of the listener's files goes on only while
    /// such things may be asked. On any thread; matches are read on the UI thread.</summary>
    private Task<bool> MayAskForCanvasAsync(string song)
    {
        if (!song.StartsWith(OpenMusic.Core.Library.OwnSong.IdPrefix, StringComparison.Ordinal)) return Task.FromResult(true);
        // Without an artist no lookup would have begun.
        var file = new Track { Provider = ProviderId.Local, ProviderID = song[OpenMusic.Core.Library.OwnSong.IdPrefix.Length..], Title = "", Artists = [new ArtistRef(null, "?")] };
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Dispatcher.TryEnqueue(() => answer.TrySetResult(OwnCanvasOf(file) == OpenMusic.Core.Library.OwnCanvas.Look))) answer.TrySetResult(false);
        return answer.Task;
    }

    /// <summary>The Canvas for a song from any service: a short loop of its music video on YouTube, or null (none, or
    /// off). The demo has none unless run with --live-canvas.</summary>
    public async Task<CanvasClip?> CanvasAsync(Track track, CancellationToken ct)
    {
        if (!Settings.Values.Canvas || CanvasVideos is not { } videos) return null;
        if (OpenMusic.Core.Library.OwnShare.IsOwnOrFor(track))
        {
            switch (OwnCanvasOf(track))
            {
                case OpenMusic.Core.Library.OwnCanvas.None: return null;
                // The match's, saved with its download, counts too.
                case OpenMusic.Core.Library.OwnCanvas.Saved: return videos.Saved(track)
                    ?? (Services.CanvasVideos.Choice(track) is null && DownloadCenter.Shared.Store.CanvasPath(track) is { } saved ? new CanvasClip.File(saved) : null);
            }
            // A match on YouTube Music is the better thing to start from than a search.
            if (track.IsOwn && Services.CanvasVideos.Choice(track) is null && Own.Links.Of(track) is { Song.Provider: ProviderId.YouTubeMusic } match) track = OpenMusic.Core.Library.OwnShare.StandIn(track, match) ?? track;
        }
        try
        {
            return await videos.ClipAsync(track, ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception e)
        {
            Log.Error("canvas", e);
            return null;
        }
    }

    /// <summary>Its service only shows songs here: Spotify set to Always YouTube Music, or SoundCloud the same.</summary>
    private bool ShownOnly(Track track) => track.Provider switch
    {
        ProviderId.Spotify => Settings.Values.SpotifyPlayback == "youtube",
        ProviderId.SoundCloud => Settings.Values.SoundCloudAlwaysYouTube,
        ProviderId.Local or _ => false,
    };

    /// <summary>The next song's stand-in ahead of time (<see cref="PlayerController.StandInAhead"/>): when another service is
    /// set to play it, and for a Spotify song while the current one already plays from YouTube Music (Spotify couldn't play
    /// it). The engine then prepares and measures it, so Flow and the crossfade reach it.</summary>
    private async Task<Track?> StandInAheadAsync(Track next, Track current)
    {
        if (next.IsOwn) return PlaysElsewhere(next) ? await OwnStandInAsync(next) : null;
        var elsewhere = PlaysElsewhere(next);
        var standingIn = next.Provider == ProviderId.Spotify && Settings.Values.SpotifyFallback && current.Extra.GetValueOrDefault("substituteFrom") == ProviderId.Spotify.RawValue();
        if (!elsewhere && !standingIn) return null;
        // Player.Substitute as set last (a downloaded copy first, see DownloadCenter).
        if (Player.Substitute is not { } substitute) return null;
        var stand = await substitute(next, elsewhere ? new PlaysElsewhereException("another service plays it") : ProviderException.Unplayable("Spotify plays from YouTube Music here"));
        Log.Info(stand is null ? $"stand-in ahead: none for {next.Title}" : $"stand-in ahead: {next.Title} will play from {stand.Provider.RawValue()}");
        return stand;
    }

    /// <summary>A song another service can't play (Spotify without Connect, a SoundCloud Go+ preview) from YouTube Music
    /// instead, as Settings › Playback › When a Song Can't Play says: matched by title, artist and length (iOS
    /// <c>substitute</c>). Null leaves the player to skip it: there is no copy, or the settings want none. Throws when the
    /// other service couldn't be asked: that isn't "no copy".</summary>
    private async Task<Track?> StandInAsync(Track track, Exception error)
    {
        // One of the listener's files: its match or nothing, nobody is asked for a song like it.
        if (track.IsOwn) return await OwnStandInAsync(track);
        // Asked for in the settings: no notice, the copy simply plays.
        if (error is PlaysElsewhereException)
        {
            var copy = PlaysFrom(track) is { } from ? await CopyElsewhereAsync(track, from) : null;
            Log.Info(copy is null ? $"no copy of a {track.Provider.RawValue()} song elsewhere" : $"playing a {track.Provider.RawValue()} song from {copy.Provider.DisplayName()}");
            return copy;
        }
        // The copy the listener picked for this song, whatever the settings say.
        if (StandInChoices.Choice(track.Id) is { } chosen && !Player.RefusedCopies.Contains(chosen.Id)) return OpenMusic.Core.Library.StandIns.StandIn(chosen, track);
        // YouTube refused it (age, removed, blocked, bot check): its SoundCloud copy.
        if (track.Provider == ProviderId.YouTubeMusic) return await SoundCloudCopyAsync(track, error);
        if (!MayStandIn(track.Provider)) return null;
        if (error is ProviderException { Kind: ProviderErrorKind.NotSignedIn or ProviderErrorKind.Network }) return null;
        var stand = await YouTubeCopyAsync(track);
        Log.Info(stand is null
            ? $"no YouTube Music stand-in for a {track.Provider.RawValue()} song ({error.Message})"
            : $"playing a {track.Provider.RawValue()} song from YouTube Music instead ({error.Message})");
        return stand;
    }

    /// <summary>Whether Settings › Playback › When a Song Can't Play lets another service play this one's songs.</summary>
    private bool MayStandIn(ProviderId service)
    {
        var values = Settings.Values;
        return service switch
        {
            ProviderId.YouTubeMusic => values.SoundCloudStandIn && Has(ProviderId.SoundCloud),
            // "Always YouTube Music" has no Connect to fall back from: every Spotify song plays its match.
            ProviderId.Spotify => values.SpotifyPlayback == "youtube" || values.SpotifyFallback,
            ProviderId.SoundCloud => values.SoundCloudAlwaysYouTube || (values.SoundCloudPreviewFallback ?? values.SpotifyFallback),
            _ => values.SpotifyFallback,
        };
    }

    /// <summary>The YouTube Music copy of a song from another service; throws when YouTube Music couldn't be asked.</summary>
    private async Task<Track?> YouTubeCopyAsync(Track track)
    {
        if (YouTube is { } youtube) return await youtube.MatchSongAsync(track, throwOffline: true, throwFailed: true, refused: Player.RefusedCopies);
        // The demo: the mock catalog's best match, the same way.
        var mock = ProviderFor(ProviderId.YouTubeMusic);
        var query = string.Join(' ', new[] { track.Artists.FirstOrDefault()?.Name, track.Title }.Where(s => !string.IsNullOrEmpty(s)));
        var results = await mock.SearchAsync(query, SearchScope.Songs);
        var hit = StandInChoices.Choice(track.Id) ?? OpenMusic.Providers.YouTube.SongMatcher.Best(results.Tracks.Where(t => !Player.RefusedCopies.Contains(t.Id)), track, 10, minimum: 4);
        return hit is null ? null : OpenMusic.Core.Library.StandIns.StandIn(hit, track);
    }

    /// <summary>Crossfade length, curve, Gapless Albums and Fade on Play &amp; Pause from Settings, to the player and the
    /// engine, and the equalizer to the audio (applied at once, also mid-song).</summary>
    private void ApplyPlaybackSettings()
    {
        var values = Settings.Values;
        // The speakers picked in Devices, the volume panel or Settings › Playback (null: Windows' default). Before the
        // rest: the player hands its own device to the engine along with every other sound setting.
        if (Player.OutputDeviceId != values.OutputDevice) Player.OutputDeviceId = values.OutputDevice;
        if (Engine.OutputDeviceId != values.OutputDevice) Engine.OutputDeviceId = values.OutputDevice;
        Player.CrossfadeDuration = Math.Clamp(values.CrossfadeSeconds, 0, PlayerController.MaxCrossfade);
        Player.SoftNext = values.SoftNext;
        var style = new CrossfadeStyle(CrossfadeCurves.Parse(values.CrossfadeCurve), values.GaplessAlbums, values.FadeOnPause, values.SkipSilence);
        if (Engine.Style != style) Engine.Style = style;
        // Before the equalizer goes to the audio: another output may bring its own (and its own volume).
        Outputs.Switched(OutputKey());
        Outputs.Changed();
        EqualizerHost.Publish(values.Equalizer);
        // Settings saved (a transition, Flow switched off, ...): plans are made again on every tick anyway; this lets a
        // pair that failed try again and calls off a waiting start when Flow is off.
        Engine.InvalidateFlowPlan();
    }

    /// <summary>The output playing now for <see cref="Outputs"/>: the one picked, else Windows' default.</summary>
    private string OutputKey()
    {
        if (Settings.Values.OutputDevice is { Length: > 0 } picked) return picked;
        try
        {
            return Windows.Media.Devices.MediaDevice.GetDefaultAudioRenderId(Windows.Media.Devices.AudioDeviceRole.Default) is { Length: > 0 } id ? id : "default";
        }
        catch (Exception e)
        {
            Log.Info($"output: no default device ({e.Message})");
            return "default";
        }
    }

    /// <summary>Headphones plugged in, Bluetooth speakers connected: Windows' default output changes, and with it the
    /// sound Remember per Output Device brings back.</summary>
    private void WatchDefaultOutput()
    {
        try
        {
            Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged += (_, e) =>
            {
                if (e.Role == Windows.Media.Devices.AudioDeviceRole.Default) Dispatcher.TryEnqueue(() => Outputs.Switched(OutputKey()));
            };
        }
        catch (Exception e)
        {
            Log.Info($"output: can't follow the default device ({e.Message})");
        }
    }

    private void OnSessionMaybeChanged()
    {
        var session = Provider.Session;
        if (session.Identity == _identity) return;
        var settled = session.Identity.Kind != SessionIdentityKind.Changing;
        Log.Info($"session: {_identity.Kind} -> {session.Identity.Kind}");
        _identity = session.Identity;
        Cache.Clear();
        SessionVersion++;
        if (settled) _ = Task.Run(() => DiskCache.Retain(Provider.Id, session));
        SessionChanged?.Invoke();
    }

    /// <summary>Demo runs: two playlists of the sample songs, one of them tagged across services to show a mixed list.</summary>
    private static IEnumerable<OpenMusic.Core.Library.Mix> DemoMixes(MockProvider mock, IReadOnlyList<MockProvider> all)
    {
        // Every fourth song from Spotify's or SoundCloud's mock catalog, so the mixes really mix services.
        var others = all.Where(p => p.Id != mock.Id).Select(p => p.SampleTracks(24)).ToList();
        var tracks = mock.SampleTracks(24).Select((t, i) => i % 4 == 1 && others.Count > 0 && others[(i / 4) % others.Count].Count > i ? others[(i / 4) % others.Count][i] : t).ToList();
        var now = DateTimeOffset.UtcNow;
        yield return new OpenMusic.Core.Library.Mix
        {
            Id = Guid.Parse("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162"), Title = "Late Night Drive",
            Tracks = tracks.Take(12).ToList(),
            Created = now.AddDays(-12), Updated = now.AddHours(-3),
        };
        yield return new OpenMusic.Core.Library.Mix
        {
            Id = Guid.Parse("0C9B8A7F-6E5D-4C3B-2A19-08F7E6D5C4B3"), Title = "Sunday Morning",
            Tracks = tracks.Skip(12).Take(9).ToList(), Created = now.AddDays(-30), Updated = now.AddDays(-2),
        };
    }

    /// <summary>State changes, errors and (while playing) the position after a start or a seek and once a minute go to the
    /// log, so playback can be checked over SSH where nobody can listen.</summary>
    private void LogPlayback()
    {
        var positions = new PositionLog();
        // In a Private Session the songs' titles stay out of the log (they're written as "(private)"): the one playing
        // and the next ones, which the engine prepares and names before they play.
        // Those of the listener's own files never get there: a title may be the file's name.
        void HidePrivate()
        {
            if (Player.Current is { } current) Hide(current);
            foreach (var next in Player.UpNext.Take(2)) Hide(next.Track);
        }
        void Hide(Track track)
        {
            if (IsPrivateNow || OpenMusic.Core.Library.OwnShare.IsOwnOrFor(track)) Log.HideSong(track);
        }
        Private.Changed += HidePrivate;
        Player.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(PlayerController.Current):
                    HidePrivate();
                    break;
                case nameof(PlayerController.State):
                    HidePrivate();
                    if (!Player.IsPlaying) positions.Reset();
                    Log.Info($"player: {Player.State} {Player.Current?.Title} at {Player.CurrentTime:0.0}s");
                    break;
                case nameof(PlayerController.LastError) when Player.LastError is { } error:
                    Log.Error($"player: {error}");
                    break;
                case nameof(PlayerController.CurrentTime) when Player.IsPlaying && positions.IsDue(Player.CurrentTime, DateTime.UtcNow):
                    Log.Info($"player: position {Player.CurrentTime:0.00}s engine {Engine.ActivePlayer.PlaybackSession.Position.TotalSeconds:0.00}s of {Player.Duration:0}s ({Player.Current?.Title})");
                    break;
            }
        };
    }

    /// <summary>
    /// Restores the saved sign-in (its first, local step: the network check runs on behind it) and the saved queue
    /// (paused, nothing loaded). In demo runs, cues the demo song instead.
    /// </summary>
    public async Task StartAsync()
    {
        Overtone.Start();
        Discord.Start();
        Hub.Start();
        if (YouTube is { } youtube)
        {
            var restore = youtube.RestoreSessionAsync();
            _ = restore.ContinueWith(t => Log.Error("restore sign-in", t.Exception!), TaskContinuationOptions.OnlyOnFaulted);
            // Wait for the saved cookies to be installed (or a quarter second at most), so the first Home request and the
            // disk cache use the right account. The check with YouTube keeps running.
            if (File.Exists(Path.Combine(Dpapi.SecretsDirectory, ProtectedFileCredentialStore.CredentialsFile)))
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(250);
                while (youtube.CurrentCredentials is null && !restore.IsCompleted && DateTime.UtcNow < deadline) await Task.Delay(10);
            }
            _identity = Provider.Session.Identity;
        }
        if (SoundCloud is { } soundcloud)
        {
            // Its own token check runs on in the background; the library shows once it's back.
            _ = soundcloud.RestoreSessionAsync().ContinueWith(t => Log.Error("restore SoundCloud sign-in", t.Exception!), TaskContinuationOptions.OnlyOnFaulted);
        }
        if (Spotify is { } spotify)
            _ = spotify.RestoreSessionAsync().ContinueWith(t => Log.Error("restore Spotify sign-in", t.Exception!), TaskContinuationOptions.OnlyOnFaulted);
        var restored = false;
        try
        {
            restored = Persistence is not null && await Persistence.RestoreAsync();
        }
        catch (Exception e)
        {
            // A queue that can't be put back must never keep the window from opening.
            Log.Error("restore", e);
        }
        // queue.json holds the queue and History.
        ReportFileProblem("History", Persistence?.Store.Problem);
        // The play log starts with what History already holds (once: the same play isn't added twice).
        PlayLog.Merge(Player.RecentlyPlayed);
        if (Mock is { } mock)
        {
            if (!restored && mock.DemoNowPlaying is { } demo)
            {
                var entries = demo.Tracks.Select(t => new QueueEntry(t, context: PlaybackContext.ForAlbum(demo.Album))).ToList();
                Player.Load(entries, demo.Index, Options.Position ?? demo.Position, shuffle: false, RepeatMode.Off, autoplay: Options.Play);
            }
            else if (!restored)
            {
                var tracks = mock.SampleTracks(12);
                Player.Load(tracks.Select(t => new QueueEntry(t)).ToList(), 0, 0, false, RepeatMode.Off, Options.Play);
            }
            else if (Options.Play)
            {
                Player.Resume();
            }
            // History to look at: sample songs heard over the last days.
            if (Player.RecentlyPlayed.Count == 0)
            {
                var now = DateTimeOffset.Now;
                Player.MergeHistory(mock.SampleTracks(30).Skip(6).Take(14)
                    .Select((t, i) => new PlayedTrack(t, now.AddMinutes(-(i * i * 37 + 12)))));
            }
        }
        else if (restored && Options.Play)
        {
            Player.Resume();
        }
        Persistence?.Start();
        Hub.QueueIsBack();
    }
}

/// <summary>Results of browse calls for this session and account, so going back to a page shows it at once. Emptied
/// whenever the account changes.</summary>
public sealed class BrowseCache
{
    private readonly KeptItems _items = new();

    /// <inheritdoc cref="KeptItems.IsStale"/>
    public bool IsStale(string key) => _items.IsStale(key);

    /// <inheritdoc cref="KeptItems.IsMissing"/>
    public bool IsMissing(string key) => _items.IsMissing(key);

    /// <inheritdoc cref="KeptItems.NoteMissed"/>
    public void NoteMissed(string key) => _items.NoteMissed(key);

    /// <inheritdoc cref="KeptItems.Touch"/>
    public void Touch(string key) => _items.Touch(key);

#if DEBUG
    /// <summary>Debug self-test (<c>age-cache</c>): everything kept counts as loaded long ago.</summary>
    public void AgeAll() => _items.AgeAll();
#endif

    public Task<T> GetAsync<T>(string key, Func<Task<T>> load) where T : notnull =>
        _items.TryGet<T>(key, out var value) ? Task.FromResult(value) : LoadAsync(key, load);

    /// <summary>Asks again, whatever is kept; the new answer replaces it once it's there (a failure leaves it).</summary>
    public async Task<T> LoadAsync<T>(string key, Func<Task<T>> load) where T : notnull
    {
        var session = App.Services.Provider.Session;
        var changes = _accountChanges;
        var loaded = await load();
        // What came back for an account that is no longer current is neither kept nor shown (the page reloads for the
        // new one; Run treats the cancellation as quiet). Another service's account too (audit 2026-12-20, BUG-32).
        if (App.Services.Provider.Session != session || ChangedSince(changes, key))
            throw new OperationCanceledException("The account changed during the request.");
        Set(key, loaded);
        return loaded;
    }

    public bool TryGet<T>(string key, out T value) => _items.TryGet(key, out value);

    public void Set(string key, object value) => _items.Set(key, value);

    public void Remove(string key)
    {
        _items.Remove(key);
        // Changed here: the copy on disk goes as well.
        if (key.StartsWith("playlist:", StringComparison.Ordinal) && App.Services.Resolve(key["playlist:".Length..]) is var (service, id))
            Songless.Devices.KeptPages.Shared?.Forget(Songless.Devices.KeptPages.PlaylistKey(service.Id, id));
    }

    public void RemoveWhere(Func<string, bool> match) => _items.RemoveWhere(match);

    private int _accountChanges;
    private readonly List<(int At, Func<string, bool> Match)> _changes = [];

    /// <summary>Another service's account changed: its pages go, and an answer asked for before isn't kept.</summary>
    public void ForgetAccount(Func<string, bool> match)
    {
        lock (_changes)
        {
            _changes.Add((++_accountChanges, match));
            if (_changes.Count > 16) _changes.RemoveAt(0);
        }
        _items.RemoveWhere(match);
    }

    /// <summary>Whether an account the key belongs to changed after change number <paramref name="at"/>.</summary>
    private bool ChangedSince(int at, string key)
    {
        // More changes than are remembered: can't tell, so not kept.
        lock (_changes) return _accountChanges - at > _changes.Count || _changes.Exists(c => c.At > at && c.Match(key));
    }

    public void Clear() => _items.Clear();
}

/// <summary>The demo's Spotify without Connect: every song fails to load with <paramref name="why"/>.</summary>
internal sealed class UnplayableResolver(string why) : IStreamResolver
{
    public Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct) => throw ProviderException.Unplayable(why);
}
