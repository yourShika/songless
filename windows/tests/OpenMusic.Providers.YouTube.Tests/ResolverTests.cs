using System.Net;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube.InnerTube;
using OpenMusic.Providers.YouTube.Json;
using OpenMusic.Providers.YouTube.Playback;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>
/// A fake InnerTube player endpoint and googlevideo. Each client answers as configured: refused, OK with a direct URL
/// (whose 2-byte probe answers <c>Probe</c>), and/or an HLS manifest.
/// </summary>
internal sealed class FakeYouTube
{
    public sealed class ClientAnswer
    {
        public string Status = "OK";
        public string? Reason;
        public bool Direct = true;
        public HttpStatusCode Probe = HttpStatusCode.PartialContent;
        /// <summary>The direct file's length as the player answer gives it; its last bytes are then probed, and answer
        /// <see cref="EndProbe"/>.</summary>
        public long? Length;
        public HttpStatusCode EndProbe = HttpStatusCode.PartialContent;
        public bool Hls;
        public bool HlsMediaLoads = true;
    }

    public readonly Dictionary<string, ClientAnswer> Answers = new()
    {
        ["VISIONOS"] = new(), ["ANDROID_VR"] = new(), ["IOS"] = new() { Direct = true, Hls = true },
    };

    public int ServiceWorkerFetches;
    public Func<string, ClientAnswer, ClientAnswer>? Override;
    /// <summary>Hosts (or clients at YouTube's player) that can't be reached.</summary>
    public readonly HashSet<string> Unreachable = [];

    public FakeHandler Handler { get; }

    public FakeYouTube()
    {
        Handler = new FakeHandler(Respond);
    }

    HttpResponseMessage Respond(SeenRequest r)
    {
        var path = r.Url.AbsolutePath;
        if (Unreachable.Contains(r.Url.Host) || (path == "/youtubei/v1/player" && Unreachable.Contains(r.ClientName!))) throw new HttpRequestException("No such host is known.");
        if (path == "/sw.js_data")
        {
            Interlocked.Increment(ref ServiceWorkerFetches);
            return FakeHandler.ServiceWorker();
        }
        if (path == "/youtubei/v1/player")
        {
            var client = r.ClientName!;
            var a = Answers[client];
            if (Override != null) a = Override(client, a);
            var root = new JsonObject { ["playabilityStatus"] = new JsonObject { ["status"] = a.Status } };
            if (a.Reason != null) root["playabilityStatus"]!["reason"] = a.Reason;
            if (a.Status == "OK")
            {
                var videoId = r.Json.S("videoId");
                var formats = new JsonArray
                {
                    new JsonObject { ["itag"] = 251, ["mimeType"] = "audio/webm; codecs=\"opus\"", ["bitrate"] = 140000, ["url"] = $"https://rr1.googlevideo.com/{client}/251/{videoId}" },
                };
                if (a.Direct)
                {
                    var direct = new JsonObject
                    {
                        ["itag"] = 140, ["mimeType"] = "audio/mp4; codecs=\"mp4a.40.2\"", ["bitrate"] = 130000, ["averageBitrate"] = 129000,
                        ["url"] = $"https://rr1.googlevideo.com/{client}/140/{videoId}", ["loudnessDb"] = -1.5,
                    };
                    if (a.Length is { } length) direct["contentLength"] = length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    formats.Add(direct);
                }
                var streaming = new JsonObject { ["adaptiveFormats"] = formats, ["expiresInSeconds"] = "21540" };
                if (a.Hls) streaming["hlsManifestUrl"] = $"https://manifest.googlevideo.com/{client}/master/{videoId}.m3u8";
                root["streamingData"] = streaming;
                root["videoDetails"] = new JsonObject { ["videoId"] = videoId, ["lengthSeconds"] = "321" };
            }
            return FakeHandler.Json(root);
        }
        if (r.Url.Host == "manifest.googlevideo.com")
        {
            var client = r.Url.Segments[1].TrimEnd('/');
            if (path.Contains("/master/", StringComparison.Ordinal))
            {
                return FakeHandler.Text("#EXTM3U\n" +
                    $"#EXT-X-MEDIA:URI=\"https://manifest.googlevideo.com/{client}/media/233.m3u8\",TYPE=AUDIO,GROUP-ID=\"233\",NAME=\"low\"\n" +
                    $"#EXT-X-MEDIA:URI=\"https://manifest.googlevideo.com/{client}/media/234.m3u8\",TYPE=AUDIO,GROUP-ID=\"234\",NAME=\"high\",YT-EXT-ABSOLUTE-LOUDNESS=-12.350\n");
            }
            return Answers[client].HlsMediaLoads ? FakeHandler.Text("#EXTM3U\n#EXTINF:5.0,\nseg0.ts\n") : FakeHandler.Status(HttpStatusCode.Forbidden);
        }
        if (r.Url.Host == "rr1.googlevideo.com")
        {
            var client = r.Url.Segments[1].TrimEnd('/');
            if (Answers[client].Length is { } length)
            {
                Assert.Equal($"bytes={length - 2}-{length - 1}", r.Headers["Range"]);
                return FakeHandler.Status(Answers[client].EndProbe);
            }
            Assert.Equal("bytes=0-1", r.Headers["Range"]);
            return FakeHandler.Status(Answers[client].Probe);
        }
        return FakeHandler.Status(HttpStatusCode.NotFound);
    }

