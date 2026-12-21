using System.Net;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.SoundCloud;
using OpenMusic.Providers.YouTube;

namespace OpenMusic.Core.Tests;

/// <summary>Convert and Import's song lookup (<see cref="PlaylistMatch"/>, the logic under the app's PlaylistTransfer).</summary>
public class PlaylistMatchTests
{
    private static Track Song(string id, string title, string artist, double? duration, ProviderId provider = ProviderId.YouTubeMusic, bool playable = true) => new()
    {
        ProviderID = id, Provider = provider, Title = title, Artists = artist.Length == 0 ? [] : [new ArtistRef(null, artist)],
        Duration = duration, IsPlayable = playable,
    };

    private static PlaylistFileEntry Entry(string title, string artist = "", double? duration = null) =>
        new() { Title = title, Artist = artist, Duration = duration };

    [Fact]
    public async Task TheBestPlayableMatchIsTaken()
    {
        var youtube = new FakeProvider
        {
            SearchResult = new SearchResults
            {
                Tracks =
                [
                    Song("blocked", "Midnight City", "M83", 244, playable: false),
                    Song("cover", "Midnight City", "Some Cover Band", 244),
                    Song("long", "Midnight City (Extended Mix)", "M83", 420),
                    Song("right", "Midnight City", "M83", 243),
                ],
            },
        };

        var found = await PlaylistMatch.FindAsync(youtube, Entry("Midnight City", "M83", 244), null, CancellationToken.None);

        Assert.Equal("right", found?.ProviderID);
        Assert.Equal(1, youtube.Searches);
        // Another artist's song of that name isn't it.
        Assert.Null(await PlaylistMatch.FindAsync(youtube, Entry("Midnight City", "Somebody Else", 244), null, CancellationToken.None));
    }

    [Fact]
    public async Task WithoutAnArtistTheTitleMustMatchExactly()
    {
        var youtube = new FakeProvider { SearchResult = new SearchResults { Tracks = [Song("near", "Intro Theme Two", "X", null)] } };
        Assert.Equal(4, PlaylistMatch.Minimum(Entry("Intro").Target(ProviderId.YouTubeMusic)));
        Assert.Equal(6, PlaylistMatch.Minimum(Entry("Intro", "A & B").Target(ProviderId.YouTubeMusic)));

        Assert.Null(await PlaylistMatch.FindAsync(youtube, Entry("Intro Theme"), null, CancellationToken.None));
        youtube.SearchResult = new SearchResults { Tracks = [Song("exact", "Intro Theme (Remastered)", "X", null)] };
        Assert.Equal("exact", (await PlaylistMatch.FindAsync(youtube, Entry("Intro Theme"), null, CancellationToken.None))?.ProviderID);
    }

    [Fact]
    public async Task AnEmptyEntryIsNotSearchedFor()
    {
        var youtube = new FakeProvider();
        Assert.Null(await PlaylistMatch.FindAsync(youtube, Entry(""), null, CancellationToken.None));
        Assert.Equal(0, youtube.Searches);
    }

    [Fact]
    public async Task AFailedSearchCountsAsNotFoundAndIsLogged()
    {
        var http = new FakeHttp { Respond = _ => FakeHttp.Status(HttpStatusCode.InternalServerError) };
        var soundcloud = new SoundCloudProvider(new SoundCloudProviderOptions { Handler = http, Store = null });
        var log = new List<string>();
        // No client_id saved: soundcloud.com answers 500 too, so the search fails before it starts.
        Assert.Null(await PlaylistMatch.FindAsync(soundcloud, Entry("Song", "Artist"), log.Add, CancellationToken.None));
        Assert.StartsWith("a soundcloud search failed: ", Assert.Single(log));
    }

    [Fact]
    public async Task MatchingKeepsTheOrderAndSongsAlreadyThere()
    {
        var spotify = new FakeProvider(ProviderId.Spotify)
        {
            SearchResult = new SearchResults
            {
                Tracks = [Song("s-one", "One", "Band", 200, ProviderId.Spotify), Song("s-three", "Three", "Band", 200, ProviderId.Spotify)],
            },
        };
        var youtube = new FakeProvider { SearchResult = new SearchResults { Tracks = [Song("y-two", "Two", "Band", 200)] } };
        var originals = new List<Track>
        {
            Song("yt-one", "One", "Band", 200),
            Song("sp-two", "Two", "Band", 200, ProviderId.Spotify),
            Song("yt-three", "Three", "Band", 200),
            Song("yt-four", "Four", "Band", 200),
        };
        var entries = originals.Select(PlaylistFileEntry.Of).ToList();
        var progress = new List<int>();

        // Converting to Spotify: "Two" is a Spotify song already; "Four" isn't there.
        var found = await PlaylistMatch.MatchAsync(entries, _ => [spotify], originals, progress.Add, null, CancellationToken.None);

        Assert.Equal(["s-one", "sp-two", "s-three", null], found.Select(t => t?.ProviderID));
        Assert.Same(originals[1], found[1]);
        Assert.Equal(3, spotify.Searches);
        Assert.Equal([1, 2, 3, 4], progress.Order());

        // Importing: each service in turn until one has it.
        found = await PlaylistMatch.MatchAsync(entries, _ => [spotify, youtube], null, null, null, CancellationToken.None);
        Assert.Equal(["s-one", "y-two", "s-three", null], found.Select(t => t?.ProviderID));
    }

