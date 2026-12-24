using System.Text.Json;
using OpenMusic.Providers.Spotify;

namespace OpenMusic.Core.Tests;

public class SpotifyTests
{
    [Fact]
    public void AuthorizeUrlCarriesTheLoopbackRedirect()
    {
        var pkce = SpotifyAuth.Pkce.Create();
        Assert.Equal(43, pkce.Challenge.Length);
        Assert.DoesNotContain('=', pkce.Challenge);
        var url = SpotifyAuth.AuthorizeUrl("0123456789abcdef0123456789abcdef", pkce, "st").ToString();
        Assert.StartsWith("https://accounts.spotify.com/authorize?client_id=0123456789abcdef0123456789abcdef&response_type=code&redirect_uri=", url);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:43827/callback"), url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Equal("http://127.0.0.1:43827/callback", SpotifyAuth.RedirectUri);
    }

    [Fact]
    public async Task LoopbackReceiverReadsTheRedirect()
    {
        using var receiver = new LoopbackReceiver(0);
        var wait = receiver.WaitAsync("/callback", "<p>done</p>", CancellationToken.None);
        using var http = new HttpClient();
        var stray = await http.GetAsync($"http://127.0.0.1:{receiver.Port}/favicon.ico");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, stray.StatusCode);
        var page = await http.GetStringAsync($"http://127.0.0.1:{receiver.Port}/callback?code=abc%2Fd&state=s+1");
        Assert.Equal("<p>done</p>", page);
        var query = await wait;
        Assert.Equal("abc/d", query["code"]);
        Assert.Equal("s 1", query["state"]);
    }

    [Fact]
    public void TokenRoundTrips()
    {
        var token = new SpotifyToken("a", "r", DateTimeOffset.FromUnixTimeSeconds(1_900_000_000), "s", "cid");
        Assert.Equal(token, SpotifyToken.FromJson(token.ToJson()));
        Assert.Null(SpotifyToken.FromJson("{}"u8.ToArray()));
    }

    [Fact]
    public void PlaylistEntriesReadTheNewItemField()
    {
        using var doc = JsonDocument.Parse("""
        {"offset": 100, "items": [
          {"item": {"type": "track", "id": "a", "name": "A", "uri": "spotify:track:a", "duration_ms": 1000, "artists": [{"id": "x", "name": "X"}], "album": {"id": "al", "name": "Al", "images": []}}},
          {"item": {"type": "episode", "id": "e", "name": "E", "uri": "spotify:episode:e"}},
          {"track": {"type": "track", "id": "b", "name": "B", "duration_ms": 2000, "artists": [], "is_local": true}}
        ]}
        """);
        var (tracks, positions, count, unlisted) = SpotifyProvider.Entries(doc.RootElement);
        Assert.Equal(["a", "b"], tracks.Select(t => t.ProviderID));
        Assert.Equal([100, 102], positions);
        Assert.Equal(3, count);
        Assert.Equal("spotify:episode:e", unlisted[101]);
        Assert.False(tracks[1].IsPlayable);
        Assert.Equal("Al", tracks[0].Album?.Title);
    }

    [Fact]
    public void ApiErrorsName()
    {
        var premium = SpotifyApi.Error(403, """{"error":{"status":403,"message":"Player command failed: Premium required","reason":"PREMIUM_REQUIRED"}}"""u8.ToArray());
        Assert.Equal(ProviderErrorKind.Unplayable, premium.Kind);
        Assert.Equal(ProviderErrorKind.NotFound, SpotifyApi.Error(404, "{}"u8.ToArray()).Kind);
        Assert.Equal(ProviderErrorKind.Unplayable, SpotifyApi.Error(404, """{"error":{"reason":"NO_ACTIVE_DEVICE"}}"""u8.ToArray()).Kind);
    }

    private static RemoteSample S(RemotePlayerState state, string? uri, double position, double at) => new(state, uri, position, 200, at);

    [Fact]
    public void EndOfTrackIsSeenFromSamples()
    {
        var d = new EndOfTrackDetector("spotify:track:a", 200);
        Assert.Equal(EndOfTrackDetector.Verdict.Waiting, d.Ingest(S(RemotePlayerState.Playing, "spotify:track:old", 50, 0)));
        Assert.Equal(EndOfTrackDetector.Verdict.Playing, d.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 0, 1)));
        Assert.Equal(EndOfTrackDetector.Verdict.Playing, d.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 198.5, 200)));
        // Spotify went on into its own queue right at the end.
        Assert.Equal(EndOfTrackDetector.Verdict.Finished, d.Ingest(S(RemotePlayerState.Playing, "spotify:track:next", 1, 202)));

        var replaced = new EndOfTrackDetector("spotify:track:a", 200);
        replaced.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 10, 0));
        Assert.Equal(EndOfTrackDetector.Verdict.Replaced, replaced.Ingest(S(RemotePlayerState.Playing, "spotify:track:other", 3, 3)));

        // Repeat is on in Spotify, with its crossfade: the song starts over 10 s before its end.
        var again = new EndOfTrackDetector("spotify:track:a", 200);
        again.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 187, 0));
        Assert.Equal(EndOfTrackDetector.Verdict.Finished, again.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 1, 4)));
        // The listener went back to the start there, also when Spotify first tells the old place once more.
        var moved = new EndOfTrackDetector("spotify:track:a", 200);
        moved.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 192, 0));
        moved.Moved(2, 1);
        Assert.Equal(EndOfTrackDetector.Verdict.Playing, moved.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 194, 2)));
        Assert.Equal(EndOfTrackDetector.Verdict.Playing, moved.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 5, 4)));
        // Back to the start in the middle of the song, in Spotify: it plays on.
        // From the first seconds to the last ones, and Spotify tells the old place once more. The end itself still is one.
        foreach (var state in new[] { RemotePlayerState.Playing, RemotePlayerState.Paused })
        {
            var same = state == RemotePlayerState.Playing ? EndOfTrackDetector.Verdict.Playing : EndOfTrackDetector.Verdict.Paused;
            var toEnd = new EndOfTrackDetector("spotify:track:a", 200);
            toEnd.Ingest(S(state, "spotify:track:a", 0.4, 0));
            toEnd.Moved(100, 0.5);
            toEnd.Moved(198, 1);
            Assert.Equal(same, toEnd.Ingest(S(state, "spotify:track:a", state == RemotePlayerState.Playing ? 1.9 : 0.4, 1.5)));
            Assert.Equal(same, toEnd.Ingest(S(state, "spotify:track:a", 198.4, 2.4)));
            Assert.Equal(EndOfTrackDetector.Verdict.Finished, toEnd.Ingest(S(state, "spotify:track:a", 0.2, 4.4)));
        }
        // Too short a way to the end to tell the two apart at once: a little later it is the song starting over.
        var over = new EndOfTrackDetector("spotify:track:a", 200);
        over.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 0.4, 0));
        over.Moved(199, 1);
        Assert.Equal(EndOfTrackDetector.Verdict.Playing, over.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 0.5, 2.5)));
        Assert.Equal(EndOfTrackDetector.Verdict.Finished, over.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 2.2, 4.2)));

        // The seek takes longer than Spotify's answers lag, or was refused: the song goes on where it was, and is no end.
        foreach (var state in new[] { RemotePlayerState.Playing, RemotePlayerState.Paused })
        {
            var same = state == RemotePlayerState.Playing ? EndOfTrackDetector.Verdict.Playing : EndOfTrackDetector.Verdict.Paused;
            var slow = new EndOfTrackDetector("spotify:track:a", 200);
            slow.Ingest(S(state, "spotify:track:a", 0.4, 0));
            slow.Moved(198, 1);
            foreach (var time in new[] { 2.0, 4.5, 6, 7 })
                Assert.Equal(same, slow.Ingest(S(state, "spotify:track:a", state == RemotePlayerState.Playing ? 0.4 + time : 0.4, time)));
            Assert.Equal(same, slow.Ingest(S(state, "spotify:track:a", 198.2, 8)));
            Assert.Equal(EndOfTrackDetector.Verdict.Finished, slow.Ingest(S(RemotePlayerState.Playing, "spotify:track:b", 0.4, 10)));
        }
        // Going back a moment too late: Spotify is in its own next song already. Once it went back, another song is the
        // listener's choice.
        var late = new EndOfTrackDetector("spotify:track:a", 200);
        late.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 199, 0));
        late.Moved(10, 0.5);
        Assert.Equal(EndOfTrackDetector.Verdict.Finished, late.Ingest(S(RemotePlayerState.Playing, "spotify:track:b", 0.4, 1.4)));
        var back = new EndOfTrackDetector("spotify:track:a", 200);
        back.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 199, 0));
        back.Moved(10, 0.5);
        Assert.Equal(EndOfTrackDetector.Verdict.Playing, back.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 10.4, 1)));
        Assert.Equal(EndOfTrackDetector.Verdict.Replaced, back.Ingest(S(RemotePlayerState.Playing, "spotify:track:b", 0.4, 2)));

        var early = new EndOfTrackDetector("spotify:track:a", 200);
        early.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 100, 0));
        Assert.Equal(EndOfTrackDetector.Verdict.Playing, early.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 1, 3)));

        var paused = new EndOfTrackDetector("spotify:track:a", 200);
        paused.Ingest(S(RemotePlayerState.Playing, "spotify:track:a", 10, 0));
        Assert.Equal(EndOfTrackDetector.Verdict.Paused, paused.Ingest(S(RemotePlayerState.Paused, "spotify:track:a", 13, 3)));
        Assert.Equal(0.25, EndOfTrackDetector.NextPollInterval(199, 200, 3));
        Assert.Equal(3, EndOfTrackDetector.NextPollInterval(10, 200, 3));
    }

    [Fact]
    public void RadioMixLeavesOutTheSeedAndRepeats()
    {
        var tracks = T.MakeTracks(6, provider: ProviderId.Spotify);
        var mix = SpotifyProvider.Mix([tracks.Take(4).ToList(), tracks.Skip(2).ToList()], tracks[0], 10);
        Assert.Equal(5, mix.Count);
        Assert.DoesNotContain(mix, t => t.ProviderID == tracks[0].ProviderID);
        Assert.Equal(mix.Count, mix.Select(t => t.ProviderID).Distinct().Count());
    }
}
