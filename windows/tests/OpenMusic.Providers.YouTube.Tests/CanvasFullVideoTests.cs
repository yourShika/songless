using System.Net;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.Json;
using OpenMusic.Providers.YouTube.Playback;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>The whole music video for the Canvas (FEATURE-01): which video, what is asked, what is kept, against a fake
/// YouTube.</summary>
[Collection("YouTubeBotCheck")]
public sealed class CanvasFullVideoTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "songless-canvas-full-" + Guid.NewGuid().ToString("N"));

    public CanvasFullVideoTests()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static readonly Track Song = new()
    {
        ProviderID = "song0000001", Provider = ProviderId.YouTubeMusic, Title = "Song", Duration = 174, IsPlayable = true,
        Artists = [new ArtistRef(null, "Artist")], Extra = new Dictionary<string, string> { ["musicVideoType"] = "MUSIC_VIDEO_TYPE_ATV" },
    };

    /// <summary>The player answer: a video without a segment index, so nothing can be fetched (and nothing leaves).</summary>
    private static JsonObject Player(string id) => JsonNode.Parse($$$"""
        {"playabilityStatus":{"status":"OK"},"videoDetails":{"title":"x","lengthSeconds":"190"},
         "streamingData":{"adaptiveFormats":[{"itag":135,"mimeType":"video/mp4; codecs=\"avc1.4d401e\"","bitrate":1,"url":"http://127.0.0.1:9/{{{id}}}"}]}}
        """)!.AsObject();

    private (YouTubeMusicProvider Provider, FakeHandler Server) Make()
    {
        var server = new FakeHandler(r =>
        {
            if (r.Url.AbsolutePath.EndsWith("/player", StringComparison.Ordinal)) return FakeHandler.Json(Player(r.Json.S("videoId") ?? ""));
            return r.Url.AbsolutePath.Contains("sw.js_data", StringComparison.Ordinal) ? FakeHandler.ServiceWorker() : FakeHandler.Status(HttpStatusCode.NotFound);
        });
        return (new YouTubeMusicProvider(new YouTubeMusicProviderOptions { Handler = server }), server);
    }

    private static int Players(FakeHandler server) => server.Requests.Count(r => r.Url.AbsolutePath.EndsWith("/player", StringComparison.Ordinal));

    private void LoopFrom(string videoId, Track song) => new CanvasIndex(Path.Combine(_folder, "index.json")).Remember(videoId, YouTubeMusicProvider.CanvasKey(song));

    [Fact]
    public async Task ASongWithoutALoopHasNoWholeVideoAndAsksNothing()
    {
        var (provider, server) = Make();
        Assert.Null(await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default));
        Assert.Equal(0, Players(server));
    }

    [Fact]
    public async Task OnAMeteredConnectionOnlyASavedVideoIsUsed()
    {
        var (provider, server) = Make();
        LoopFrom("video000001", Song);
        Assert.Null(await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: false, default));
        Assert.Equal(0, Players(server));
        // Saved and lined up before: there without asking.
        Directory.CreateDirectory(Path.Combine(_folder, "full"));
        await File.WriteAllBytesAsync(Path.Combine(_folder, "full", "video000001.mp4"), [0]);
        await File.WriteAllTextAsync(Path.Combine(_folder, "full", "video000001.length.txt"), "190.5");
        YouTubeMusicProvider.RememberCanvasLineup(Song, "video000001", _folder, 12.25);
        var saved = await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: false, default);
        Assert.NotNull(saved);
        Assert.Equal(12.25, saved!.KnownOffset!.Offset);
        Assert.Equal(190.5, saved.Length);
        Assert.Null(saved.Audio);
        Assert.Equal(0, Players(server));
    }

    [Fact]
    public async Task AVideoThatDidntLineUpIsntAskedForAgain()
    {
        var (provider, server) = Make();
        LoopFrom("video000001", Song);
        YouTubeMusicProvider.RememberCanvasLineup(Song, "video000001", _folder, null);
        var full = await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default);
        Assert.NotNull(full);
        Assert.Null(full!.KnownOffset!.Offset);
        Assert.Equal(0, Players(server));
    }

    [Fact]
    public async Task TheSongsOwnVideoNeedsNoLiningUp()
    {
        var (provider, server) = Make();
        var own = Song with { ProviderID = "video000002", Extra = new Dictionary<string, string> { ["musicVideoType"] = "MUSIC_VIDEO_TYPE_OMV" } };
        LoopFrom("video000002", own);
        Directory.CreateDirectory(Path.Combine(_folder, "full"));
        await File.WriteAllBytesAsync(Path.Combine(_folder, "full", "video000002.mp4"), [0]);
        var full = await provider.CanvasFullVideoAsync(own, _folder, mayFetch: true, default);
        Assert.True(full!.SameAsSong);
        Assert.Equal(0, full.KnownOffset!.Offset);
        Assert.Equal(0, Players(server));
    }

    [Fact]
    public async Task TheVideoIsAskedForFromTheCanvasBudget()
    {
        var (provider, server) = Make();
        for (var i = 0; i < YouTubeRequests.ExtrasShort + 3; i++)
        {
            var song = Song with { ProviderID = $"song{i:0000000}" };
            LoopFrom($"video{i:000000}", song);
            // No segment index in the fake answer: nothing to fetch.
            Assert.Null(await provider.CanvasFullVideoAsync(song, _folder, mayFetch: true, default));
        }
        Assert.Equal(YouTubeRequests.ExtrasShort, Players(server));
    }

    [Fact]
    public void FourHundredEightyIsPickedToSaveData()
    {
        static PlayerInfo.Format Video(int itag, int bitrate) =>
            new(itag, "video/mp4; codecs=\"avc1.4d401e\"", bitrate, new Uri($"https://v.test/{itag}"), false, null, null, true) { InitRange = (0, 700), IndexRange = (701, 1500) };
        Assert.Equal(135, YouTubeMusicProvider.PickFullVideo([Video(137, 4_000_000), Video(136, 2_000_000), Video(135, 1_000_000), Video(134, 500_000)])!.Itag);
        Assert.Equal(134, YouTubeMusicProvider.PickFullVideo([Video(137, 4_000_000), Video(134, 500_000)])!.Itag);
        Assert.Equal(298, YouTubeMusicProvider.PickFullVideo([Video(299, 6_000_000), Video(298, 3_000_000)])!.Itag);
        // Without a segment index nothing can be fetched in pieces.
        Assert.Null(YouTubeMusicProvider.PickFullVideo([Video(135, 1) with { IndexRange = null }]));
    }
}