    [Fact]
    public async Task CancellingStopsTheLookup()
    {
        var youtube = new FakeProvider();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PlaylistMatch.MatchAsync([Entry("A", "B")], _ => [youtube], null, null, null, cts.Token));
        Assert.Equal(0, youtube.Searches);
    }
}

/// <summary>The downloads queue's edges, beyond ShellFeatureTests' basics. A failure that names YouTube's bot check notes it
/// in the shared YouTubeBotCheck, so these run in its collection, not beside the tests that read it.</summary>
[Collection("YouTubeBotCheck")]
public class DownloadQueueTests : IDisposable
{
    public DownloadQueueTests()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
    }

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
    }

    private static Track Song(string id, ProviderId provider = ProviderId.YouTubeMusic, Dictionary<string, string>? extra = null) => new()
    {
        ProviderID = id, Provider = provider, Title = id, Artists = [], Extra = extra ?? new Dictionary<string, string>(),
    };

    [Fact]
    public void AStandInAndTheSongItStandsForAreOneDownload()
    {
        var queue = new DownloadQueue();
        var original = Song("sp1", ProviderId.Spotify);
        var copy = Song("yt1", extra: new() { ["substituteFor"] = original.Id });
        Assert.Equal(1, queue.Enqueue([original, copy]));
        Assert.Equal("spotify:sp1", queue.TakeNext()!.Id);
        Assert.True(queue.IsQueued("spotify:sp1"));
        Assert.Equal(0, queue.Enqueue([copy])); // running already
    }

    [Fact]
    public void NeverMoreThanTwoRun()
    {
        var queue = new DownloadQueue();
        queue.Enqueue([Song("a"), Song("b"), Song("c")]);
        Assert.NotNull(queue.TakeNext());
        Assert.NotNull(queue.TakeNext());
        Assert.Null(queue.TakeNext());
        Assert.Equal(DownloadQueue.MaxRunning, queue.Running.Count);
        // Cancelling a running one makes room.
        Assert.True(queue.Cancel("youtubeMusic:a"));
        Assert.Equal("youtubeMusic:c", queue.TakeNext()!.Id);
        Assert.False(queue.Cancel("youtubeMusic:nothing"));
    }

    /// <summary>What another of the listener's devices has comes during YouTube's bot-check pause too.</summary>
    [Fact]
    public void ASongFromAnotherDeviceNeedNotWaitForThePause()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var queue = new DownloadQueue(() => now);
        queue.Enqueue([Song("a"), Song("b"), Song("c"), Song("d")]);
        queue.PauseUntil(now + TimeSpan.FromMinutes(10));
        Assert.Null(queue.TakeNext());
        var a = queue.TakeWaiting(_ => true)!;
        var c = queue.TakeWaiting(j => j.Id == "youtubeMusic:c")!;
        Assert.Equal(("youtubeMusic:a", "youtubeMusic:c"), (a.Id, c.Id));
        Assert.Null(queue.TakeWaiting(_ => true)); // two at a time, as always
        // Not there: it waits again, in front. Cancelled meanwhile: it stays gone.
        queue.PutBack(a);
        queue.Cancel(c.Id);
        queue.PutBack(c);
        Assert.Equal(["youtubeMusic:a", "youtubeMusic:b", "youtubeMusic:d"], queue.Waiting.Select(j => j.Id));
        Assert.Empty(queue.Running);
        Assert.NotNull(queue.PausedUntil);
    }

    /// <summary>Every waiting song was asked for on another device that has none of them: the line is as it was.</summary>
    [Fact]
    public void SongsNoOtherDeviceHasKeepTheirPlaceInLine()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var queue = new DownloadQueue(() => now);
        queue.Enqueue([Song("a"), Song("b"), Song("c"), Song("d"), Song("e")]);
        queue.TakeNext();
        queue.Fail("youtubeMusic:a", "Sign in to confirm you're not a bot"); // first again
        var asked = new HashSet<string>();
        DownloadQueue.Job? Next() => queue.TakeWaiting(j => asked.Add(j.Id));
        for (var one = Next(); one is not null;)
        {
            // Two at a time, answered in either order.
            var two = Next();
            if (asked.Count % 4 == 0 && two is not null) (one, two) = (two, one);
            queue.PutBack(one);
            if (two is not null) queue.PutBack(two);
            if (asked.Count == 4) queue.Enqueue([Song("f")]);
            one = Next();
        }
        Assert.Equal(["a", "b", "c", "d", "e", "f"], queue.Waiting.Select(j => j.Track.ProviderID));
        Assert.Equal(6, asked.Count);
    }

    [Fact]
    public void CancelAllEmptiesTheLineButKeepsWhatFailed()
    {
        var queue = new DownloadQueue();
        queue.Enqueue([Song("a"), Song("b"), Song("c")]);
        var a = queue.TakeNext()!;
        queue.Fail(a.Id, "Video unavailable");
        queue.TakeNext();
        queue.CancelAll();
        Assert.Empty(queue.Waiting);
        Assert.Empty(queue.Running);
        Assert.Equal("Video unavailable", queue.Failed[a.Id]);
        queue.DismissFailure(a.Id);
        Assert.Empty(queue.Failed);
        // A failure for a song no longer running is still noted.
        Assert.Equal(DownloadQueue.Outcome.Failed, queue.Fail("youtubeMusic:zzz", "gone"));
        Assert.True(queue.Failed.ContainsKey("youtubeMusic:zzz"));
    }

    /// <summary>Clean Up lists a song as one that can't be played only when its download failed because of the song.</summary>
    [Fact]
    public void AFailureSaysWhetherItWasTheSong()
    {
        Assert.True(DownloadQueue.IsAboutSong(ProviderException.NotFound()));
        Assert.True(DownloadQueue.IsAboutSong(ProviderException.Unplayable("WEB: Video unavailable")));
        Assert.False(DownloadQueue.IsAboutSong(ProviderException.Unplayable("Sign in to confirm you're not a bot")));
        Assert.False(DownloadQueue.IsAboutSong(ProviderException.Network("timed out")));
        Assert.False(DownloadQueue.IsAboutSong(ProviderException.Server(503, "busy")));
        Assert.False(DownloadQueue.IsAboutSong(new IOException("There is not enough space on the disk.")));
        Assert.False(DownloadQueue.IsAboutSong(new HttpRequestException("no answer")));

        var queue = new DownloadQueue();
        var songs = new[] { "a", "b", "c" }.Select(id => new Track { ProviderID = id, Provider = ProviderId.Spotify, Title = id }).ToList();
        queue.Enqueue(songs);
        queue.Fail(queue.TakeNext()!.Id, "gone", aboutSong: true);
        queue.Fail(queue.TakeNext()!.Id, "disk full");
        var last = queue.TakeNext()!.Id;
        queue.Fail(last, "no answer", network: false, aboutSong: false);
        Assert.Equal(3, queue.Failed.Count);
        Assert.Equal("gone", Assert.Single(queue.Unplayable).Value);
        // Asked for again, it starts over.
        queue.Enqueue(songs);
        Assert.Empty(queue.Unplayable);
        queue.Fail(queue.TakeNext()!.Id, "disk full");
        Assert.Empty(queue.Unplayable);
    }

    [Fact]
    public void ASecondBotCheckDoesNotPushThePauseFurther()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var queue = new DownloadQueue(() => now);
        queue.Enqueue([Song("a"), Song("b"), Song("c")]);
        var a = queue.TakeNext()!;
        var b = queue.TakeNext()!;
        Assert.Equal(DownloadQueue.Outcome.Paused, queue.Fail(a.Id, "Sign in to confirm you’re NOT A BOT"));
        now += TimeSpan.FromMinutes(10);
        Assert.Equal(DownloadQueue.Outcome.Paused, queue.Fail(b.Id, "Sign in to confirm you're not a bot. This helps protect our community."));
        Assert.Equal(DownloadQueue.BotPause - TimeSpan.FromMinutes(10), queue.PausedUntil - now);
        // Both wait at the front, the last one to fail first; nothing failed for good.
        Assert.Equal(["youtubeMusic:b", "youtubeMusic:a", "youtubeMusic:c"], queue.Waiting.Select(j => j.Id));
        Assert.Empty(queue.Failed);
        Assert.False(DownloadQueue.IsBotCheck("Video unavailable"));
    }
}
