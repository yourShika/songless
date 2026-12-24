using System.Net;
using System.Text.Json.Nodes;
using OpenMusic.Providers.SoundCloud;

namespace OpenMusic.Core.Tests;

/// <summary>Which of a SoundCloud song's encodings plays when some of them answer 404, and what is remembered when none does
/// (Swift: SoundCloudStreamResolver).</summary>
public class SoundCloudStreamTests
{
    private const string Mp3 = "audio/mpeg", Aac = "audio/mp4; codecs=\"mp4a.40.2\"", Adaptive = "audio/mpegurl";

    /// <summary>A song with these encodings; "/stream/n" is the n-th one's address.</summary>
    private static (SoundCloudProvider Provider, FakeHttp Http) Song(string policy, Func<int, HttpResponseMessage> answer, params (string Protocol, string Mime, string Preset, bool Snipped)[] streams)
    {
        var http = new FakeHttp();
        var list = new JsonArray([.. streams.Select((s, i) => new JsonObject
        {
            ["url"] = $"https://api-v2.soundcloud.com/stream/{i}", ["preset"] = s.Preset, ["snipped"] = s.Snipped,
            ["format"] = new JsonObject { ["protocol"] = s.Protocol, ["mime_type"] = s.Mime },
        })]);
        var song = new JsonObject
        {
            ["kind"] = "track", ["id"] = 9, ["title"] = "Song", ["duration"] = 200_000, ["full_duration"] = 200_000, ["policy"] = policy, ["track_authorization"] = "auth",
            ["media"] = new JsonObject { ["transcodings"] = list },
        }.ToJsonString();
        http.Respond = r => r.Path == "/tracks/9" ? FakeHttp.Json(song)
            : r.Path.StartsWith("/stream/", StringComparison.Ordinal) ? answer(int.Parse(r.Path[8..], System.Globalization.CultureInfo.InvariantCulture)) : FakeHttp.Status(HttpStatusCode.NotFound);
        return (new SoundCloudProvider(new SoundCloudProviderOptions { Store = new SoundCloudApiTests.Store(), Handler = http }), http);
    }

    private static readonly Track Nine = new() { ProviderID = "9", Provider = ProviderId.SoundCloud, Title = "Song" };
    private static HttpResponseMessage Link(int n) => FakeHttp.Json($$"""{"url":"https://cf-media.sndcdn.com/{{n}}.mp3"}""");
    private static List<int> Asked(FakeHttp http) => [.. http.Requests.Where(r => r.Path.StartsWith("/stream/", StringComparison.Ordinal)).Select(r => r.Path[^1] - '0')];

