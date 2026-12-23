using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube.Auth;
using OpenMusic.Providers.YouTube.InnerTube;
using OpenMusic.Providers.YouTube.Json;
using OpenMusic.Providers.YouTube.Parsing;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>One 403 or an answer that can't be read keeps the saved sign-in; only a clear sign-out deletes it.</summary>
public class SignInCheckTests
{
    static readonly YouTubeMusicCredentials Saved = Make.Creds("a", "chanA||userA");
    const string LoggedOut = """{"responseContext":{"mainAppWebResponseContext":{"loggedOut":true}}}""";

    static (YouTubeMusicProvider Provider, MemoryCredentialStore Store, List<string> Log) Restore(Func<int, HttpResponseMessage> answer)
    {
        var store = new MemoryCredentialStore();
        store.SaveCredentials(Saved);
        store.SaveAccount(new AccountInfo("A"));
        var asked = 0;
        var provider = new YouTubeMusicProvider(new YouTubeMusicProviderOptions
        {
            Store = store,
            Handler = new FakeHandler(r => r.Url.AbsolutePath == "/sw.js_data" ? FakeHandler.ServiceWorker() : answer(Interlocked.Increment(ref asked))),
        });
        provider.Client.SignedOutRetryDelay = TimeSpan.Zero;
        var log = new List<string>();
        provider.Log = log.Add;
        return (provider, store, log);
    }

    [Fact]
    public async Task ARefusalKeepsTheSignInAndAsksToCheck()
    {
        var refuse = true;
        var (provider, store, log) = Restore(_ => refuse ? FakeHandler.Status(HttpStatusCode.Forbidden) : FakeHandler.Json("""{"actions":[{"later":1}]}"""));
        using var _ = provider;
        var changes = 0;
        provider.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IMusicProvider.AuthStatus)) Interlocked.Increment(ref changes); };
        await provider.RestoreSessionAsync();
        Assert.True(provider.AuthStatus.IsSignedIn);
        Assert.Equal(Saved, store.LoadCredentials());
        Assert.True(provider.SignInNeedsCheck);
        Assert.False(provider.SignInCheckUnreadable);
        Assert.Equal("youtube: sign-in check unclear (HTTP 403); the sign-in stays", Assert.Single(log));
        // Check Again: still no account in the answer, still signed in.
        refuse = false;
        await provider.CheckSignInAgainAsync();
        Assert.True(provider.SignInNeedsCheck);
        // Signing in again would read the same answer: Settings doesn't offer it then.
        Assert.True(provider.SignInCheckUnreadable);
        Assert.Contains("no account in the answer", log[^1]);
        Assert.Equal(Saved, store.LoadCredentials());
    }

    [Fact]
    public async Task AnAnswerThatIsNoJsonKeepsTheSignIn()
    {
        var (provider, store, _) = Restore(_ => FakeHandler.Text("<html>Sorry</html>"));
        using var p = provider;
        await provider.RestoreSessionAsync();
        Assert.True(provider.SignInNeedsCheck);
        Assert.Equal(Saved, store.LoadCredentials());
    }

    [Fact]
    public async Task SaidTwiceItIsASignOut()
    {
        var (provider, store, _) = Restore(_ => FakeHandler.Json(LoggedOut));
        using var p = provider;
        await provider.RestoreSessionAsync();
        Assert.Equal(AuthStatus.SignedOut, provider.AuthStatus);
        Assert.False(provider.SignInNeedsCheck);
        Assert.Null(store.LoadCredentials());
    }

    [Fact]
    public async Task OneSignedOutAnswerThenTheAccountKeepsIt()
    {
        var (provider, store, _) = Restore(n => n == 1 ? FakeHandler.Json(LoggedOut) : FakeHandler.Json(new JsonObject
        {
            ["header"] = new JsonObject { ["activeAccountHeaderRenderer"] = new JsonObject { ["accountName"] = new JsonObject { ["runs"] = new JsonArray(new JsonObject { ["text"] = "Ada" }) } } },
        }));
        using var p = provider;
        await provider.RestoreSessionAsync();
        Assert.Equal("Ada", provider.AuthStatus.Account?.Name);
        Assert.False(provider.SignInNeedsCheck);
        Assert.Equal(Saved, store.LoadCredentials());
    }
}

