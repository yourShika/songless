using System.Net;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube.InnerTube;
using OpenMusic.Providers.YouTube.Playback;
using Xunit;
using Xunit.Abstractions;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>A second server out of reach costs at most one more question per song, a bot check on it rests the extras, and a
/// server found out of reach while the line was gone is used again once it is back (audit 2026-12-20, BUG-32).</summary>
[Collection("YouTubeBotCheck")]
public sealed class StreamServerQuestionsTests : IDisposable
{
    readonly ITestOutputHelper _out;
    DateTimeOffset _now = DateTimeOffset.UtcNow;
    public StreamServerQuestionsTests(ITestOutputHelper output)
    {
        _out = output;
        YouTubeBotCheck.Reset();
        YouTubeBotCheck.Now = () => _now;
    }
    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        YouTubeBotCheck.Changed = null;
        YouTubeBotCheck.Now = () => DateTimeOffset.UtcNow;
    }

    sealed class Via(Func<HttpRequestMessage, Task<HttpResponseMessage?>> first) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            await first(request) ?? await base.SendAsync(request, ct);
    }
    static bool File(HttpRequestMessage r) => r.RequestUri!.Host == "rr1.googlevideo.com";

    /// <summary>The second question to the player is refused with the bot check: the song plays by HLS, the extras rest.</summary>
    [Fact]
    public async Task ABotCheckOnTheSecondQuestionStartsThePause()
    {
        var fake = new FakeYouTube();
        foreach (var a in fake.Answers.Values) a.Hls = true;
        var asked = 0;
        fake.Override = (_, a) => ++asked == 1 ? a : new FakeYouTube.ClientAnswer { Status = "LOGIN_REQUIRED", Reason = "Sign in to confirm you’re not a bot" };
        var resolver = new YouTubeStreamResolver(new InnerTubeClient(handler: new Via(r => File(r) ? throw new UnreachableServerException("rr2---sn-x.googlevideo.com") : Task.FromResult<HttpResponseMessage?>(null)) { InnerHandler = fake.Handler }));
        string used;
        try { used = (await resolver.ResolveAsync("vid1")).Client; } catch (Exception e) { used = e.Message; }
        _out.WriteLine($"{used}; asked {string.Join(",", fake.PlayerCalls())}; paused {YouTubeBotCheck.IsPaused}; extras rest {YouTubeBotCheck.ExtrasAreResting}");
        Assert.Equal("VISIONOS HLS", used);
        Assert.True(YouTubeBotCheck.ExtrasAreResting);
    }

    /// <summary>How many questions one song costs when every second server is out of reach and there is no HLS: each client
    /// once, and one more question for the whole song (it was 7).</summary>
    [Fact]
    public async Task QuestionsPerSongWhenServersAreOutOfReach()
    {
        var fake = new FakeYouTube();
        fake.Answers["IOS"].Hls = false;
        var resolver = new YouTubeStreamResolver(new InnerTubeClient(handler: new Via(r => File(r) ? throw new UnreachableServerException("rr2---sn-x.googlevideo.com") : Task.FromResult<HttpResponseMessage?>(null)) { InnerHandler = fake.Handler }));
        string used;
        try { used = (await resolver.ResolveAsync("vid1")).Client; } catch (Exception e) { used = e.Message; }
        _out.WriteLine($"{used}; {fake.PlayerCalls().Count} questions: {string.Join(",", fake.PlayerCalls())}");
        Assert.Equal(["VISIONOS", "VISIONOS", "ANDROID_VR", "IOS"], fake.PlayerCalls());
    }

    /// <summary>The second question gets no answer (a short drop): the first answer's HLS is still good.</summary>
    [Fact]
    public async Task ALostSecondQuestionStillUsesTheHlsOfTheFirst()
    {
        var fake = new FakeYouTube();
        foreach (var a in fake.Answers.Values) a.Hls = true;
        var asked = 0;
        var resolver = new YouTubeStreamResolver(new InnerTubeClient(handler: new Via(r =>
        {
            if (File(r)) throw new UnreachableServerException("rr2---sn-x.googlevideo.com");
            if (r.RequestUri!.AbsolutePath == "/youtubei/v1/player" && ++asked == 2) throw new HttpRequestException("dropped");
            return Task.FromResult<HttpResponseMessage?>(null);
        }) { InnerHandler = fake.Handler }));
        string used;
        try { used = (await resolver.ResolveAsync("vid1")).Client; } catch (Exception e) { used = e.Message; }
        _out.WriteLine($"{used}; asked {asked}");
        Assert.Equal("VISIONOS HLS", used);
    }

    [Fact]
    public async Task Offline_FailsFastAsANetworkErrorWithoutAPause()
    {
        var resolver = new YouTubeStreamResolver(new InnerTubeClient(handler: new Via(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError))));
        var w = System.Diagnostics.Stopwatch.StartNew();
        var e = await Assert.ThrowsAnyAsync<Exception>(() => resolver.ResolveAsync("vid1"));
        _out.WriteLine($"{e.GetType().Name} {(e as ProviderException)?.Kind} {w.ElapsedMilliseconds} ms");
        Assert.True(NetworkErrors.Is(e));
        Assert.False(YouTubeBotCheck.IsPaused);
        Assert.True(w.ElapsedMilliseconds < 6000);
    }

    // MARK: StreamServers

    sealed class Fake(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public int Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { Asked++; return answer(r, ct); }
    }
    static Task<HttpResponseMessage> Ok() => Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent));

    /// <summary>The line was gone for a moment while the first server was silent; back again, a good server isn't avoided.</summary>
    [Fact]
    public async Task AGoodServerIsUsedAgainOnceTheLineIsBack()
    {
        var up = false;
        const string link = "https://rr1---sn-a.googlevideo.com/videoplayback?mn=sn-a%2Csn-lineback1&fvip=3";
        var first = new Fake(async (_, ct) => { if (!up) { await Task.Delay(60, ct); throw new HttpRequestException(HttpRequestError.ConnectionError); }
            return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://rr3---sn-lineback1.googlevideo.com/videoplayback?n=2") } }; });
        var second = new Fake((_, _) => up ? Ok() : throw new HttpRequestException(HttpRequestError.ConnectionError));
        var http = new HttpClient(new StreamServers(new Fake((_, _) => Ok()), first, second) { SecondAfter = TimeSpan.FromMilliseconds(5), Pause = TimeSpan.FromMilliseconds(5) });
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync(link));
        Assert.True(StreamServers.HasUnreachable(new Uri(link)));
        up = true;
        var request = new HttpRequestMessage(HttpMethod.Get, link);
        request.Options.Set(StreamServers.Patience, TimeSpan.FromMilliseconds(300));
        string result;
        try { result = (await http.SendAsync(request)).StatusCode.ToString(); } catch (Exception e) { result = e.GetType().Name; }
        _out.WriteLine($"back online: {result}, second asked {second.Asked}");
        Assert.Equal("PartialContent", result);
    }

    [Fact]
    public async Task Offline_TheFirstTryFailsAtOnce()
    {
        var dead = new Fake((_, _) => throw new HttpRequestException(HttpRequestError.ConnectionError));
        var http = new HttpClient(new StreamServers(new Fake((_, _) => Ok()), dead, dead));
        var w = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync("https://rr1---sn-a.googlevideo.com/videoplayback"));
        Assert.True(w.ElapsedMilliseconds < 1000);
        Assert.Equal(1, dead.Asked);
    }
}
