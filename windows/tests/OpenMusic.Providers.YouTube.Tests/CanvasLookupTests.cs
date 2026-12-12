using System.Net;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube.Json;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>A song's Canvas from the search to the clip, against a fake YouTube.</summary>
[Collection("YouTubeBotCheck")] // a bot check in another test pauses every lookup
public sealed class CanvasLookupTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "songless-canvas-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static readonly Track Song = new()
    {
        ProviderID = "song0000001", Provider = ProviderId.YouTubeMusic, Title = "Młody Manson (feat. Lucassi)", Duration = 174, IsPlayable = true,
        Artists = [new ArtistRef(null, "Young Multi")], Extra = new Dictionary<string, string> { ["musicVideoType"] = "MUSIC_VIDEO_TYPE_ATV" },
    };

    private static JsonObject Run(string text) => new() { ["text"] = text };

    /// <summary>A search answer: id, title, channel, length and kind of each video.</summary>
    private static JsonObject Videos(params (string Id, string Title, string Channel, string Length, string Kind)[] videos)
    {
        static JsonObject Column(params JsonNode[] runs) => new() { ["musicResponsiveListItemFlexColumnRenderer"] = new JsonObject { ["text"] = new JsonObject { ["runs"] = new JsonArray(runs) } } };
        var rows = videos.Select(v =>
        {
            var title = Run(v.Title);
            title["navigationEndpoint"] = new JsonObject { ["watchEndpoint"] = new JsonObject { ["videoId"] = v.Id,
                ["watchEndpointMusicSupportedConfigs"] = new JsonObject { ["watchEndpointMusicConfig"] = new JsonObject { ["musicVideoType"] = v.Kind } } } };
            var channel = Run(v.Channel);
            channel["navigationEndpoint"] = new JsonObject { ["browseEndpoint"] = new JsonObject { ["browseId"] = "UC" + v.Id,
                ["browseEndpointContextSupportedConfigs"] = new JsonObject { ["browseEndpointContextMusicConfig"] = new JsonObject { ["pageType"] = "MUSIC_PAGE_TYPE_ARTIST" } } } };
            return (JsonNode)new JsonObject { ["musicResponsiveListItemRenderer"] = new JsonObject
            {
                ["flexColumns"] = new JsonArray(Column(title), Column(channel, Run(" • "), Run("1M views"), Run(" • "), Run(v.Length))),
                ["playlistItemData"] = new JsonObject { ["videoId"] = v.Id },
            } };
        }).ToArray();
        return new JsonObject { ["contents"] = new JsonObject { ["tabbedSearchResultsRenderer"] = new JsonObject { ["tabs"] = new JsonArray(new JsonObject { ["tabRenderer"] = new JsonObject {
            ["selected"] = true, ["content"] = new JsonObject { ["sectionListRenderer"] = new JsonObject { ["contents"] = new JsonArray(new JsonObject {
                ["musicShelfRenderer"] = new JsonObject { ["title"] = new JsonObject { ["runs"] = new JsonArray(Run("Videos")) }, ["contents"] = new JsonArray(rows) } }) } } } }) } } };
    }

    private static JsonObject Player(string id) => JsonNode.Parse($$$"""
        {"playabilityStatus":{"status":"OK"},"videoDetails":{"title":"x","lengthSeconds":"174"},
         "storyboards":{"playerStoryboardSpecRenderer":{"spec":"https://i.test/{{{id}}}/$L/$N.jpg|48#27#100#10#10#0#default#a|80#45#90#10#10#2000#M$M#b"}},
         "streamingData":{"adaptiveFormats":[{"itag":137,"mimeType":"video/mp4; codecs=\"avc1.640028\"","bitrate":1,"url":"http://127.0.0.1:9/{{{id}}}"}]}}
        """)!.AsObject();

    private (YouTubeMusicProvider Provider, FakeHandler Server, List<string> Log) Make(Func<string, JsonObject> search)
    {
        var server = new FakeHandler(async r =>
        {
            if (r.Url.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
            {
                await Task.Delay(50);
                return FakeHandler.Json(search(r.Json.S("query") ?? ""));
            }
            if (r.Url.AbsolutePath.EndsWith("/player", StringComparison.Ordinal)) return FakeHandler.Json(Player(r.Json.S("videoId") ?? ""));
            return r.Url.AbsolutePath.Contains("sw.js_data", StringComparison.Ordinal) ? FakeHandler.ServiceWorker() : FakeHandler.Status(HttpStatusCode.NotFound);
        });
        var log = new List<string>();
        return (new YouTubeMusicProvider(new YouTubeMusicProviderOptions { Handler = server }) { CanvasLog = t => { lock (log) log.Add(t); } }, server, log);
    }

    private static List<string?> Asked(FakeHandler server, string what, string field) =>
        [.. server.Seen.Where(r => r.Url.AbsolutePath.EndsWith("/" + what, StringComparison.Ordinal)).Select(r => r.Json.S(field))];

    /// <summary>The streams can't be cut here (no segment index), so a found video comes back as its stream.</summary>
    private static string? VideoOf(CanvasClip? clip) => (clip as CanvasClip.Stream)?.Url.AbsolutePath.TrimStart('/');

    [Fact]
    public async Task TheOfficialVideoIsFoundWithoutTheGuestsAndAskedForOnce()
    {
        var (provider, server, log) = Make(q => q == "Młody Manson Young Multi"
            ? Videos(("album000001", "YOUNG MULTI - LOST MEDIA (FULL ALBUM)", "Adeos", "54:25", "MUSIC_VIDEO_TYPE_UGC"), ("official001", "Młody Manson (feat. Lucassi)", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_OMV"))
            : Videos());
        // Now Playing and full screen ask at the same moment.
        var clips = await Task.WhenAll(provider.CanvasClipAsync(Song, _folder), provider.CanvasClipAsync(Song, _folder));
        Assert.All(clips, c => Assert.Equal("official001", VideoOf(c)));
        Assert.Single(Asked(server, "search", "query"));
        Assert.Single(Asked(server, "player", "videoId"));
        Assert.Contains(log, l => l.Contains("1 usable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStillPictureIsTurnedDownAndTheNextVideoTried()
    {
        var (provider, server, _) = Make(q => q == "Młody Manson Young Multi" ? Videos()
            : Videos(("still000001", "Młody Manson", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_UGC"), ("moving00001", "Young Multi - Młody Manson", "Fan", "2:58", "MUSIC_VIDEO_TYPE_UGC")));
        provider.CanvasStoryboardCheck = (board, _) => Task.FromResult(board.Sheets[0].ToString().Contains("still", StringComparison.Ordinal) ? "is a still picture" : null);
        Assert.Equal("moving00001", VideoOf(await provider.CanvasClipAsync(Song, _folder)));
        // Nothing under the short name, so the title as written was searched too.
        Assert.Equal(["Młody Manson Young Multi", "Young Multi Młody Manson (feat. Lucassi)"], Asked(server, "search", "query"));
        Assert.Equal(["still000001", "moving00001"], Asked(server, "player", "videoId"));
        await provider.CanvasClipAsync(Song, _folder);
        Assert.Equal("moving00001", Asked(server, "player", "videoId")[^1]);
        Assert.Equal(3, Asked(server, "player", "videoId").Count);
    }

    [Fact]
    public async Task ASongWithoutAVideoRests()
    {
        var (provider, server, _) = Make(_ => Videos(("other000001", "Something Else", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_OMV")));
        Assert.Null(await provider.CanvasClipAsync(Song, _folder));
        Assert.Null(await provider.CanvasClipAsync(Song, _folder));
        Assert.Equal(2, Asked(server, "search", "query").Count);
        Assert.Empty(Asked(server, "player", "videoId"));
    }

    [Fact]
    public async Task LeavingOneViewKeepsTheLookupForTheOther()
    {
        var (provider, _, _) = Make(_ => Videos(("official001", "Młody Manson", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_OMV")));
        using var leave = new CancellationTokenSource();
        var first = provider.CanvasClipAsync(Song, _folder, leave.Token);
        var second = provider.CanvasClipAsync(Song, _folder);
        await leave.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal("official001", VideoOf(await second));
    }
}
