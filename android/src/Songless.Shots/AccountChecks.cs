using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using Songless.Mobile.App;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;
using Songless.Mobile.Views;

/// <summary>
/// <c>songless-shots &lt;folder&gt; --checks</c>: what the app keeps when an account changes during a request, with the demo's
/// services (no network). Draws nothing; says PASS or FAIL for each and ends with 1 when one failed.
/// </summary>
internal static class AccountChecks
{
    public static int Run(AppModel model, Shell shell, Action<double> pump, Action<Task> wait, IReadOnlySet<string> only)
    {
        var failed = 0;
        foreach (var (name, check) in new (string, Func<string?>)[] { ("search-sign-out", () => SearchSignOut(model, pump, wait)),
            ("main-service", () => MainService(model, pump, wait)),
            ("editor-as-played", () => EditorAsPlayed(model, pump, wait)),
            ("flow-editor", () => FlowChecks.Editor(model, pump, wait)),
            ("flow-queue-line", FlowChecks.QueueLine),
            ("flow-spoken-choices", () => FlowChecks.SpokenChoices(model, shell, pump)),
            ("flow-spoken-queue", () => FlowChecks.SpokenQueue(model, shell, pump)),
            ("flow-mark-motion", () => FlowMotion.Mark(model, shell, pump)),
            ("flow-mark-calm", () => FlowMotion.Calm(model, shell, pump)),
            ("flow-words-motion", () => FlowMotion.Words(model, shell, pump)),
            ("flow-queue-motion", () => FlowMotion.Queue(model, shell, pump)),
            ("silence-by-audio", () => SilenceByAudio(wait)),
            ("damaged-settings", DamagedSettings),
            ("liked-once", () => LikedOnce(model, wait)),
            ("liked-rows", () => LikedRows(model, pump)),
            ("liked-offline", () => LikedOffline(model, shell, pump, wait)) }.Concat(LyricsChecks.All(model, shell, pump)).Concat(EditorPauseChecks.All(model, shell, pump)).Concat(EditorShots.All(model, shell, pump)).Concat(PlaceChecks.All(model, shell, wait)).Concat(TempoChecks.All(model, shell, wait)).Concat(OwnTransitionChecks.All(model, shell, pump, wait)).Concat(DownloadChecks.All(model, shell, pump)).Concat(CoverChecks.All(model, pump)).Concat(OwnChecks.All(model, shell, pump, wait)).Concat(CantPlayChecks.All(model, shell, pump, wait)).Concat(MarkChecks.All(model, shell, pump, wait)).Concat(ServerChecks.All(model, shell)))
        {
            if (only.Count > 0 && !only.Contains(name)) continue;
            var problem = check();
            Console.WriteLine(problem is null ? $"PASS {name}" : $"FAIL {name}: {problem}");
            if (problem is not null) failed++;
        }
        return failed == 0 ? 0 : 1;
    }

