using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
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
        await File.WriteAllTextAsync(Path.Combine(_folder, "full", "video000002.itag.txt"), "137");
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

    /// <summary>A Spotify song with two of its copies on YouTube Music, the second chosen with the version mark.</summary>
    private static (Track Studio, Track Live) TwoVersions()
    {
        var song = new Track { ProviderID = "spotsong001", Provider = ProviderId.Spotify, Title = "Song", Duration = 174, IsPlayable = true, Artists = [new ArtistRef(null, "Artist")] };
        var studio = OpenMusic.Core.Library.StandIns.StandIn(Song with { ProviderID = "studio00001" }, song);
        var live = OpenMusic.Core.Library.StandIns.StandIn(Song with { ProviderID = "live0000001", Title = "Song (Live)", Duration = 230 }, studio);
        return (studio, live);
    }

    /// <summary>Saved, with the sound of its intro, so a copy without a lineup of its own lines it up from there.</summary>
    private async Task SaveWholeVideo(string videoId)
    {
        Directory.CreateDirectory(Path.Combine(_folder, "full"));
        await File.WriteAllBytesAsync(Path.Combine(_folder, "full", videoId + ".mp4"), [0]);
        await File.WriteAllBytesAsync(Path.Combine(_folder, "full", videoId + ".intro.mp4"), [0]);
        await File.WriteAllTextAsync(Path.Combine(_folder, "full", videoId + ".length.txt"), "190");
    }

    [Fact]
    public async Task AnotherVersionOfAStandInIsLinedUpOfItsOwn()
    {
        var (provider, server) = Make();
        var (studio, live) = TwoVersions();
        // The loop goes by the song, the lining up by the copy heard.
        Assert.Equal(YouTubeMusicProvider.CanvasKey(studio), YouTubeMusicProvider.CanvasKey(live));
        Assert.NotEqual(YouTubeMusicProvider.CanvasHeardKey(studio), YouTubeMusicProvider.CanvasHeardKey(live));
        LoopFrom("video000003", studio);
        await SaveWholeVideo("video000003");
        YouTubeMusicProvider.RememberCanvasLineup(studio, "video000003", _folder, 12.25);
        Assert.Equal(12.25, (await provider.CanvasFullVideoAsync(studio, _folder, mayFetch: false, default))!.KnownOffset!.Offset);
        // The live copy has its own intro: lined up anew, from the saved sound, not with the studio copy's offset.
        var other = await provider.CanvasFullVideoAsync(live, _folder, mayFetch: false, default);
        Assert.Equal("video000003", other!.VideoId);
        Assert.Null(other.KnownOffset);
        Assert.NotNull(other.Audio);
        // An "unsure" of one copy doesn't keep the loop for the other.
        YouTubeMusicProvider.RememberCanvasLineup(studio, "video000003", _folder, null);
        Assert.Null((await provider.CanvasFullVideoAsync(live, _folder, mayFetch: false, default))!.KnownOffset);
        YouTubeMusicProvider.RememberCanvasLineup(live, "video000003", _folder, -3.5);
        Assert.Equal(-3.5, (await provider.CanvasFullVideoAsync(live, _folder, mayFetch: false, default))!.KnownOffset!.Offset);
        Assert.Null((await provider.CanvasFullVideoAsync(studio, _folder, mayFetch: false, default))!.KnownOffset!.Offset);
        Assert.Equal(0, Players(server));
    }

    [Fact]
    public async Task ALineupKeptByTheSongAloneIsntTakenForAnyCopy()
    {
        var (provider, _) = Make();
        var (studio, _) = TwoVersions();
        LoopFrom("video000004", studio);
        await SaveWholeVideo("video000004");
        // Kept before by the song and video only, whatever copy was heard then.
        new CanvasIndex(Path.Combine(_folder, "full", "lineups.json")).Remember("unsure", YouTubeMusicProvider.CanvasKey(studio) + "|video000004");
        var full = await provider.CanvasFullVideoAsync(studio, _folder, mayFetch: false, default);
        Assert.Null(full!.KnownOffset);
        Assert.NotNull(full.Audio);
        // Nor for a song that plays as itself.
        var own = Song with { ProviderID = "song0000005" };
        LoopFrom("video000005", own);
        await SaveWholeVideo("video000005");
        new CanvasIndex(Path.Combine(_folder, "full", "lineups.json")).Remember("7.000", YouTubeMusicProvider.CanvasKey(own) + "|video000005");
        Assert.Null((await provider.CanvasFullVideoAsync(own, _folder, mayFetch: false, default))!.KnownOffset);
    }

    private static PlayerInfo.Format Video(int itag, int bitrate) =>
        new(itag, "video/mp4; codecs=\"avc1.4d401e\"", bitrate, new Uri($"https://v.test/{itag}"), false, null, null, true) { InitRange = (0, 700), IndexRange = (701, 1500) };

    [Fact]
    public void TheWholeVideoIsAsSharpAsTheLoop()
    {
        Assert.Equal(137, YouTubeMusicProvider.PickFullVideo([Video(134, 500_000), Video(135, 1_000_000), Video(136, 2_000_000), Video(137, 4_000_000)], 240)!.Itag);
        // A 60 fps video has no 137 and 136.
        Assert.Equal(299, YouTubeMusicProvider.PickFullVideo([Video(135, 1_000_000), Video(298, 3_000_000), Video(299, 6_000_000)], 240)!.Itag);
        Assert.Equal(136, YouTubeMusicProvider.PickFullVideo([Video(135, 1_000_000), Video(136, 2_000_000)], 240)!.Itag);
        Assert.Equal(135, YouTubeMusicProvider.PickFullVideo([Video(134, 500_000), Video(135, 1_000_000)], 240)!.Itag);
        // Without a segment index nothing can be fetched in pieces.
        Assert.Null(YouTubeMusicProvider.PickFullVideo([Video(137, 1) with { IndexRange = null }], 240));
    }

    [Fact]
    public void ALongVideoIsPickedSmaller()
    {
        PlayerInfo.Format[] all = [Video(137, 4_000_000), Video(136, 2_000_000), Video(135, 1_000_000), Video(134, 500_000)];
        // 250 MB at most: 500 s at 4 Mbit/s.
        Assert.Equal(137, YouTubeMusicProvider.PickFullVideo(all, 500)!.Itag);
        Assert.Equal(136, YouTubeMusicProvider.PickFullVideo(all, 501)!.Itag);
        Assert.Equal(135, YouTubeMusicProvider.PickFullVideo(all, 1800)!.Itag);
        // What YouTube says about the file counts before the estimate.
        Assert.Equal(137, YouTubeMusicProvider.PickFullVideo([all[0] with { ContentLength = 90_000_000 }, .. all[1..]], 1800)!.Itag);
        // Nothing is small enough: the smallest.
        Assert.Equal(134, YouTubeMusicProvider.PickFullVideo(all, 36_000)!.Itag);
    }

    /// <summary>A file server on this computer: byte ranges of <paramref name="file"/>, the first
    /// answers that don't begin at 0 cut off after half (closed, or reset as Wi-Fi does).</summary>
    private sealed class FileServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly byte[]? _file;
        private readonly bool _reset;
        private int _drops;
        public int Asked;

        public FileServer(byte[]? file, int dropped = 0, bool reset = false)
        {
            _reset = reset;
            (_file, _drops) = (file, dropped);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    try
                    {
                        if (!await AnswerAsync(client.GetStream()) || !_reset) continue;
                        // The half goes out first, then the connection is reset instead of closed.
                        await Task.Delay(200);
                        client.Client.LingerState = new LingerOption(true, 0);
                        client.Client.Close();
                    }
                    catch (IOException) { }
                }
            });
        }

        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/video";

        /// <summary>Whether the answer was cut off.</summary>
        private async Task<bool> AnswerAsync(NetworkStream stream)
        {
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            long from = 0, to = 0;
            while (await reader.ReadLineAsync() is { Length: > 0 } line)
            {
                if (!line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase)) continue;
                var ends = line["Range: bytes=".Length..].Split('-');
                (from, to) = (long.Parse(ends[0], CultureInfo.InvariantCulture), long.Parse(ends[1], CultureInfo.InvariantCulture));
            }
            Interlocked.Increment(ref Asked);
            if (_file is null)
            {
                await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                return false;
            }
            var part = _file[(int)from..(int)Math.Min(_file.Length, to + 1)];
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 206 Partial Content\r\nContent-Length: {part.Length}\r\nConnection: close\r\n\r\n"));
            var cut = from > 0 && _drops-- > 0;
            await stream.WriteAsync(cut ? part.AsMemory(0, part.Length / 2) : part);
            return cut;
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>A fake YouTube whose video has its 1080p file at <paramref name="files"/>: header 0–786, index 787–862.</summary>
    private static (YouTubeMusicProvider Provider, FakeHandler Server) With(FileServer files)
    {
        var server = new FakeHandler(r => r.Url.AbsolutePath.EndsWith("/player", StringComparison.Ordinal)
            ? FakeHandler.Json($$$"""
                {"playabilityStatus":{"status":"OK"},"videoDetails":{"title":"x","lengthSeconds":"6"},
                 "streamingData":{"adaptiveFormats":[
                  {"itag":135,"mimeType":"video/mp4; codecs=\"avc1.4d401e\"","bitrate":1000000,"url":"http://127.0.0.1:9/480","initRange":{"start":"0","end":"786"},"indexRange":{"start":"787","end":"862"}},
                  {"itag":137,"mimeType":"video/mp4; codecs=\"avc1.640028\"","bitrate":4000000,"url":"{{{files.Url}}}","initRange":{"start":"0","end":"786"},"indexRange":{"start":"787","end":"862"}}]}}
                """)
            : r.Url.AbsolutePath.Contains("sw.js_data", StringComparison.Ordinal) ? FakeHandler.ServiceWorker() : FakeHandler.Status(HttpStatusCode.NotFound));
        return (new YouTubeMusicProvider(new YouTubeMusicProviderOptions { Handler = server }), server);
    }

    private static byte[] FullHd => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "canvas-1080p.mp4"));

    [Fact]
    public async Task AVideoSavedAt480pIsFetchedAnewOnce()
    {
        using var files = new FileServer(FullHd);
        var (provider, server) = With(files);
        LoopFrom("video000006", Song);
        await SaveWholeVideo("video000006");
        YouTubeMusicProvider.RememberCanvasLineup(Song, "video000006", _folder, 1.5);
        var file = Path.Combine(_folder, "full", "video000006.mp4");
        // Not on a metered connection: the saved one plays.
        Assert.Equal(190, (await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: false, default))!.Length);
        Assert.Equal(0, Players(server));
        var full = await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default);
        Assert.Equal(file, full!.Path);
        Assert.Equal(6, full.Length, 0.1);
        Assert.Equal(1.5, full.KnownOffset!.Offset);
        Assert.True(new FileInfo(file).Length > 10_000);
        Assert.Equal("137", await File.ReadAllTextAsync(Path.Combine(_folder, "full", "video000006.itag.txt")));
        // Saved sharp now: nothing is asked again.
        var asked = files.Asked;
        Assert.Equal(6, (await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default))!.Length, 0.1);
        Assert.Equal(1, Players(server));
        Assert.Equal(asked, files.Asked);
    }

    [Fact]
    public async Task TheSaved480pVideoPlaysWhenTheSharpOneFails()
    {
        using var files = new FileServer(null);
        var (provider, _) = With(files);
        LoopFrom("video000007", Song);
        await SaveWholeVideo("video000007");
        YouTubeMusicProvider.RememberCanvasLineup(Song, "video000007", _folder, 1.5);
        var full = await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default);
        Assert.Equal(190, full!.Length);
        Assert.Equal(1, files.Asked);
        Assert.Equal(1, new FileInfo(full.Path).Length);
        Assert.False(File.Exists(Path.Combine(_folder, "full", "video000007.itag.txt")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "full"), "*.part.mp4"));
    }

    [Fact]
    public async Task AVideoThatIsPlayingIsntFetchedAnew()
    {
        using var files = new FileServer(FullHd);
        var (provider, server) = With(files);
        LoopFrom("video000008", Song);
        await SaveWholeVideo("video000008");
        YouTubeMusicProvider.RememberCanvasLineup(Song, "video000008", _folder, 1.5);
        using (new FileStream(Path.Combine(_folder, "full", "video000008.mp4"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(190, (await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default))!.Length);
        Assert.Equal(0, Players(server));
        Assert.Equal(6, (await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default))!.Length, 0.1);
    }

    [Fact]
    public async Task ASaved480pVideoYouTubeHasNothingSharperForIsAskedAboutOnce()
    {
        // The fake answer's only video can't be fetched.
        var (provider, server) = Make();
        LoopFrom("video000009", Song);
        await SaveWholeVideo("video000009");
        YouTubeMusicProvider.RememberCanvasLineup(Song, "video000009", _folder, 1.5);
        Assert.Equal(190, (await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default))!.Length);
        Assert.Equal(1, Players(server));
        // Not only because the answer is still fresh.
        Assert.True(File.Exists(Path.Combine(_folder, "full", "video000009.itag.txt")));
    }

    [Theory]
    // Refused: kept. A bot check says nothing about the video.
    [InlineData("""{"playabilityStatus":{"status":"ERROR","reason":"Video unavailable"}}""", true)]
    [InlineData("""{"playabilityStatus":{"status":"LOGIN_REQUIRED","reason":"Sign in to confirm you’re not a bot"}}""", false)]
    // Only 480p, or an hour-long video of which just 144p is small enough: the saved one isn't worse.
    [InlineData("""{"playabilityStatus":{"status":"OK"},"videoDetails":{"title":"x","lengthSeconds":"190"},"streamingData":{"adaptiveFormats":[{"itag":135,"mimeType":"video/mp4; codecs=\"avc1.4d401e\"","bitrate":1000000,"url":"http://127.0.0.1:9/a","initRange":{"start":"0","end":"786"},"indexRange":{"start":"787","end":"862"}}]}}""", true)]
    [InlineData("""{"playabilityStatus":{"status":"OK"},"videoDetails":{"title":"x","lengthSeconds":"9000"},"streamingData":{"adaptiveFormats":[{"itag":135,"mimeType":"video/mp4; codecs=\"avc1.4d401e\"","bitrate":1000000,"url":"http://127.0.0.1:9/a","initRange":{"start":"0","end":"786"},"indexRange":{"start":"787","end":"862"}},{"itag":160,"mimeType":"video/mp4; codecs=\"avc1.4d400c\"","bitrate":100000,"url":"http://127.0.0.1:9/b","initRange":{"start":"0","end":"786"},"indexRange":{"start":"787","end":"862"}}]}}""", true)]
    public async Task ASaved480pVideoStaysWhenTheAnswerIsNoBetter(string answer, bool settled)
    {
        var server = new FakeHandler(r => r.Url.AbsolutePath.EndsWith("/player", StringComparison.Ordinal) ? FakeHandler.Json(answer)
            : r.Url.AbsolutePath.Contains("sw.js_data", StringComparison.Ordinal) ? FakeHandler.ServiceWorker() : FakeHandler.Status(HttpStatusCode.NotFound));
        var provider = new YouTubeMusicProvider(new YouTubeMusicProviderOptions { Handler = server });
        LoopFrom("video000010", Song);
        await SaveWholeVideo("video000010");
        YouTubeMusicProvider.RememberCanvasLineup(Song, "video000010", _folder, 1.5);
        var full = await provider.CanvasFullVideoAsync(Song, _folder, mayFetch: true, default);
        Assert.Equal(1, new FileInfo(full!.Path).Length);
        Assert.Equal(1, Players(server));
        Assert.Equal(settled, File.Exists(Path.Combine(_folder, "full", "video000010.itag.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADroppedPieceOfALargeFileIsAskedForOnceMore(bool reset)
    {
        var bytes = new byte[9_000_000];
        new Random(1).NextBytes(bytes);
        using (var files = new FileServer(bytes, dropped: 1, reset))
        {
            Assert.Equal(bytes, await CanvasSegments.FetchAsync(new Uri(files.Url), "test", 0, bytes.Length - 1, default));
            Assert.Equal(4, files.Asked);
            // A file shorter than asked for comes as far as it goes.
            Assert.Equal(bytes, await CanvasSegments.FetchAsync(new Uri(files.Url), "test", 0, bytes.Length + 99, default));
        }
        // Twice at the same piece: given up. And a refusal isn't asked about again.
        using var gone = new FileServer(bytes, dropped: 2, reset);
        await Assert.ThrowsAnyAsync<Exception>(() => CanvasSegments.FetchAsync(new Uri(gone.Url), "test", 0, bytes.Length - 1, default));
        Assert.Equal(3, gone.Asked);
        using var refused = new FileServer(null);
        await Assert.ThrowsAsync<HttpRequestException>(() => CanvasSegments.FetchAsync(new Uri(refused.Url), "test", 0, bytes.Length - 1, default));
        Assert.Equal(1, refused.Asked);
    }
}