    /// <summary>The player calls, in order, as client names.</summary>
    public List<string> PlayerCalls() => Handler.Seen.Where(r => r.Url.AbsolutePath == "/youtubei/v1/player").Select(r => r.ClientName!).ToList();
}

/// <summary>The real lookup path, which reads and writes <see cref="YouTubeBotCheck"/>'s state: one at a time, each from
/// no pause.</summary>
[Collection("YouTubeBotCheck")]
public class StreamResolverFallbackTests : IDisposable
{
    DateTimeOffset _now = DateTimeOffset.UtcNow;

    public StreamResolverFallbackTests()
    {
        YouTubeBotCheck.Reset();
        YouTubeBotCheck.Now = () => _now;
    }

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeBotCheck.Changed = null;
        YouTubeBotCheck.Now = () => DateTimeOffset.UtcNow;
    }

    static (YouTubeStreamResolver, FakeYouTube, InnerTubeClient) Make(StreamPreference preference = StreamPreference.Direct)
    {
        var fake = new FakeYouTube();
        var client = new InnerTubeClient(handler: fake.Handler);
        return (new YouTubeStreamResolver(client, preference), fake, client);
    }

    [Fact]
    public void OrderIsTheSwiftClientsOrder() =>
        Assert.Equal(["VISIONOS", "ANDROID_VR", "IOS"], YouTubeStreamResolver.Order.Select(o => o.Name));

    [Fact]
    public async Task FirstClientsDirectUrlWins()
    {
        var (resolver, fake, _) = Make();
        var r = await resolver.ResolveAsync("vid1");
        Assert.Equal("VISIONOS", r.Client);
        Assert.Equal(140, r.Itag);
        Assert.Equal("https://rr1.googlevideo.com/VISIONOS/140/vid1", r.Stream.Url.OriginalString);
        Assert.StartsWith("audio/mp4", r.Stream.MimeType);
        Assert.Equal(129000, r.Stream.Bitrate);
        Assert.Equal(-1.5, r.Stream.LoudnessDb);
        Assert.Equal(321.0, r.Stream.Duration);
        Assert.Equal(InnerTubeProfile.VisionOS.UserAgent, r.Stream.HttpHeaders["User-Agent"]);
        Assert.Equal(["VISIONOS"], fake.PlayerCalls());
    }

    /// <summary>The file server pointed to one that is out of reach (no answer), and a moment later answered itself: the
    /// direct file is used. Without an answer both times the HLS rendition is.</summary>
    [Theory]
    [InlineData(1, "VISIONOS")]
    [InlineData(2, "VISIONOS HLS")]
    public async Task AFileServerWithoutAnAnswerIsAskedOnceMore(int silent, string used)
    {
        var fake = new FakeYouTube();
        fake.Answers["VISIONOS"].Hls = true;
        var asked = 0;
        var handler = new SilentHandler(r => r.RequestUri!.Host == "rr1.googlevideo.com" && Interlocked.Increment(ref asked) <= silent) { InnerHandler = fake.Handler };
        var resolver = new YouTubeStreamResolver(new InnerTubeClient(handler: handler))
        {
            ProbeLimits = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(silent == 2 ? 50 : 20_000)],
        };
        Assert.Equal(used, (await resolver.ResolveAsync("vid1")).Client);
        Assert.Equal(2, asked);
        Assert.Equal(["VISIONOS"], fake.PlayerCalls());
    }

    /// <summary>The first link's second server is out of reach: the player is asked once more, as its next link may name
    /// another one. Only then HLS: once per song, as YouTube counts every question (audit 2026-12-20, BUG-32).</summary>
    [Theory]
    [InlineData(1, 2, "VISIONOS")]
    [InlineData(2, 2, "VISIONOS HLS")]
    [InlineData(3, 2, "VISIONOS HLS")]
    public async Task ALinkWhoseServersAreOutOfReachIsAskedForAgain(int dead, int answers, string used)
    {
        var fake = new FakeYouTube();
        fake.Answers["VISIONOS"].Hls = true;
        var asked = 0;
        var handler = new SilentHandler(r => r.RequestUri!.Host == "rr1.googlevideo.com" && Interlocked.Increment(ref asked) <= dead
            ? throw new UnreachableServerException("rr2---sn-x.googlevideo.com") : false) { InnerHandler = fake.Handler };
        var resolver = new YouTubeStreamResolver(new InnerTubeClient(handler: handler));
        Assert.Equal(used, (await resolver.ResolveAsync("vid1")).Client);
        Assert.Equal(Enumerable.Repeat("VISIONOS", answers), fake.PlayerCalls());
    }

    /// <summary>Never answers the requests <paramref name="silent"/> picks.</summary>
    sealed class SilentHandler(Func<HttpRequestMessage, bool> silent) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (silent(request)) await Task.Delay(Timeout.Infinite, cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>A refusal (LOGIN_REQUIRED, as recorded live from ANDROID_VR) moves on to the next client.</summary>
    [Fact]
    public async Task RefusedClientFallsThroughInOrder()
    {
        var (resolver, fake, _) = Make();
        fake.Answers["VISIONOS"].Status = "UNPLAYABLE";
        fake.Answers["VISIONOS"].Reason = "This video is not available";
        var r = await resolver.ResolveAsync("vid1");
        Assert.Equal("ANDROID_VR", r.Client);
        Assert.Equal(["VISIONOS", "ANDROID_VR"], fake.PlayerCalls());
        // The client that worked is tried first next time.
        Assert.Equal("ANDROID_VR", resolver.PreferredClient);
        fake.Handler.Requests.Clear();
        await resolver.ResolveAsync("vid2");
        Assert.Equal(["ANDROID_VR"], fake.PlayerCalls());
    }

    /// <summary>A direct URL that answers 403 to the 2-byte probe (it needs a PO token) is never handed out.</summary>
    [Fact]
    public async Task ForbiddenProbeFallsBackToHlsThenNextClient()
    {
        var (resolver, fake, _) = Make();
        fake.Answers["VISIONOS"].Probe = HttpStatusCode.Forbidden;
        fake.Answers["VISIONOS"].Hls = true;
        var r = await resolver.ResolveAsync("vid1");
        Assert.Equal("VISIONOS HLS", r.Client);
        Assert.Equal(234, r.Itag);
        Assert.Equal(YouTubeStreamResolver.HlsMimeType, r.Stream.MimeType);
        Assert.Equal("https://manifest.googlevideo.com/VISIONOS/media/234.m3u8", r.Stream.Url.OriginalString);
        Assert.InRange(r.Stream.LoudnessDb!.Value, 1.649, 1.651);

        var (resolver2, fake2, _) = Make();
        fake2.Answers["VISIONOS"].Probe = HttpStatusCode.Forbidden;
        var r2 = await resolver2.ResolveAsync("vid1");
        Assert.Equal("ANDROID_VR", r2.Client);
    }

    /// <summary>googlevideo at times serves a direct file's start and answers 403 further in (2026-12-12): its end is
    /// probed, so such a URL is never handed out.</summary>
    [Fact]
    public async Task FileRefusedAtItsEndFallsBackToHls()
    {
        var (resolver, fake, _) = Make();
        fake.Answers["VISIONOS"].Length = 2_104_535;
        fake.Answers["VISIONOS"].Hls = true;
        Assert.Equal("VISIONOS", (await resolver.ResolveAsync("vid1")).Client);
        fake.Answers["VISIONOS"].EndProbe = HttpStatusCode.Forbidden;
        Assert.Equal("VISIONOS HLS", (await resolver.ResolveAsync("vid2")).Client);
    }

    /// <summary>A direct URL the player was refused is followed by HLS, that one (refused too) by the direct URL again;
    /// what the last lookup gave is remembered.</summary>
    [Fact]
    public async Task ForcedRefreshSwitchesTheRendition()
    {
        var (resolver, fake, _) = Make();
        fake.Answers["VISIONOS"].Hls = true;
        Assert.Equal("VISIONOS", (await resolver.ResolveAsync("vid1")).Client);
        Assert.Equal("VISIONOS HLS", (await resolver.ResolveAsync("vid1", forceRefresh: true)).Client);
        Assert.Equal("VISIONOS HLS", (await resolver.ResolveAsync("vid1")).Client);
        Assert.Equal("VISIONOS", (await resolver.ResolveAsync("vid1", forceRefresh: true)).Client);
        Assert.Equal(3, fake.PlayerCalls().Count);
    }

    /// <summary>Without an HLS rendition a forced lookup still gives a new direct URL.</summary>
    [Fact]
    public async Task ForcedRefreshWithoutHlsGivesADirectUrl()
    {
        var (resolver, fake, _) = Make();
        await resolver.ResolveAsync("vid1");
        Assert.Equal("VISIONOS", (await resolver.ResolveAsync("vid1", forceRefresh: true)).Client);
        Assert.Equal(2, fake.PlayerCalls().Count);
    }

    /// <summary>Whether a song in pieces may come as a file at the next lookup: then a download that can't take it says nothing
    /// lasting about the song.</summary>
    [Fact]
    public async Task PiecesSayWhetherTheSongMayComeAsAFile()
    {
        async Task<PlayableStream> Pieces(Action<FakeYouTube> with)
        {
            var (resolver, fake, _) = Make();
            foreach (var answer in fake.Answers.Values) answer.Hls = true;
            with(fake);
            var stream = (await resolver.ResolveAsync("vid1")).Stream;
            Assert.Equal(YouTubeStreamResolver.HlsMimeType, stream.MimeType);
            return stream;
        }
        // The file is there, but refused or out of reach now.
        Assert.True((await Pieces(f => f.Answers["VISIONOS"].Probe = HttpStatusCode.Forbidden)).MayComeAsFile);
        Assert.True((await Pieces(f => f.Unreachable.Add("rr1.googlevideo.com"))).MayComeAsFile);
        // A client that may have it gave no answer; the last one never gives a file.
        Assert.True((await Pieces(f => f.Unreachable.UnionWith(["VISIONOS", "ANDROID_VR"]))).MayComeAsFile);
        Assert.True((await Pieces(f =>
        {
            f.Answers["VISIONOS"].Hls = false;
            f.Answers["VISIONOS"].Probe = HttpStatusCode.Forbidden;
            f.Answers["ANDROID_VR"].Status = "LOGIN_REQUIRED";
        })).MayComeAsFile);
        // Nobody has a file of it.
        Assert.False((await Pieces(f => f.Answers["VISIONOS"].Direct = false)).MayComeAsFile);
        Assert.False((await Pieces(f => f.Answers["VISIONOS"].Status = f.Answers["ANDROID_VR"].Status = "LOGIN_REQUIRED")).MayComeAsFile);
        // The player had asked for pieces.
        var (played, server, _) = Make();
        server.Answers["VISIONOS"].Hls = true;
        Assert.False((await played.ResolveAsync("vid1")).Stream.MayComeAsFile);
        Assert.True((await played.ResolveAsync("vid1", forceRefresh: true)).Stream.MayComeAsFile);
    }

    /// <summary>IOS's direct formats need a PO token: only its HLS is used, even when the direct URL would probe fine.</summary>
    [Fact]
    public async Task IosOnlyGivesHls()
    {
        var (resolver, fake, _) = Make();
        fake.Answers["VISIONOS"].Status = "LOGIN_REQUIRED";
        fake.Answers["ANDROID_VR"].Status = "LOGIN_REQUIRED";
        var r = await resolver.ResolveAsync("vid1");
        Assert.Equal("IOS HLS", r.Client);
        Assert.DoesNotContain(fake.Handler.Seen, s => s.Url.Host == "rr1.googlevideo.com" && s.Url.AbsolutePath.StartsWith("/IOS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HlsPreferenceIsTheSwiftOrderWithinAClient()
    {
        var (resolver, fake, _) = Make(StreamPreference.Hls);
        fake.Answers["VISIONOS"].Hls = true;
        Assert.Equal("VISIONOS HLS", (await resolver.ResolveAsync("vid1")).Client);
        // An HLS media playlist that doesn't load falls back to the direct URL.
        var (resolver2, fake2, _) = Make(StreamPreference.Hls);
        fake2.Answers["VISIONOS"].Hls = true;
        fake2.Answers["VISIONOS"].HlsMediaLoads = false;
        Assert.Equal("VISIONOS", (await resolver2.ResolveAsync("vid1")).Client);
    }

    [Fact]
    public async Task EveryClientFailingSaysWhy()
    {
        var (resolver, fake, _) = Make();
        fake.Answers["VISIONOS"].Status = "LOGIN_REQUIRED";
        fake.Answers["VISIONOS"].Reason = "Sign in to confirm your age";
        fake.Answers["ANDROID_VR"].Direct = false;
        fake.Answers["IOS"].Hls = false;
        var e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid1"));
        Assert.Equal(ProviderErrorKind.Unplayable, e.Kind);
        Assert.Equal("VISIONOS: Sign in to confirm your age; ANDROID_VR: no playable audio; IOS: no playable audio", e.Detail);
    }

    /// <summary>The connection went while the song was looked up: that's the network's failure (a download goes back in
    /// line), not an unplayable song.</summary>
    [Fact]
    public async Task NoClientReachedIsANetworkFailure()
    {
        var (resolver, fake, _) = Make();
        fake.Unreachable.UnionWith(["VISIONOS", "ANDROID_VR", "IOS"]);
        var e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid1"));
        Assert.Equal(ProviderErrorKind.Network, e.Kind);
        Assert.Equal("No such host is known.", e.Detail);
        Assert.True(OpenMusic.Core.Library.DownloadQueue.IsNetworkFailure(e));
    }

    /// <summary>The player answered, then the connection went: the file couldn't be probed.</summary>
    [Fact]
    public async Task AFileThatCannotBeReachedIsANetworkFailure()
    {
        var (resolver, fake, _) = Make();
        fake.Unreachable.UnionWith(["rr1.googlevideo.com", "manifest.googlevideo.com"]);
        var e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid1"));
        Assert.Equal(ProviderErrorKind.Network, e.Kind);
    }

    /// <summary>One client said what's wrong with the song: that counts, and is told.</summary>
    [Fact]
    public async Task ARefusalAmongNetworkFailuresStaysUnplayable()
    {
        var (resolver, fake, _) = Make();
        fake.Answers["VISIONOS"].Status = "LOGIN_REQUIRED";
        fake.Answers["VISIONOS"].Reason = "Sign in to confirm your age";
        fake.Unreachable.UnionWith(["ANDROID_VR", "IOS"]);
        var e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid1"));
        Assert.Equal(ProviderErrorKind.Unplayable, e.Kind);
        Assert.StartsWith("VISIONOS: Sign in to confirm your age; ANDROID_VR: Network error", e.Detail);
        Assert.False(OpenMusic.Core.Library.DownloadQueue.MayBeOffline(e));
    }

    /// <summary>A Spotify song's copy looked up for a download while the connection is gone: not "there is no copy".</summary>
    [Fact]
    public async Task ACopyThatCannotBeLookedUpIsNotMissing()
    {
        var offline = true;
        using var provider = new YouTubeMusicProvider(new YouTubeMusicProviderOptions
        {
            Handler = new FakeHandler(_ => offline ? throw new HttpRequestException("No such host is known.") : FakeHandler.Json("{}")),
        });
        var song = new Track { Provider = ProviderId.Spotify, ProviderID = "s1", Title = "Song", Artists = [new ArtistRef(null, "Someone")] };
        var e = await Assert.ThrowsAsync<ProviderException>(() => provider.MatchSongAsync(song, throwOffline: true));
        Assert.Equal(ProviderErrorKind.Network, e.Kind);
        Assert.Null(await provider.MatchSongAsync(song)); // the player's stand-in, as before
        offline = false;
        Assert.Null(await provider.MatchSongAsync(song, throwOffline: true));
    }

    /// <summary>YouTube answers the search with an error: that isn't "no copy" either, or the song would rest for days.</summary>
    [Fact]
    public async Task ASearchYouTubeRefusesIsNotAMissingCopy()
    {
        using var provider = new YouTubeMusicProvider(new YouTubeMusicProviderOptions
        {
            Handler = new FakeHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)),
        });
        var song = new Track { Provider = ProviderId.Spotify, ProviderID = "s1", Title = "Song", Artists = [new ArtistRef(null, "Someone")] };
        var e = await Assert.ThrowsAsync<ProviderException>(() => provider.MatchSongAsync(song, throwFailed: true));
        Assert.False(OpenMusic.Core.Library.DownloadRests.IsLasting(e));
        Assert.Null(await provider.MatchSongAsync(song, throwOffline: true)); // the player, as before
    }

    static FakeYouTube.ClientAnswer BotCheck() => new() { Status = "LOGIN_REQUIRED", Reason = "Sign in to confirm you’re not a bot" };

    /// <summary>"Confirm you're not a bot" from the first client: the other clients aren't asked (the network is refused,
    /// not the client), a fresh visitor id (sw.js_data again), then one more try.</summary>
    [Fact]
    public async Task BotCheckRefreshesTheVisitorOnce()
    {
        var (resolver, fake, _) = Make();
        var rounds = 0;
        fake.Override = (client, a) =>
        {
            if (client == "VISIONOS") Interlocked.Increment(ref rounds);
            return Volatile.Read(ref rounds) <= 1 ? BotCheck() : a;
        };
        var r = await resolver.ResolveAsync("vid1");
        Assert.Equal("VISIONOS", r.Client);
        Assert.Equal(2, fake.ServiceWorkerFetches);
        Assert.Equal(["VISIONOS", "VISIONOS"], fake.PlayerCalls());
        Assert.False(YouTubeBotCheck.IsPaused);
        // A warning all the same: no Canvas, no beats in lists for a while.
        Assert.True(YouTubeBotCheck.ExtrasAreResting);
    }

    /// <summary>Refused everywhere: two player requests in all (not the three clients twice over), then the pause runs:
    /// one try for a song the listener plays, no fresh visitor id for it, and nothing more until the next try is due.</summary>
    [Fact]
    public async Task BotCheckStopsAskingAtOnce()
    {
        var (resolver, fake, _) = Make();
        fake.Override = (_, _) => BotCheck();
        var e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid1"));
        Assert.Contains("not a bot", e.Detail);
        Assert.Equal(["VISIONOS", "VISIONOS"], fake.PlayerCalls());
        Assert.Equal(2, fake.ServiceWorkerFetches);
        Assert.True(YouTubeBotCheck.IsPaused);

        // The refused song was a try: the next one right after it asks nothing.
        fake.Handler.Requests.Clear();
        Assert.Equal(YouTubeBotCheck.QuietMessage, (await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid2"))).Detail);
        Assert.Empty(fake.PlayerCalls());

        // The pause's one try: one request, no fresh visitor id.
        _now += YouTubeBotCheck.ProbeInterval;
        await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid2"));
        Assert.Equal(["VISIONOS"], fake.PlayerCalls());
        Assert.Equal(2, fake.ServiceWorkerFetches);

        // Then nothing until the next try is due.
        fake.Handler.Requests.Clear();
        var quiet = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid3"));
        Assert.Equal(YouTubeBotCheck.QuietMessage, quiet.Detail);
        Assert.Empty(fake.PlayerCalls());
    }

    /// <summary>The next launch: the same visitor id, the links that still hold (tried once, as the network may be another
    /// one) and the pause, so starting the app again asks YouTube's player nothing it was asked before.</summary>
    [Fact]
    public async Task TheNextLaunchAsksNothingTwice()
    {
        var file = Path.Combine(Path.GetTempPath(), "songless-memory-" + Guid.NewGuid().ToString("N"), "youtube.json");
        try
        {
            var (first, _, firstClient) = Make();
            var memory = new YouTubeMemory(file, firstClient, first, delay: TimeSpan.FromMilliseconds(20));
            var link = await first.ResolveAsync("vid1");
            await first.ResolveAsync("gone");
            YouTubeBotCheck.Note("Sign in to confirm you’re not a bot");
            memory.Save();
            var visitor = firstClient.VisitorData;
            Assert.NotNull(visitor);

            YouTubeBotCheck.Changed = null;
            YouTubeBotCheck.Reset();
            var (second, fake, secondClient) = Make();
            _ = new YouTubeMemory(file, secondClient, second, delay: TimeSpan.FromMinutes(1));
            Assert.Equal(visitor, secondClient.VisitorData);
            Assert.True(YouTubeBotCheck.IsPaused);
            // Also ahead of time, and while the pause runs.
            StreamResolution again;
            using (YouTubeBotCheck.Background()) again = await second.ResolveAsync("vid1");
            Assert.Equal(link.Stream.Url, again.Stream.Url);
            Assert.Equal(link.Stream.Duration, again.Stream.Duration);
            Assert.Equal(link.Stream.HttpHeaders, again.Stream.HttpHeaders);
            Assert.Equal(1, fake.Handler.Requests.Count(r => r.Url.Host == "rr1.googlevideo.com"));
            await second.ResolveAsync("vid1");
            Assert.Equal(1, fake.Handler.Requests.Count(r => r.Url.Host == "rr1.googlevideo.com"));
            Assert.Empty(fake.PlayerCalls());

            // On another network the link is refused: asked for again (here: the pause's try).
            fake.Answers["VISIONOS"].Probe = HttpStatusCode.Forbidden;
            _now += YouTubeBotCheck.ProbeInterval;
            Assert.Equal("ANDROID_VR", (await second.ResolveAsync("gone")).Client);
            Assert.Equal(["VISIONOS", "ANDROID_VR"], fake.PlayerCalls());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Fact]
    public void ADamagedOrForeignMemoryIsLeftOut()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "songless-memory-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var file = Path.Combine(folder, "youtube.json");
            File.WriteAllText(file, "{ not json");
            var (resolver, _, client) = Make();
            _ = new YouTubeMemory(file, client, resolver);
            File.WriteAllText(file, $$"""{"Version":1,"Streams":[{"Id":"a","Url":"https://example.com/a","Headers":{},"Expires":"{{DateTimeOffset.UtcNow.AddHours(3):O}}","Client":"VISIONOS"},{"Id":"b","Url":"https://rr1.googlevideo.com/b","Headers":{},"Expires":"{{DateTimeOffset.UtcNow.AddHours(3):O}}","Client":"VISIONOS"},{"Id":"c","Url":"https://rr1.googlevideo.com/c","Headers":{},"Expires":"{{DateTimeOffset.UtcNow.AddMinutes(3):O}}","Client":"VISIONOS"}]}""");
            _ = new YouTubeMemory(file, client, resolver);
            Assert.Equal(["b"], resolver.Known().Select(k => k.Id));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A fresh visitor id is tried once per pause: a bot check soon after one that a fresh id cleared stops at
    /// the first request.</summary>
    [Fact]
    public async Task FreshVisitorAtMostOncePerPause()
    {
        var (resolver, fake, _) = Make();
        var refuse = true;
        fake.Override = (_, a) => Volatile.Read(ref refuse) ? BotCheck() : a;
        // The first song: refused, a fresh visitor id, still refused.
        await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid1"));
        // YouTube answers again (the pause's try plays), then refuses again a song later.
        Volatile.Write(ref refuse, false);
        _now += YouTubeBotCheck.ProbeInterval;
        Assert.Equal("VISIONOS", (await resolver.ResolveAsync("vid2")).Client);
        Assert.False(YouTubeBotCheck.IsPaused);
        Volatile.Write(ref refuse, true);
        fake.Handler.Requests.Clear();
        var before = fake.ServiceWorkerFetches;
        await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid3"));
        Assert.Equal(["VISIONOS"], fake.PlayerCalls());
        Assert.Equal(before, fake.ServiceWorkerFetches);
        Assert.True(YouTubeBotCheck.IsPaused);
    }

    /// <summary>Background work (the next song looked up ahead, Flow and Skip Silence measuring, downloads) never takes the
    /// pause's one try: it fails quietly without a request, and the song the listener plays next still gets the try.
    /// A stream already looked up still serves it.</summary>
    [Fact]
    public async Task BackgroundLookupsLeaveThePausesTryToThePlayer()
    {
        var (resolver, fake, _) = Make();
        var cached = await resolver.ResolveAsync("known");
        YouTubeBotCheck.Note("Sign in to confirm you’re not a bot");
        fake.Handler.Requests.Clear();
        using (YouTubeBotCheck.Background())
        {
            var e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("next"));
            Assert.Equal(YouTubeBotCheck.QuietMessage, e.Detail);
            Assert.Same(cached, await resolver.ResolveAsync("known"));
        }
        // Looking ahead while paused returns at once, without a lookup.
        var fetches = resolver.FetchCount;
        resolver.Prefetch("other");
        Assert.Equal(fetches, resolver.FetchCount);
        Assert.Empty(fake.PlayerCalls());
        // The listener plays a song: the pause's one try, which ends the pause.
        _now += YouTubeBotCheck.ProbeInterval;
        Assert.Equal("VISIONOS", (await resolver.ResolveAsync("played")).Client);
        Assert.Equal(["VISIONOS"], fake.PlayerCalls());
        Assert.False(YouTubeBotCheck.IsPaused);
    }

    /// <summary>Prefetch's lookup runs as background work (seen from inside its player request), so a pause that starts
    /// while it's on its way never gives it the one try; the played song's lookup isn't background work.</summary>
    [Fact]
    public async Task PrefetchLooksUpAsBackgroundWork()
    {
        var (resolver, fake, _) = Make();
        var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Override = (_, answer) =>
        {
            seen.TrySetResult(YouTubeBotCheck.InBackground);
            return answer;
        };
        resolver.Prefetch("next");
        Assert.True(await seen.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(YouTubeBotCheck.InBackground);
        Assert.Equal("VISIONOS", (await resolver.ResolveAsync("next")).Client); // joins it, or its cached result

        var played = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Override = (_, answer) =>
        {
            played.TrySetResult(YouTubeBotCheck.InBackground);
            return answer;
        };
        await resolver.ResolveAsync("played");
        Assert.False(await played.Task);
    }

    [Fact]
    public void BackgroundScopeEndsWithItsBlock()
    {
        Assert.False(YouTubeBotCheck.InBackground);
        using (YouTubeBotCheck.Background())
        {
            Assert.True(YouTubeBotCheck.InBackground);
            using (YouTubeBotCheck.Background()) Assert.True(YouTubeBotCheck.InBackground);
            Assert.True(YouTubeBotCheck.InBackground);
        }
        Assert.False(YouTubeBotCheck.InBackground);
    }

    /// <summary>Each client's request carries its own identity (this caught ANDROID_VR's androidSdkVersion breaking the body).</summary>
    [Fact]
    public async Task PlayerRequestsCarryEachClientsContext()
    {
        var (resolver, fake, _) = Make();
        foreach (var name in new[] { "VISIONOS", "ANDROID_VR" }) fake.Answers[name].Status = "LOGIN_REQUIRED";
        fake.Answers["IOS"].Hls = false;
        await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid1"));
        var calls = fake.Handler.Seen.Where(r => r.Url.AbsolutePath == "/youtubei/v1/player").ToList();
        var vr = calls.First(c => c.ClientName == "ANDROID_VR");
        Assert.Equal(32, vr.Json.I("context", "client", "androidSdkVersion"));
        Assert.Equal("Quest 3", vr.Json.S("context", "client", "deviceModel"));
        Assert.Equal("28", vr.Headers["X-YouTube-Client-Name"]);
        Assert.Equal("www.youtube.com", vr.Url.Host);
        Assert.Equal(InnerTubeProfile.AndroidVR.UserAgent, vr.Headers["User-Agent"]);
        var vision = calls.First(c => c.ClientName == "VISIONOS");
        Assert.Equal("101", vision.Headers["X-YouTube-Client-Name"]);
        Assert.Equal("RealityDevice17,1", vision.Json.S("context", "client", "deviceModel"));
        Assert.True(vision.Json.B("contentCheckOk"));
        Assert.Equal("CgtGSVhUVVJFX1ZJU0lUT1IoAQ==", vision.Json.S("context", "client", "visitorData"));
        // Never signed: stream lookups go out without cookies.
        Assert.All(calls, c => Assert.False(c.Headers.ContainsKey("Cookie")));
    }

    [Fact]
    public void RecordedRefusalParses()
    {
        var info = new PlayerInfo(Fixture.Json("live_player_android_vr_refused"));
        Assert.Equal("LOGIN_REQUIRED", info.Status);
        Assert.Contains("not a bot", info.Reason);
        Assert.Empty(info.Formats);
    }
}

/// <summary>Cache policy (Swift: StreamResolverCache), with the lookup replaced by a counter.</summary>
public class StreamResolverCacheTests
{
    static YouTubeStreamResolver Make(TimeSpan validFor) =>
        new(new InnerTubeClient(handler: new FakeHandler(_ => FakeHandler.Status(HttpStatusCode.NotFound))), fetchOverride: (videoId, _) =>
        {
            var url = new Uri($"https://example.invalid/{videoId}/{Guid.NewGuid()}");
            return Task.FromResult(new StreamResolution(new PlayableStream(url) { ExpiresAt = DateTimeOffset.UtcNow + validFor }, "TEST", 234));
        });

    static readonly Track Track = new() { ProviderID = "FGBhQbmPwH8", Provider = ProviderId.YouTubeMusic, Title = "Test" };

    [Fact]
    public async Task ReusesAnUnexpiredStream()
    {
        var resolver = Make(TimeSpan.FromHours(6));
        var a = await resolver.ResolveStreamAsync(Track);
        var b = await resolver.ResolveStreamAsync(Track);
        Assert.Same(a, b);
        Assert.Equal(1, resolver.FetchCount);
    }

    [Fact]
    public async Task ForceRefreshSkipsTheCacheAndReplacesIt()
    {
        var resolver = Make(TimeSpan.FromHours(6));
        IStreamResolver generic = resolver;
        var cached = await generic.ResolveStreamAsync(Track, false, default);
        var fresh = await generic.ResolveStreamAsync(Track, true, default);
        Assert.NotEqual(cached, fresh);
        Assert.Equal(2, resolver.FetchCount);
        Assert.Same(fresh, await generic.ResolveStreamAsync(Track, false, default));
        Assert.Equal(2, resolver.FetchCount);
    }

    [Fact]
    public async Task RefetchesWhenLittleValidityIsLeft()
    {
        var resolver = Make(TimeSpan.FromSeconds(300));
        var a = await resolver.ResolveStreamAsync(Track);
        var b = await resolver.ResolveStreamAsync(Track);
        Assert.NotEqual(a, b);
        Assert.Equal(2, resolver.FetchCount);
    }

    [Fact]
    public async Task ConcurrentLookupsShareOneFetch()
    {
        var resolver = Make(TimeSpan.FromHours(6));
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => resolver.ResolveAsync("same")));
        Assert.Single(results.Select(r => r.Stream.Url).Distinct());
        Assert.Equal(1, resolver.FetchCount);
    }
}