    /// <summary>One value that can't be read costs only itself, and a file that can't be read is still there after the defaults
    /// were written.</summary>
    private static string? DamagedSettings()
    {
        var folder = Directory.CreateTempSubdirectory("songless-settings-").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, """{"Theme":"dark","Flow":{"flowTaste":{"intensity":40.5,"harmony":"yes","bassHandover":false}}}""");
            var read = MobileSettings.Load(path);
            if (read.Theme != "dark" || read.Flow.Taste != new FlowTaste { Intensity = 41, BassHandover = false }) return "one value took the others with it";
            const string damaged = """{"Theme":"dark","Crossfade":""";
            File.WriteAllText(path, damaged);
            MobileSettings.Load(path).Flush();
            if (!File.Exists(path)) return "the defaults weren't written";
            return Directory.GetFiles(folder, "settings.broken-*.json") is [var kept] && File.ReadAllText(kept) == damaged ? null : "the damaged file is gone";
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>Main Service YouTube Music: a Spotify song it has too plays from there with Only This Service, one it hasn't
    /// from Spotify, and Home shows no other service. Set back, all is as before.</summary>
    private static string? MainService(AppModel model, Action<double> pump, Action<Task> wait)
    {
        var you = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic);
        var spotify = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.Spotify);
        var playback = model.Settings.SpotifyPlayback;
        // Spotify plays its songs itself, or they'd come from YouTube Music without the setting.
        model.Settings.SpotifyPlayback = "connect";
        try
        {
            var there = you.SearchAsync("love", SearchScope.Songs);
            var here = spotify.SearchAsync("love", SearchScope.Songs);
            wait(Task.WhenAll(there, here));
            var both = here.Result.Tracks.First(t => there.Result.Tracks.Any(y => y.Title == t.Title));
            var alone = here.Result.Tracks.First(t => there.Result.Tracks.All(y => y.Title != t.Title));

            if (From(both) is var before && before != ProviderId.Spotify) return $"All Services: the Spotify song played from {before}";
            Use("youtubeMusic", only: true);
            if (From(both) is var copy && copy != ProviderId.YouTubeMusic) return $"the song YouTube Music has too played from {copy}";
            if (From(alone) is var own && own != ProviderId.Spotify) return $"the song only Spotify has played from {own}";
            var home = model.ShelvesAsync(ProviderCapabilities.Home);
            wait(home);
            if (home.Result.Count == 0 || home.Result.Any(s => s.Service != ProviderId.YouTubeMusic)) return "Home shows another service";
            Use("youtubeMusic", only: false);
            home = model.ShelvesAsync(ProviderCapabilities.Home);
            wait(home);
            if (home.Result.All(s => s.Service != ProviderId.Spotify)) return "without Only This Service, Home hides Spotify";
            Use("", only: false);
            return From(both) is var after && after != ProviderId.Spotify ? $"set back, the Spotify song played from {after}" : null;
        }
        finally
        {
            model.Settings.SpotifyPlayback = playback;
            Use("", only: false);
            model.Player.Pause();
        }

        void Use(string service, bool only)
        {
            (model.Settings.MainService, model.Settings.OnlyMainService) = (service, only);
            model.UseMainService();
        }

        ProviderId? From(Track song)
        {
            model.Player.Play(song, new PlaybackContext(PlaybackContextKind.Search, "love"));
            pump(1);
            return model.Player.Current?.Provider;
        }
    }

    /// <summary>The transition editor measures the copy that will play: a SoundCloud song's from YouTube Music, where that is
    /// the main service.</summary>
    private static string? EditorAsPlayed(AppModel model, Action<double> pump, Action<Task> wait)
    {
        var you = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic);
        var beats = model.Beats;
        try
        {
            (model.Settings.MainService, model.Settings.OnlyMainService) = (ProviderId.YouTubeMusic.RawValue(), true);
            model.UseMainService();
            var source = new Recording();
            model.Beats = new FlowAnalyzer(null, new Songless.Mobile.Audio.SongDecoder(source, (_, _) => Task.FromResult<Songless.Mobile.Audio.ISongAudio?>(new Sound(1)))) { AudioOf = model.Downloads.AudioId };
            var copies = 0;
            // The demo's SoundCloud has no songs of its own.
            foreach (var song in you.SampleTracks(4).Select((t, i) => t with { Provider = ProviderId.SoundCloud, ProviderID = $"editor{i}" }))
            {
                var asked = model.AsPlayedAsync(song);
                wait(asked);
                model.Player.Play(song, new PlaybackContext(PlaybackContextKind.Search, "love"));
                pump(1);
                if (model.Player.Current is not { } plays || SongKey.Of(plays) != song.Id) continue;
                if (asked.Result?.Id != plays.Id) return $"it measures {asked.Result?.Id}, {plays.Id} plays";
                if (plays.Id == song.Id) continue;
                copies++;
                wait(FlowLab.MeasureAsync(song, detailed: true));
                if (FlowLab.AudioOf(song) != plays.Id) return $"it takes {FlowLab.AudioOf(song)} for what plays, not {plays.Id}";
            }
            if (copies == 0) return "no song of the demo plays from YouTube Music";
            // YouTube Music can't be asked: what was measured of the song's own audio isn't what will play.
            var listed = you.SampleTracks(1)[0] with { Provider = ProviderId.SoundCloud, ProviderID = "editor-unasked" };
            wait(model.Beats.InfoAsync(listed));
            if (model.Beats.Cached(listed) is null) return "its own audio wasn't measured";
            you.SearchFailure = ProviderException.Network("away");
            var measured = FlowLab.MeasureAsync(listed, detailed: true);
            wait(measured);
            return measured.Result is null ? null : "it takes the song's own audio for the copy it couldn't ask for";
        }
        finally
        {
            (model.Beats, you.SearchFailure) = (beats, null);
            (model.Settings.MainService, model.Settings.OnlyMainService) = ("", false);
            model.UseMainService();
            model.Player.Pause();
        }
    }

    /// <summary>A song liked on YouTube Music and on Spotify plays once in Liked Songs, and is saved once.</summary>
    private static string? LikedOnce(AppModel model, Action<Task> wait)
    {
        var you = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic);
        var spotify = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.Spotify);
        var there = you.SearchAsync("love", SearchScope.Songs);
        var here = spotify.SearchAsync("love", SearchScope.Songs);
        wait(Task.WhenAll(there, here));
        var one = here.Result.Tracks.First(t => there.Result.Tracks.Any(y => y.Title == t.Title));
        var other = there.Result.Tracks.First(t => t.Title == one.Title);
        var (wasLiked, wasOther) = (spotify.IsLiked(one), you.IsLiked(other));
        try
        {
            wait(Task.WhenAll(spotify.SetLikedAsync(one, true), you.SetLikedAsync(other, true)));
            wait(model.PlayLikedAsync(false));
            var played = model.Player.Queue.Count(e => e.Track.Id == one.Id || e.Track.Id == other.Id);
            if (played != 1) return $"the song liked on both services is in the queue {played} times";
            var copies = model.Downloads.CopiesAsync([one, other]);
            wait(copies);
            return copies.Result.Count == 1 ? null : $"{copies.Result.Count} of its 2 copies are left out of Download Liked Songs";
        }
        finally
        {
            wait(Task.WhenAll(spotify.SetLikedAsync(one, wasLiked), you.SetLikedAsync(other, wasOther)));
            model.Player.Pause();
        }
    }

    /// <summary>A song's silence is kept for the recording that was decoded: the same track has another one once its original
    /// is downloaded, and what the player has open keeps its own.</summary>
    private static string? SilenceByAudio(Action<Task> wait)
    {
        var track = new Track { Provider = ProviderId.SoundCloud, ProviderID = "copy", Title = "Song", Extra = new Dictionary<string, string> { ["substituteFor"] = "youtubeMusic:original" } };
        var source = new Recording { AudioId = track.Id };
        var saved = false;
        var meter = new Songless.Mobile.Audio.SilenceMeter(null, new Songless.Mobile.Audio.SongDecoder(source, (_, _) => Task.FromResult<Songless.Mobile.Audio.ISongAudio?>(new Sound(source.Silent))))
        {
            KeyOf = t => saved ? "youtubeMusic:original" : t.Id,
        };
        var told = new List<string>();
        meter.OnMeasured = (id, _) => told.Add(id);
        source.Silent = 2;
        var stream = meter.InfoAsync(track);
        wait(stream);
        (saved, source.AudioId, source.Silent) = (true, "youtubeMusic:original", 4);
        if (meter.Cached(track) is not null) return "the file is taken for the stream measured before";
        var file = meter.InfoAsync(track);
        wait(file);
        if (stream.Result is not { } first || file.Result is not { } second) return "not measured";
        if (first.IntroSkip == second.IntroSkip) return "both recordings start alike";
        if (meter.Cached(track.Id)?.IntroSkip != first.IntroSkip) return "what is open lost its own measurement";
        return told.SequenceEqual([track.Id, "youtubeMusic:original"]) ? null : $"shared as {string.Join(", ", told)}";
    }

    private sealed class Recording : IStreamResolver
    {
        public string? AudioId { get; set; }
        public double Silent { get; set; }
        public Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct) =>
            Task.FromResult(new PlayableStream(new Uri("file:///song.m4a")) { AudioId = AudioId });
    }

    /// <summary>Silent at first, then a tone.</summary>
    private sealed class Sound(double silent) : Songless.Mobile.Audio.ISongAudio
    {
        public float[] Decode(double from, double? to, CancellationToken ct, bool exact = false) =>
            [.. Enumerable.Range(0, (int)(30 * FlowAnalyzer.Rate)).Select(i => i < silent * FlowAnalyzer.Rate ? 0f : 0.5f * MathF.Sin(i * 0.2f))];
        public void Dispose() { }
    }

    /// <summary>A song liked on two services, SoundCloud's shown but played from YouTube Music: YouTube Music's is the row, and
    /// SoundCloud's as soon as its own audio is on this phone. The same rule as on Windows and iPhone.</summary>
    private static string? LikedRows(AppModel model, Action<double> pump)
    {
        var always = model.Settings.SoundCloudAlwaysYouTube;
        var song = new Track { ProviderID = "row", Provider = ProviderId.SoundCloud, Title = "One Row", Artists = [new ArtistRef(null, "Demo Band")], Duration = 200 };
        List<MediaItem> liked = [MediaItem.Of(song), MediaItem.Of(song with { ProviderID = "row2", Provider = ProviderId.YouTubeMusic })];
        model.Settings.SoundCloudAlwaysYouTube = true;
        try
        {
            if (Row() is var listed && listed != ProviderId.YouTubeMusic) return $"played from YouTube Music, the row was {listed}'s";
            if (!Download(model, song, pump)) return "it wasn't downloaded";
            return Row() is var kept && kept != ProviderId.SoundCloud ? $"downloaded, the row was {kept}'s" : null;
        }
        finally
        {
            model.Downloads.RemoveAll();
            model.Settings.SoundCloudAlwaysYouTube = always;
        }

        ProviderId? Row() => LibraryListPage.OneRowEach(liked) is [var one] ? one.Provider : null;
    }

    /// <summary>Main Service Spotify, and YouTube Music's copy of a song liked on both is downloaded: Spotify's is the row, and
    /// YouTube Music's while there is no connection, on the open page and in what plays.</summary>
    private static string? LikedOffline(AppModel model, Shell shell, Action<double> pump, Action<Task> wait)
    {
        var you = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic);
        var spotify = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.Spotify);
        var there = you.SearchAsync("love", SearchScope.Songs);
        var here = spotify.SearchAsync("love", SearchScope.Songs);
        wait(Task.WhenAll(there, here));
        var one = here.Result.Tracks.First(t => there.Result.Tracks.Any(y => y.Title == t.Title));
        var other = there.Result.Tracks.First(t => t.Title == one.Title);
        var (wasLiked, wasOther, playback) = (spotify.IsLiked(one), you.IsLiked(other), model.Settings.SpotifyPlayback);
        try
        {
            (model.Settings.MainService, model.Settings.SpotifyPlayback) = (ProviderId.Spotify.RawValue(), "connect");
            model.UseMainService();
            wait(Task.WhenAll(spotify.SetLikedAsync(one, true), you.SetLikedAsync(other, true)));
            model.Forget("library:");
            var page = new LibraryListPage(LibraryKind.LikedSongs);
            model.Open(page);
            pump(1.5);
            var list = page.GetVisualDescendants().OfType<Lazy>().First();
            model.Downloads.ForceOffline(true);
            pump(0.5);
            model.Downloads.ForceOffline(null);
            pump(0.5);
            if (page.GetVisualDescendants().OfType<Lazy>().First() != list) return "nothing was downloaded, and the list was made anew";
            if (!Download(model, other, pump)) return "it wasn't downloaded";
            string? Rows(string when, ProviderId wanted)
            {
                List<ProviderId> rows = [.. page.Songs.Where(t => t.Id == one.Id || t.Id == other.Id).Select(t => t.Provider)];
                if (!rows.SequenceEqual([wanted])) return $"{when}, the rows were {string.Join(", ", rows)}";
                wait(model.PlayLikedAsync(false));
                List<ProviderId> played = [.. model.Player.Queue.Where(e => SongKey.Of(e.Track) is var id && (id == one.Id || id == other.Id)).Select(e => e.Track.Provider)];
                return played.SequenceEqual([wanted]) ? null : $"{when}, {string.Join(", ", played)} played";
            }
            if (Rows("online", ProviderId.Spotify) is { } online) return online;
            model.Downloads.ForceOffline(true);
            pump(0.5);
            if (Rows("offline", ProviderId.YouTubeMusic) is { } offline) return offline;
            model.Downloads.ForceOffline(null);
            pump(0.5);
            return Rows("online again", ProviderId.Spotify);
        }
        finally
        {
            model.Downloads.ForceOffline(null);
            shell.Stack.Pop();
            pump(0.8);
            model.Player.Pause();
            model.Downloads.RemoveAll();
            (model.Settings.MainService, model.Settings.SpotifyPlayback) = ("", playback);
            model.UseMainService();
            wait(Task.WhenAll(spotify.SetLikedAsync(one, wasLiked), you.SetLikedAsync(other, wasOther)));
            model.Forget("library:");
        }
    }

    /// <summary>As the app does it, from a file. False when it isn't there at the end.</summary>
    private static bool Download(AppModel model, Track song, Action<double> pump)
    {
        model.Streams.ForAll(new DownloadChecks.Quick());
        model.Downloads.Download([song]);
        for (var i = 0; i < 200 && model.Downloads.PendingCount > 0; i++) pump(0.05);
        return model.Downloads.IsDownloaded(song);
    }

    /// <summary>Signed out of Spotify while a search asks it (audit 2026-12-20, BUG-32): neither what comes nor what is kept
    /// has Spotify's songs, and the same search later doesn't bring them back from the cache.</summary>
    private static string? SearchSignOut(AppModel model, Action<double> pump, Action<Task> wait)
    {
        var spotify = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.Spotify);
        if (!spotify.AuthStatus.IsSignedIn) spotify.SignIn();
        var query = spotify.SampleTracks(1)[0].Title;
        var key = $"search:{SearchScope.Songs}:{query.ToLowerInvariant()}";
        model.Forget("search:");
        spotify.Latency = TimeSpan.FromSeconds(1);
        try
        {
            var search = model.SearchAsync(query, SearchScope.Songs);
            pump(0.3);
            if (search.IsCompleted) return "the search was over before the sign-out";
            wait(spotify.SignOutAsync());
            wait(search);
            if (search.Result.Tracks.Any(t => t.Provider == ProviderId.Spotify)) return "the signed-out account's songs came back";
            if (model.Cached<SearchResults>(key) is { } kept && kept.Tracks.Any(t => t.Provider == ProviderId.Spotify)) return "the signed-out account's songs were kept";
            if (model.Cached<SearchResults>(key) is null) return "the new account's answer wasn't kept";
            // Signed in again: Spotify is searched again, not left out by what was kept for the signed-out account.
            spotify.Latency = TimeSpan.Zero;
            spotify.SignIn();
            var again = model.SearchAsync(query, SearchScope.Songs);
            wait(again);
            return again.Result.Tracks.Any(t => t.Provider == ProviderId.Spotify) ? null : "signed in again, Spotify's songs didn't come";
        }
        finally
        {
            spotify.Latency = TimeSpan.Zero;
            if (!spotify.AuthStatus.IsSignedIn) spotify.SignIn();
            model.Forget("search:");
        }
    }
}
