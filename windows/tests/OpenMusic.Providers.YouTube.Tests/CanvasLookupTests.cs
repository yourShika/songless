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

    public CanvasLookupTests()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
    }

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeRequests.Reset();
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

    /// <summary>A song that plays from a video but came without its kind: the search tells, and finds the very same video.</summary>
    [Fact]
    public async Task ASongThatDidNotSayItIsAVideoGetsItsOwn()
    {
        var song = Song with { ProviderID = "remix000001", Title = "Nova Hale - Paper Boats (Ferro Remix)", Artists = [new ArtistRef(null, "ferro.")], Extra = new Dictionary<string, string>() };
        var (provider, server, _) = Make(_ => Videos(("club0000001", "Nova Hale - Paper Boats (Club Remix)", "Nova Hale", "7:00", "MUSIC_VIDEO_TYPE_UGC"),
            ("remix000001", "Nova Hale - Paper Boats (Ferro Remix)", "ferro.", "2:54", "MUSIC_VIDEO_TYPE_UGC")));
        Assert.Equal("remix000001", VideoOf(await provider.CanvasClipAsync(song, _folder)));
        Assert.Single(Asked(server, "search", "query"));
        Assert.Equal(["remix000001"], Asked(server, "player", "videoId"));
    }

    [Fact]
    public async Task AStillPictureIsTurnedDownAndTheNextVideoTried()
    {
        var (provider, server, _) = Make(q => q == "Młody Manson Young Multi" ? Videos()
            : Videos(("still000001", "Młody Manson", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_UGC"), ("moving00001", "Young Multi - Młody Manson", "Fan", "2:58", "MUSIC_VIDEO_TYPE_UGC")));
        provider.CanvasStoryboardCheck = (board, _) => Task.FromResult(board.Sheets[0].ToString().Contains("still", StringComparison.Ordinal) ? "is a still picture" : null);
        // Nothing under the short name: one search per play, the title as written is searched the next time it plays.
        Assert.Null(await provider.CanvasClipAsync(Song, _folder));
        Assert.Equal(["Młody Manson Young Multi"], Asked(server, "search", "query"));
        Assert.Equal("moving00001", VideoOf(await provider.CanvasClipAsync(Song, _folder)));
        Assert.Equal(["Młody Manson Young Multi", "Young Multi Młody Manson (feat. Lucassi)"], Asked(server, "search", "query"));
        Assert.Equal(["still000001", "moving00001"], Asked(server, "player", "videoId"));
        // Played again soon after: YouTube's answer still holds, nothing is asked twice.
        Assert.Equal("moving00001", VideoOf(await provider.CanvasClipAsync(Song, _folder)));
        Assert.Equal(2, Asked(server, "player", "videoId").Count);
    }

    [Fact]
    public async Task ASongWithoutAVideoRests()
    {
        var (provider, server, _) = Make(_ => Videos(("other000001", "Something Else", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_OMV")));
        for (var play = 0; play < 4; play++) Assert.Null(await provider.CanvasClipAsync(Song, _folder));
        Assert.Equal(2, Asked(server, "search", "query").Count);
        Assert.Empty(Asked(server, "player", "videoId"));
    }

    /// <summary>"ARTIST - SONG" is searched by the song's name, and another song of the artist isn't taken.</summary>
    [Fact]
    public async Task ATitleThatBeginsWithTheArtistIsSearchedByTheSong()
    {
        var song = Song with { Title = "NOVA HALE - Midnight Train (feat. Mira Stone)", Artists = [new ArtistRef(null, "Nova Hale")] };
        var (provider, server, _) = Make(q => q == "Midnight Train Nova Hale"
            ? Videos(("paper000001", "NOVA HALE - Paper Boats", "Nova Hale", "2:54", "MUSIC_VIDEO_TYPE_OMV"), ("right000001", "NOVA HALE - Midnight Train (Official Video)", "Nova Hale", "2:59", "MUSIC_VIDEO_TYPE_OMV"))
            : Videos(("paper000001", "NOVA HALE - Paper Boats", "Nova Hale", "2:54", "MUSIC_VIDEO_TYPE_OMV")));
        Assert.Equal("right000001", VideoOf(await provider.CanvasClipAsync(song, _folder)));
        Assert.Equal(["Midnight Train Nova Hale"], Asked(server, "search", "query"));
        Assert.Equal(["right000001"], Asked(server, "player", "videoId"));
        // Only the artist's other song is there: no Canvas, two searches in two plays, then the song rests.
        var none = song with { ProviderID = "song0000002", Title = "NOVA HALE - Glass Heart" };
        for (var play = 0; play < 4; play++) Assert.Null(await provider.CanvasClipAsync(none, _folder));
        Assert.Equal(["Midnight Train Nova Hale", "Glass Heart Nova Hale", "NOVA HALE - Glass Heart"], Asked(server, "search", "query"));
        Assert.Single(Asked(server, "player", "videoId"));
    }

    /// <summary>What the rules before this one didn't find is looked for once more, from the first search on; what they found stays.</summary>
    [Fact]
    public async Task SongsMissedByTheRulesBeforeGetOneNewChance()
    {
        var lost = Song with { Title = "Nova Hale - Glass Heart", Artists = [new ArtistRef(null, "Nova Hale")] };
        var kept = Song with { ProviderID = "song0000002" };
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "misses-3.json"), new JsonObject { [lost.Id] = DateTimeOffset.UtcNow.ToString("O") }.ToJsonString());
        File.WriteAllText(Path.Combine(_folder, "searches.json"), new JsonObject { [lost.Id] = "1" }.ToJsonString());
        File.WriteAllText(Path.Combine(_folder, "index.json"), new JsonObject { [kept.Id] = "found000001" }.ToJsonString());
        File.WriteAllText(Path.Combine(_folder, "found000001.mp4"), "clip");
        var (provider, server, _) = Make(_ => Videos());
        for (var play = 0; play < 4; play++) Assert.Null(await provider.CanvasClipAsync(lost, _folder));
        Assert.Equal(["Glass Heart Nova Hale", "Nova Hale - Glass Heart"], Asked(server, "search", "query"));
        Assert.Equal(new CanvasClip.File(Path.Combine(_folder, "found000001.mp4")), await provider.CanvasClipAsync(kept, _folder));
        Assert.Equal(2, Asked(server, "search", "query").Count);
    }

    /// <summary>Clicking through songs: none of them stays on long enough to be looked up.</summary>
    [Fact]
    public async Task SongsClickedThroughAskNothing()
    {
        var (provider, server, _) = Make(_ => Videos(("official001", "Młody Manson", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_OMV")));
        provider.CanvasAfter = TimeSpan.FromMilliseconds(400);
        for (var i = 0; i < 8; i++)
        {
            using var skipped = new CancellationTokenSource(20);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.CanvasClipAsync(Song with { ProviderID = $"song{i:0000000}" }, _folder, skipped.Token));
        }
        await Task.Delay(600);
        Assert.Empty(Asked(server, "search", "query"));
        Assert.Equal("official001", VideoOf(await provider.CanvasClipAsync(Song, _folder)));
        Assert.Single(Asked(server, "search", "query"));
    }

    [Fact]
    public async Task TheBudgetAndTheRestAfterABotCheckHoldCanvasBack()
    {
        var (provider, server, _) = Make(_ => Videos(("other000001", "Something Else", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_OMV")));
        for (var i = 0; i < 40; i++) await provider.CanvasClipAsync(Song with { ProviderID = $"song{i:0000000}", Title = $"Song {i}" }, _folder);
        Assert.Equal(YouTubeRequests.ExtrasShort, Asked(server, "search", "query").Count);

        YouTubeRequests.Reset();
        YouTubeBotCheck.Note("Sign in to confirm you’re not a bot");
        YouTubeBotCheck.NoteAnswered(); // a song plays again
        Assert.Null(await provider.CanvasClipAsync(Song, _folder));
        Assert.Equal(YouTubeRequests.ExtrasShort, Asked(server, "search", "query").Count);
    }

    /// <summary>One of the listener's files plays from its match, and a Private Session begins somewhere on the way: nothing more is
    /// asked from there on, and the song is looked for again afterwards.</summary>
    [Theory]
    [InlineData(1, 0, 0, 0, 0)] // before the other devices are asked
    [InlineData(2, 1, 0, 0, 0)] // after the wait
    [InlineData(3, 1, 1, 0, 0)] // after the search
    [InlineData(4, 1, 1, 1, 0)] // after YouTube's answer
    [InlineData(5, 1, 1, 1, 1)] // before the clip is downloaded
    public async Task NobodyIsAskedOnceTheAppSaysNo(int no, int elsewhere, int searches, int players, int thumbnails)
    {
        var (provider, server, _) = Make(_ => Videos(("moving00001", "Young Multi - Młody Manson", "Fan", "2:58", "MUSIC_VIDEO_TYPE_UGC")));
        var song = Song with { Extra = new Dictionary<string, string>(Song.Extra) { ["substituteFor"] = "local:a" } };
        var (asks, there, looked) = (0, 0, 0);
        provider.CanvasElsewhere = (_, _, _) => { there++; return Task.FromResult<CanvasPiece?>(null); };
        provider.CanvasStoryboardCheck = (_, _) => { looked++; return Task.FromResult<string?>(null); };
        provider.CanvasMayAsk = key =>
        {
            Assert.Equal("local:a", key);
            return Task.FromResult(++asks < no);
        };
        Assert.Null(await provider.CanvasClipAsync(song, _folder));
        Assert.Equal((elsewhere, searches, players, thumbnails), (there, Asked(server, "search", "query").Count, Asked(server, "player", "videoId").Count, looked));
        Assert.False(File.Exists(Path.Combine(_folder, "misses-4.json")));
        provider.CanvasMayAsk = _ => Task.FromResult(true);
        Assert.Equal("moving00001", VideoOf(await provider.CanvasClipAsync(song, _folder)));
    }

    /// <summary>Cutting is tried again after a failure, but not once a Private Session began; the video isn't streamed then
    /// either.</summary>
    [Fact]
    public async Task ACutIsNotTriedAgainOnceTheAppSaysNo()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var tries = 0;
        var accepting = Task.Run(async () =>
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                Interlocked.Increment(ref tries);
            }
        });
        var player = Player("song0000001");
        var format = player["streamingData"]!["adaptiveFormats"]![0]!;
        format["url"] = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/video";
        format["initRange"] = new JsonObject { ["start"] = "0", ["end"] = "99" };
        format["indexRange"] = new JsonObject { ["start"] = "100", ["end"] = "199" };
        var server = new FakeHandler(r => Task.FromResult(r.Url.AbsolutePath.EndsWith("/player", StringComparison.Ordinal) ? FakeHandler.Json(player)
            : r.Url.AbsolutePath.Contains("sw.js_data", StringComparison.Ordinal) ? FakeHandler.ServiceWorker() : FakeHandler.Status(HttpStatusCode.NotFound)));
        var log = new List<string>();
        var provider = new YouTubeMusicProvider(new YouTubeMusicProviderOptions { Handler = server })
        {
            CanvasLog = t => { lock (log) log.Add(t); },
            CanvasMayAsk = _ => Task.FromResult(Volatile.Read(ref tries) == 0),
        };
        var song = Song with { Extra = new Dictionary<string, string> { ["musicVideoType"] = "MUSIC_VIDEO_TYPE_OMV", ["substituteFor"] = "local:a" } };
        Assert.Null(await provider.CanvasClipAsync(song, _folder));
        Assert.Equal(1, Volatile.Read(ref tries));
        Assert.Contains(log, l => l.Contains("cutting song0000001 failed", StringComparison.Ordinal));
        listener.Stop();
        await Assert.ThrowsAnyAsync<Exception>(() => accepting);
    }

    /// <summary>The app is asked after the wait, so what happened in it counts, also for a lookup two views share.</summary>
    [Fact]
    public async Task WhatChangesDuringTheWaitCounts()
    {
        var (provider, server, _) = Make(_ => Videos(("official001", "Młody Manson", "Young Multi", "2:54", "MUSIC_VIDEO_TYPE_OMV")));
        provider.CanvasAfter = TimeSpan.FromMilliseconds(300);
        var may = true;
        provider.CanvasMayAsk = _ => Task.FromResult(Volatile.Read(ref may));
        var (first, second) = (provider.CanvasClipAsync(Song, _folder), provider.CanvasClipAsync(Song, _folder));
        Volatile.Write(ref may, false);
        Assert.Null(await first);
        Assert.Null(await second);
        Assert.Empty(Asked(server, "search", "query"));
        Volatile.Write(ref may, true);
        Assert.Equal("official001", VideoOf(await provider.CanvasClipAsync(Song, _folder)));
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
