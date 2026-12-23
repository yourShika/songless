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
        foreach (var (name, check) in new (string, Func<string?>)[] { ("search-sign-out", () => SearchSignOut(model, pump, wait)) }.Concat(DownloadChecks.All(model, shell, pump)))
        {
            var problem = check();
            Console.WriteLine(problem is null ? $"PASS {name}" : $"FAIL {name}: {problem}");
            if (problem is not null) failed++;
        }
        return failed == 0 ? 0 : 1;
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