    /// <summary>Five that would play, the best first.</summary>
    private static readonly (string, string, string, bool)[] Five =
        [("hls", Aac, "aac_160k", false), ("progressive", Mp3, "mp3_1_0", false), ("hls", Mp3, "mp3_1_0", false), ("hls", Aac, "aac_96k", false), ("hls", Aac, "aac_64k", false)];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task TheNextEncodingPlaysWhenOneIsGone(int gone)
    {
        var (soundcloud, http) = Song("ALLOW", n => n < gone ? FakeHttp.Status(HttpStatusCode.NotFound) : Link(n), Five);
        var stream = await soundcloud.StreamResolver.ResolveStreamAsync(Nine, false, CancellationToken.None);
        Assert.EndsWith($"/{gone}.mp3", stream.Url.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(Enumerable.Range(0, gone + 1), Asked(http));
        Assert.Null(soundcloud.StreamResolver.Unavailable.Remembered("9"));
    }

    [Theory]
    [InlineData("ALLOW", SoundCloudUnavailableReason.Missing)]
    [InlineData("BLOCK", SoundCloudUnavailableReason.Blocked)]
    public async Task AfterFourTheSongIsMissingAndRemembered(string policy, SoundCloudUnavailableReason reason)
    {
        var (soundcloud, http) = Song(policy, _ => FakeHttp.Status(HttpStatusCode.NotFound), Five);
        for (var turn = 0; turn < 2; turn++)
        {
            var e = await Assert.ThrowsAsync<SoundCloudUnavailable>(() => soundcloud.StreamResolver.ResolveStreamAsync(Nine, false, CancellationToken.None));
            Assert.Equal(reason, e.Reason);
        }
        Assert.Equal([0, 1, 2, 3], Asked(http));
        // The listener asks for it: SoundCloud is asked again.
        soundcloud.StreamResolver.Unavailable.Forget("9");
        await Assert.ThrowsAsync<SoundCloudUnavailable>(() => soundcloud.StreamResolver.ResolveStreamAsync(Nine, false, CancellationToken.None));
        Assert.Equal(8, Asked(http).Count);
    }

    /// <summary>The adaptive playlist's type only begins like MP3's, and its address answers 404.</summary>
    [Fact]
    public async Task TheAdaptivePlaylistIsNoMp3()
    {
        var (soundcloud, http) = Song("ALLOW", Link, ("hls", Adaptive, "abr_sq", false), ("progressive", Mp3, "mp3_1_0", false));
        Assert.EndsWith("/1.mp3", (await soundcloud.StreamResolver.ResolveStreamAsync(Nine, false, CancellationToken.None)).Url.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal([1], Asked(http));
        // Nor does it make a song playable that is only there encrypted.
        (soundcloud, http) = Song("ALLOW", Link, ("hls", Adaptive, "abr_sq", false), ("ctr-encrypted-hls", Aac, "aac_160k", false));
        await Assert.ThrowsAsync<SoundCloudUnavailable>(() => soundcloud.StreamResolver.ResolveStreamAsync(Nine, false, CancellationToken.None));
        Assert.Empty(Asked(http));
    }

    [Fact]
    public async Task APreviewNeverStandsInForTheSong()
    {
        var (soundcloud, http) = Song("ALLOW", n => n == 0 ? FakeHttp.Status(HttpStatusCode.NotFound) : Link(n), ("progressive", Mp3, "mp3_1_0", false), ("hls", Aac, "aac_160k", true));
        var e = await Assert.ThrowsAsync<SoundCloudUnavailable>(() => soundcloud.StreamResolver.ResolveStreamAsync(Nine, false, CancellationToken.None));
        Assert.Equal(SoundCloudUnavailableReason.Missing, e.Reason);
        Assert.Equal([0], Asked(http));
    }

    /// <summary>Anything but a 404 isn't the encoding's fault: no other one is asked, and nothing is remembered.</summary>
    [Fact]
    public async Task AnotherErrorStopsAtOnce()
    {
        var (soundcloud, http) = Song("ALLOW", _ => FakeHttp.Status(HttpStatusCode.InternalServerError), Five);
        var e = await Assert.ThrowsAsync<ProviderException>(() => soundcloud.StreamResolver.ResolveStreamAsync(Nine, false, CancellationToken.None));
        Assert.Equal(ProviderErrorKind.Server, e.Kind);
        Assert.Equal([0], Asked(http).Distinct());
        Assert.Null(soundcloud.StreamResolver.Unavailable.Remembered("9"));
    }

    [Theory]
    [InlineData("ALLOW", SoundCloudUnavailableReason.Protected)]
    [InlineData("BLOCK", SoundCloudUnavailableReason.Blocked)]
    public async Task EncryptedStreamsAreLeftAlone(string policy, SoundCloudUnavailableReason reason)
    {
        var (soundcloud, http) = Song(policy, Link, ("ctr-encrypted-hls", Aac, "aac_160k", false), ("cbc-encrypted-hls", Aac, "aac_160k", false));
        Assert.Equal(reason, (await Assert.ThrowsAsync<SoundCloudUnavailable>(() => soundcloud.StreamResolver.ResolveStreamAsync(Nine, false, CancellationToken.None))).Reason);
        Assert.Empty(Asked(http));
    }

    [Fact]
    public void WhatIsMissingIsAskedForAgainAfterADay()
    {
        var folder = Directory.CreateTempSubdirectory("songless-soundcloud-").FullName;
        try
        {
            var now = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            var path = Path.Combine(folder, "unavailable.json");
            var memory = new SoundCloudUnavailable.Memory(path, () => now);
            memory.Remember(SoundCloudUnavailableReason.Protected, "1");
            memory.Remember(SoundCloudUnavailableReason.Blocked, "2");
            memory.Remember(SoundCloudUnavailableReason.Missing, "3");
            SoundCloudUnavailableReason?[] After(double days)
            {
                var later = new SoundCloudUnavailable.Memory(path, () => now.AddDays(days));
                return [.. new[] { "1", "2", "3" }.Select(id => later.Remembered(id)?.Reason)];
            }
            Assert.Equal([SoundCloudUnavailableReason.Protected, SoundCloudUnavailableReason.Blocked, SoundCloudUnavailableReason.Missing], After(0.9));
            Assert.Equal([SoundCloudUnavailableReason.Protected, SoundCloudUnavailableReason.Blocked, null], After(1));
            Assert.Equal([null, null, null], After(7));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
