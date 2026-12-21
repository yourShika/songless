using System.Net;
using OpenMusic.Providers.YouTube.Playback;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>YouTube's first file server points to a second one, which may be out of reach.</summary>
public sealed class StreamServersTests
{
    sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    static HttpResponseMessage To(string host) => new(HttpStatusCode.Found) { Headers = { Location = new Uri($"https://{host}.googlevideo.com/videoplayback?n=2") } };
    static HttpResponseMessage Ok(HttpRequestMessage _) => new(HttpStatusCode.PartialContent);
    static HttpResponseMessage Dead(HttpRequestMessage _) => throw new TaskCanceledException("connect");

    static (HttpClient Http, Fake Other, Fake First, Fake Second) Make(Func<int, HttpResponseMessage> first, Func<HttpRequestMessage, HttpResponseMessage> second)
    {
        var n = 0;
        var (a, b, c) = (new Fake(Ok), new Fake(_ => first(++n)), new Fake(second));
        return (new HttpClient(new StreamServers(a, b, c) { Pause = TimeSpan.FromMilliseconds(5) }), a, b, c);
    }

    static HttpRequestMessage Ask(string url, double patience = 10)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "Test/1");
        request.Headers.TryAddWithoutValidation("Range", "bytes=5-9");
        request.Options.Set(StreamServers.Patience, TimeSpan.FromSeconds(patience));
        return request;
    }

    [Fact]
    public async Task ASecondServerInReachAnswersWithTheSameHeaders()
    {
        var (http, rest, first, second) = Make(_ => To("rr2---sn-near"), Ok);
        Assert.Equal(HttpStatusCode.PartialContent, (await http.SendAsync(Ask("https://rr1---sn-a.googlevideo.com/videoplayback"))).StatusCode);
        Assert.Single(first.Asked);
        Assert.Equal("rr2---sn-near.googlevideo.com", Assert.Single(second.Asked).RequestUri!.Host);
        Assert.Equal("bytes=5-9", second.Asked[0].Headers.Range!.ToString());
        Assert.Equal("Test/1", second.Asked[0].Headers.UserAgent.ToString());
        Assert.Empty(rest.Asked);
    }

    /// <summary>One try to reach it; its whole group is left alone afterwards.</summary>
    [Fact]
    public async Task AServerOutOfReachIsTriedOnceAndTheFirstOneAskedAgain()
    {
        var (http, _, first, second) = Make(n => n % 3 == 0 ? Ok(null!) : To($"rr{n}---sn-dead1"), Dead);
        for (var song = 1; song <= 2; song++)
        {
            Assert.Equal(HttpStatusCode.PartialContent, (await http.SendAsync(Ask("https://rr1---sn-a.googlevideo.com/videoplayback"))).StatusCode);
            Assert.Equal(3 * song, first.Asked.Count);
        }
        Assert.Single(second.Asked);
        Assert.True(StreamServers.HasUnreachable(new Uri("https://rr1---sn-a.googlevideo.com/videoplayback?x=1&mn=sn-a%2Csn-dead1&fvip=2")));
        Assert.False(StreamServers.HasUnreachable(new Uri("https://rr1---sn-a.googlevideo.com/videoplayback?mn=sn-a%2Csn-other&fvip=2")));
    }

    [Fact]
    public async Task AfterItsPatienceItSaysWhichServerIsOutOfReach()
    {
        var (http, _, first, _) = Make(_ => To("rr2---sn-dead2"), Dead);
        var e = await Assert.ThrowsAsync<UnreachableServerException>(() => http.SendAsync(Ask("https://rr1---sn-a.googlevideo.com/videoplayback", 0.1)));
        Assert.Contains("sn-dead2", e.Message);
        Assert.True(first.Asked.Count > 2);
    }

    [Fact]
    public async Task ARefusalAndOtherSitesAreLeftAlone()
    {
        var (http, rest, first, second) = Make(_ => new HttpResponseMessage(HttpStatusCode.Forbidden), Ok);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Ask("https://rr1---sn-a.googlevideo.com/videoplayback"))).StatusCode);
        await http.SendAsync(Ask("https://music.youtube.com/"));
        Assert.Single(rest.Asked);
        Assert.Single(first.Asked);
        Assert.Empty(second.Asked);
    }

    [Fact]
    public async Task ACancelledRequestStopsAsking()
    {
        var (http, _, _, _) = Make(_ => To("rr2---sn-dead3"), Dead);
        using var cancel = new CancellationTokenSource(60);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => http.SendAsync(Ask("https://rr1---sn-a.googlevideo.com/videoplayback"), cancel.Token));
    }

    sealed class Silent : HttpMessageHandler
    {
        public bool Cancelled { get; private set; }
        public TaskCompletionSource<HttpResponseMessage> Answer { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try { return await Answer.Task.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
        }
    }

    const string Both = "https://rr1---sn-a.googlevideo.com/videoplayback?mn=sn-a%2Csn-{0}&fvip=3&sig=a%3D%3D";

    /// <summary>The first server says nothing while it fetches the file: the second one, asked with the same link, has it.</summary>
    [Fact]
    public async Task ASilentFirstServerIsNotWaitedForWhenTheSecondHasTheFile()
    {
        var (first, second) = (new Silent(), new Fake(Ok));
        var http = new HttpClient(new StreamServers(new Fake(Ok), first, second) { SecondAfter = TimeSpan.FromMilliseconds(20) });
        Assert.Equal(HttpStatusCode.PartialContent, (await http.SendAsync(Ask(string.Format(null, Both, "near2")))).StatusCode);
        Assert.Equal(string.Format(null, Both, "near2").Replace("rr1---sn-a.", "rr3---sn-near2."), Assert.Single(second.Asked).RequestUri!.AbsoluteUri);
        // The silent one learns of it on its own thread: under load a moment after the answer is back.
        for (var waited = 0; !first.Cancelled && waited < 2000; waited += 10) await Task.Delay(10);
        Assert.True(first.Cancelled);
    }

    /// <summary>The second one can't help (out of reach, or it refuses): the first one's answer counts, however late.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASilentFirstServerIsWaitedForWhenTheSecondCannotHelp(bool dead)
    {
        var (first, second) = (new Silent(), new Fake(dead ? Dead : _ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var http = new HttpClient(new StreamServers(new Fake(Ok), first, second) { SecondAfter = TimeSpan.FromMilliseconds(5) });
        var asked = http.SendAsync(Ask(string.Format(null, Both, dead ? "dead4" : "near4")));
        while (second.Asked.Count == 0) await Task.Delay(5);
        await Task.Delay(50);
        Assert.False(asked.IsCompleted);
        first.Answer.SetResult(Ok(null!));
        Assert.Equal(HttpStatusCode.PartialContent, (await asked).StatusCode);
        Assert.False(first.Cancelled);
    }

    /// <summary>Further tries take the other ways in turn; one without a connection (no IPv6) is passed over.</summary>
    [Fact]
    public async Task FurtherTriesTakeNewConnectionsInTurn()
    {
        var (first, without, with) = (new Fake(_ => To("rr2---sn-dead5")), new Fake(_ => throw new HttpRequestException(HttpRequestError.ConnectionError)), new Fake(Ok));
        var http = new HttpClient(new StreamServers(new Fake(Ok), first, new Fake(Dead), without, with) { Pause = TimeSpan.FromMilliseconds(5) });
        Assert.Equal(HttpStatusCode.PartialContent, (await http.SendAsync(Ask("https://rr1---sn-a.googlevideo.com/videoplayback"))).StatusCode);
        Assert.Equal((1, 1, 1), (first.Asked.Count, without.Asked.Count, with.Asked.Count));
    }
}