/// <summary>Pages whose blocks YouTube renamed are an error, not an empty page; recorded pages raise nothing.</summary>
[Collection("YouTubePageCheck")]
public class PageChangeTests
{
    /// <summary>The recorded page with its entries' block renamed, as after a change by YouTube.</summary>
    static string Renamed(string fixture) => Fixture.Text(fixture)
        .Replace("\"musicResponsiveListItemRenderer\"", "\"lockupViewModel\"", StringComparison.Ordinal)
        .Replace("\"musicTwoRowItemRenderer\"", "\"lockupViewModel\"", StringComparison.Ordinal)
        .Replace("\"musicNavigationButtonRenderer\"", "\"lockupViewModel\"", StringComparison.Ordinal)
        .Replace("\"musicCardShelfRenderer\"", "\"cardViewModel\"", StringComparison.Ordinal);

    static InnerTubeClient Client(string json) => new(handler: new FakeHandler(r =>
        r.Url.AbsolutePath == "/sw.js_data" ? FakeHandler.ServiceWorker() : FakeHandler.Json(json)));

    [Fact]
    public async Task ARenamedPageIsAnError()
    {
        using var search = Client(Renamed("live_search_all.json"));
        await Assert.ThrowsAsync<YouTubeChangedException>(() => search.SearchAsync("daft punk", SearchScope.All));
        using var playlist = Client(Renamed("live_playlist.json"));
        await Assert.ThrowsAsync<YouTubeChangedException>(() => playlist.PlaylistAsync("PLx"));
    }

    static InnerTubeClient Explore(string explore, string charts) => new(handler: new FakeHandler(r =>
        r.Url.AbsolutePath == "/sw.js_data" ? FakeHandler.ServiceWorker() : FakeHandler.Json(r.Json.S("browseId") == "FEmusic_charts" ? charts : explore)));

    [Fact]
    public async Task OneOfTwoExplorePagesChangedKeepsTheOther()
    {
        var told = 0;
        YouTubePageCheck.Reset();
        YouTubePageCheck.OnChange = () => Interlocked.Increment(ref told);
        try
        {
            using var explore = Explore(Renamed("live_explore.json"), Fixture.Text("charts.json"));
            Assert.NotEmpty(await explore.ExploreAsync());
            Assert.Equal(1, told);
            using var both = Explore(Renamed("live_explore.json"), Renamed("charts.json"));
            await Assert.ThrowsAsync<YouTubeChangedException>(() => both.ExploreAsync());
            using var refused = new InnerTubeClient(handler: new FakeHandler(r => r.Url.AbsolutePath == "/sw.js_data" ? FakeHandler.ServiceWorker()
                : r.Json.S("browseId") == "FEmusic_charts" ? FakeHandler.Json(Fixture.Text("charts.json")) : FakeHandler.Status(HttpStatusCode.TooManyRequests)));
            Assert.Equal(ProviderErrorKind.RateLimited, (await Assert.ThrowsAsync<ProviderException>(() => refused.ExploreAsync())).Kind);
        }
        finally
        {
            YouTubePageCheck.OnChange = null;
            YouTubePageCheck.Reset();
        }
    }

    /// <summary>The recorded playlist with the recorded podcast episodes as its entries, as "Episodes for Later" has.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task APlaylistOfEpisodesOpensEmpty(int count)
    {
        var episodes = JsonWalk.All("musicMultiRowListItemRenderer", Fixture.Json("live_explore.json"), count)
            .Select(e => (JsonNode)new JsonObject { ["musicMultiRowListItemRenderer"] = e!.DeepClone() }).ToArray();
        Assert.Equal(count, episodes.Length);
        var root = Fixture.Json("live_playlist.json");
        JsonWalk.FirstObject("musicPlaylistShelfRenderer", root)!["contents"] = new JsonArray(episodes);
        using var client = Client(root.ToJsonString());
        Assert.Empty((await client.PlaylistAsync("SE")).Tracks);
    }

