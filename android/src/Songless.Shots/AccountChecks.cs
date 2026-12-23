using OpenMusic.Core;
using OpenMusic.Core.Mock;
using Songless.Mobile.App;

/// <summary>
/// <c>songless-shots &lt;folder&gt; --checks</c>: what the app keeps when an account changes during a request, with the demo's
/// services (no network). Draws nothing; says PASS or FAIL for each and ends with 1 when one failed.
/// </summary>
internal static class AccountChecks
{
    public static int Run(AppModel model, Shell shell, Action<double> pump, Action<Task> wait)
    {
        var failed = 0;
        foreach (var (name, check) in new (string, Func<string?>)[] { ("search-sign-out", () => SearchSignOut(model, pump, wait)),
            ("main-service", () => MainService(model, pump, wait)), ("liked-once", () => LikedOnce(model, wait)) }.Concat(DownloadChecks.All(model, shell, pump)))
        {
            var problem = check();
            Console.WriteLine(problem is null ? $"PASS {name}" : $"FAIL {name}: {problem}");
            if (problem is not null) failed++;
        }
        return failed == 0 ? 0 : 1;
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