    [Fact]
    public async Task TheRecordedPagesStillRead()
    {
        using var search = Client(Fixture.Text("live_search_all.json"));
        Assert.NotEmpty((await search.SearchAsync("daft punk", SearchScope.All)).Tracks);
        using var playlist = Client(Fixture.Text("live_playlist.json"));
        Assert.NotEmpty((await playlist.PlaylistAsync("PLx")).Tracks);
    }

    /// <summary>A playlist whose header counts 416 songs, and whose page <paramref name="last"/> doesn't lead on.</summary>
    static InnerTubeClient Ending(int last)
    {
        var first = Fixture.Json("live_playlist.json");
        JsonWalk.FirstObject("musicResponsiveHeaderRenderer", first)!["secondSubtitle"] = new JsonObject { ["runs"] = new JsonArray(new JsonObject { ["text"] = "416 songs" }) };
        var asked = 0;
        string Page()
        {
            var number = Interlocked.Increment(ref asked);
            var root = number == 1 ? first : Fixture.Json("live_playlist_continuation.json");
            var item = JsonWalk.FirstObject("continuationItemRenderer", root)!;
            if (number < last) JsonWalk.FirstObject("continuationCommand", item)!["token"] = $"page{number + 1}";
            else ((JsonArray)item.Parent!.Parent!).Remove(item.Parent);
            return root.ToJsonString();
        }
        return new InnerTubeClient(Make.Creds(), new FakeHandler(r => r.Url.AbsolutePath == "/sw.js_data" ? FakeHandler.ServiceWorker() : FakeHandler.Json(Page())));
    }

    /// <summary>Once a page after the first led on, a later end is YouTube's own.</summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    public async Task OnlyAnEndOnTheFirstTwoPagesIsTold(int last, int expected)
    {
        foreach (var liked in new[] { false, true })
        {
            var told = 0;
            var lines = new ConcurrentQueue<string>();
            YouTubePageCheck.Reset();
            YouTubePageCheck.Log = lines.Enqueue;
            YouTubePageCheck.OnChange = () => Interlocked.Increment(ref told);
            try
            {
                using var client = Ending(last);
                var next = liked ? (await client.LibraryAsync(LibraryKind.LikedSongs, null)).Continuation : (await client.PlaylistAsync("PLx")).Continuation;
                while (next != null)
                    next = liked ? (await client.LibraryAsync(LibraryKind.LikedSongs, next)).Continuation : (await client.PlaylistTracksAsync(next)).Continuation;
                Assert.Equal(expected, told);
                Assert.Contains($"{last * 100} of 416 songs came; ended on page {last} (100 songs)", Assert.Single(lines));
            }
            finally
            {
                YouTubePageCheck.Log = null;
                YouTubePageCheck.OnChange = null;
                YouTubePageCheck.Reset();
            }
        }
    }

    /// <summary>What the parsers skip on the recorded pages: nothing with songs, albums or playlists in it.</summary>
    [Theory]
    [InlineData("home.json")]
    [InlineData("live_home.json")]
    [InlineData("explore.json")]
    [InlineData("live_explore.json")]
    [InlineData("charts.json")]
    [InlineData("search_all.json")]
    [InlineData("search_songs.json")]
    [InlineData("live_search_all.json")]
    [InlineData("playlist.json")]
    [InlineData("live_playlist.json")]
    [InlineData("live_playlist_continuation.json")]
    public void RecordedPagesNameNoUnknownBlocks(string fixture)
    {
        var lines = new ConcurrentQueue<string>();
        YouTubePageCheck.Log = lines.Enqueue;
        try
        {
            Assert.False(YouTubePageCheck.IsUnreadable(Fixture.Json(fixture), 1, "recorded " + fixture));
        }
        finally { YouTubePageCheck.Log = null; }
        Assert.DoesNotContain(lines, l => l.Contains(fixture, StringComparison.Ordinal));
    }
}
