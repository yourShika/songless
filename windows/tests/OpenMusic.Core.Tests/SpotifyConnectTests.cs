using System.Globalization;
using System.Net;
using OpenMusic.Providers.Spotify;

namespace OpenMusic.Core.Tests;

/// <summary>The Connect engine against a pretend Spotify device: what it sends when our song ends, when the listener picks
/// another song in Spotify, and when ours starts again after that.</summary>
public class SpotifyConnectTests
{
    private sealed class Store : ISpotifyTokenStore
    {
        public SpotifyToken? Load() => new("access-1", "refresh-1", DateTimeOffset.UtcNow.AddHours(1), "scope", "0123456789abcdef0123456789abcdef");
        public bool Save(SpotifyToken? token) => true;
        public AccountInfo? LoadAccount() => new AccountInfo("Listener");
        public void SaveAccount(AccountInfo? account) { }
    }

    /// <summary>The device: the song it has, where, and whether it plays.</summary>
    private sealed class Device
    {
        private readonly Lock _lock = new();
        private string _uri = "spotify:track:own";
        private double _at;
        private double _duration = 200;
        private bool _playing;

        public bool Repeats { get; set; }

        public void Set(string uri, double at, double duration, bool playing = true)
        {
            lock (_lock) (_uri, _at, _duration, _playing) = (uri, at, duration, playing);
        }

        public HttpResponseMessage Answer(FakeHttp.Sent r)
        {
            lock (_lock)
            {
                switch (r.Method.Method, r.Path)
                {
                    case ("GET", "/v1/me"):
                        return FakeHttp.Json("""{"id":"me","display_name":"Listener"}""");
                    case ("GET", "/v1/me/player/devices"):
                        return FakeHttp.Json("""{"devices":[{"id":"d1","name":"Speaker","type":"Speaker","is_active":true}]}""");
                    case ("GET", "/v1/me/player"):
                        return FakeHttp.Json(string.Create(CultureInfo.InvariantCulture,
                            $$"""{"is_playing":{{(_playing ? "true" : "false")}},"repeat_state":"{{(Repeats ? "context" : "off")}}","progress_ms":{{(int)(_at * 1000)}},"item":{"duration_ms":{{(int)(_duration * 1000)}},"uri":"{{_uri}}"} }"""));
                    case ("PUT", "/v1/me/player/pause"):
                        _playing = false;
                        break;
                }
                return FakeHttp.Status(HttpStatusCode.NoContent);
            }
        }
    }

    private static readonly Track Own = new() { ProviderID = "own", Provider = ProviderId.Spotify, Title = "Own", Artists = [], Duration = 200 };

    private static async Task<(SpotifyConnectEngine, FakeHttp, Device, System.Collections.Concurrent.ConcurrentQueue<PlaybackEvent>)> Playing(double at)
    {
        var http = new FakeHttp();
        var device = new Device();
        http.Respond = device.Answer;
        var provider = new SpotifyProvider(new SpotifyProviderOptions { Store = new Store(), Handler = http });
        await provider.RestoreSessionAsync();
        var engine = provider.Engine;
        engine.PollInterval = 0.03;
        var events = new System.Collections.Concurrent.ConcurrentQueue<PlaybackEvent>();
        engine.OnEvent = events.Enqueue;
        device.Set("spotify:track:own", at, 200);
        await engine.LoadAsync(Own, at, autoplay: true, CancellationToken.None);
        Assert.True(await Until(() => http.Requests.Count(r => r.Method == HttpMethod.Get && r.Path == "/v1/me/player") >= 2));
        return (engine, http, device, events);
    }

    private static async Task<bool> Until(Func<bool> done)
    {
        for (var i = 0; i < 3000; i++)
        {
            if (done()) return true;
            await Task.Delay(10);
        }
        return done();
    }

    private static List<string> Commands(FakeHttp http) =>
        [.. http.Requests.Where(r => r.Method == HttpMethod.Put && r.Path.StartsWith("/v1/me/player/")).Select(r => r.Path["/v1/me/player/".Length..] + (r.Body is { Length: > 0 } body ? " " + body : ""))];

    [Fact]
    public async Task RepeatInSpotifyIsSwitchedOffOnce()
    {
        var (engine, http, device, events) = await Playing(at: 20);
        device.Repeats = true;
        Assert.True(await Until(() => Commands(http).Contains("repeat")));
        var asked = http.Requests.Count(r => r.Method == HttpMethod.Get);
        Assert.True(await Until(() => http.Requests.Count(r => r.Method == HttpMethod.Get) > asked + 3));
        Assert.Single(Commands(http), "repeat");
        // Should the song start over all the same, it is over.
        device.Set("spotify:track:own", 190, 200);
        asked = http.Requests.Count(r => r.Method == HttpMethod.Get);
        Assert.True(await Until(() => http.Requests.Count(r => r.Method == HttpMethod.Get) > asked + 2));
        device.Set("spotify:track:own", 0.4, 200);
        Assert.True(await Until(() => events.OfType<PlaybackEvent.Finished>().Any()));
        engine.Stop();
    }

    [Fact]
    public async Task SpotifyIsPausedWhenOurSongEnds()
    {
        var (engine, http, device, events) = await Playing(at: 198.5);
        var before = Commands(http).Count;
        device.Set("spotify:track:next", 0.2, 120);
        Assert.True(await Until(() => events.Contains(PlaybackEvent.Finished.Instance)));
        Assert.Equal(["pause"], Commands(http).Skip(before));
        Assert.Equal(200, engine.Duration);

        // Repeat One: our song again, not the one Spotify went on to.
        engine.Seek(0);
        engine.Play();
        Assert.True(await Until(() => events.Last() is PlaybackEvent.StateChanged { State: PlaybackState.Playing }));
        Assert.Equal("""play {"uris":["spotify:track:own"],"position_ms":0}""", Commands(http)[before + 1]);
        engine.Stop();
    }

    [Fact]
    public async Task AJumpShowsWhileSpotifyIsStillAsked()
    {
        var (engine, http, device, _) = await Playing(at: 100);
        engine.PollInterval = 60;
        await Task.Delay(150);
        // Awaited, with plenty of time: on a busy PC the engine's work has to find a thread first.
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var answer = new ManualResetEventSlim();
        http.Respond = r =>
        {
            if (r.Path == "/v1/me/player/seek")
            {
                asked.TrySetResult();
                answer.Wait(60_000);
            }
            return device.Answer(r);
        };
        var jump = Task.Run(() => engine.Seek(20));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.InRange(engine.CurrentTime, 20, 24);
        answer.Set();
        await jump;
        engine.Stop();
    }

    [Fact]
    public async Task ASongThatStoppedByItselfNeedsNoPause()
    {
        var (_, http, device, events) = await Playing(at: 198.5);
        var before = Commands(http).Count;
        device.Set("spotify:track:own", 0, 200, playing: false);
        Assert.True(await Until(() => events.Contains(PlaybackEvent.Finished.Instance)));
        Assert.Equal(before, Commands(http).Count);
    }

    [Fact]
    public async Task AfterASongPickedInSpotifyPlayStartsOursWhereItWas()
    {
        var (engine, http, device, events) = await Playing(at: 40);
        device.Set("spotify:track:other", 3, 90);
        Assert.True(await Until(() => events.LastOrDefault() is PlaybackEvent.StateChanged { State: PlaybackState.Paused }));
        // The bar stands where our song was, with our song's length.
        var at = engine.CurrentTime;
        Assert.InRange(at, 40, 42);
        await Task.Delay(60);
        Assert.Equal(at, engine.CurrentTime);
        Assert.Equal(200, engine.Duration);

        // The other song is left alone.
        var before = Commands(http).Count;
        engine.Pause();
        engine.Volume = 0.3f;
        engine.Seek(60);
        await Task.Delay(50);
        Assert.Equal(before, Commands(http).Count);
        Assert.Equal(60, engine.CurrentTime);

        device.Set("spotify:track:own", 60, 200);
        engine.Play();
        Assert.True(await Until(() => events.Last() is PlaybackEvent.StateChanged { State: PlaybackState.Playing } or PlaybackEvent.Time));
        Assert.True(await Until(() => Commands(http).Count >= before + 2));
        Assert.Equal("""play {"uris":["spotify:track:own"],"position_ms":60000}""", Commands(http)[before]);

        // Watched again: the next song picked there shows up too.
        var polls = http.Requests.Count;
        Assert.True(await Until(() => http.Requests.Count > polls + 2));
        device.Set("spotify:track:other", 3, 90);
        Assert.True(await Until(() => events.Last() is PlaybackEvent.StateChanged { State: PlaybackState.Paused }));
        engine.Stop();
    }

    /// <summary>Play after a song picked in Spotify, and another service's song right after it: what Spotify still starts
    /// goes quiet again. Another Spotify song isn't paused.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASongStartedAfterStopIsPaused(bool anotherSpotifySong)
    {
        var (engine, http, device, events) = await Playing(at: 40);
        device.Set("spotify:track:other", 3, 90);
        Assert.True(await Until(() => events.LastOrDefault() is PlaybackEvent.StateChanged { State: PlaybackState.Paused }));
        // Awaited, with plenty of time: on a busy PC the engine's work has to find a thread first.
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var answer = new ManualResetEventSlim();
        http.Respond = r =>
        {
            if (r.Path == "/v1/me/player/play" && r.Body?.Contains("own", StringComparison.Ordinal) == true)
            {
                asked.TrySetResult();
                answer.Wait(60_000);
            }
            return device.Answer(r);
        };
        var before = Commands(http).Count;
        var play = Task.Run(engine.Play);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(60));
        engine.Stop();
        if (anotherSpotifySong) await engine.LoadAsync(Own with { ProviderID = "new" }, 0, autoplay: true, CancellationToken.None);
        answer.Set();
        await play;
        // Play comes back before Spotify answered: the pause follows when it did.
        if (!anotherSpotifySong) Assert.True(await Until(() => Commands(http).Skip(before).Contains("pause")));
        await Task.Delay(50);
        var sent = Commands(http).Skip(before).ToList();
        Assert.StartsWith("play", sent[0]);
        Assert.Equal(anotherSpotifySong ? 0 : 1, sent.Count(c => c == "pause"));
        engine.Stop();
    }

    /// <summary>Paused (and played again) while the song still loads: what was said last counts once it is there, also when
    /// Spotify took the pause before the song or after it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APauseWhileTheSongLoadsCounts(bool playedAgain)
    {
        var (engine, http, device, events) = await Playing(at: 40);
        events.Clear();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var answer = new ManualResetEventSlim();
        http.Respond = r =>
        {
            if (r.Path == "/v1/me/player/play" && r.Body?.Contains("new", StringComparison.Ordinal) == true)
            {
                device.Set("spotify:track:new", 0, 200);
                asked.TrySetResult();
                answer.Wait(60_000);
            }
            else if (r.Method == HttpMethod.Put && r.Path == "/v1/me/player/play") device.Set("spotify:track:new", 0, 200);
            return device.Answer(r);
        };
        var load = Task.Run(() => engine.LoadAsync(Own with { ProviderID = "new" }, 0, autoplay: true, CancellationToken.None));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var before = Commands(http).Count;
        await Task.Run(engine.Pause);
        Assert.True(await Until(() => Commands(http).Skip(before).Contains("pause")));
        if (playedAgain) engine.Play();
        answer.Set();
        await load;
        var wanted = playedAgain ? PlaybackState.Playing : PlaybackState.Paused;
        Assert.Equal([wanted], events.OfType<PlaybackEvent.StateChanged>().Select(e => e.State));
        Assert.Equal(playedAgain ? "play" : "pause", Commands(http).Last(c => c is "play" or "pause"));
        // And it stays that way.
        var asks = http.Requests.Count(r => r.Method == HttpMethod.Get);
        Assert.True(await Until(() => http.Requests.Count(r => r.Method == HttpMethod.Get) > asks + 3));
        Assert.Equal([wanted], events.OfType<PlaybackEvent.StateChanged>().Select(e => e.State));
        engine.Stop();
    }

    /// <summary>Spotify's answers lag: right after our pause it may still say that it plays, which isn't the listener
    /// pressing play there. Later it is.</summary>
    [Fact]
    public async Task AnOldAnswerAfterAPauseIsNoPlay()
    {
        var (engine, http, device, events) = await Playing(at: 40);
        engine.AnswersLag = 60;
        events.Clear();
        engine.Pause();
        Assert.True(await Until(() => events.Contains(new PlaybackEvent.StateChanged(PlaybackState.Paused))));
        device.Set("spotify:track:own", 41, 200);
        var asks = http.Requests.Count(r => r.Method == HttpMethod.Get);
        Assert.True(await Until(() => http.Requests.Count(r => r.Method == HttpMethod.Get) > asks + 3));
        Assert.DoesNotContain(new PlaybackEvent.StateChanged(PlaybackState.Playing), events);
        engine.AnswersLag = 0;
        Assert.True(await Until(() => events.Contains(new PlaybackEvent.StateChanged(PlaybackState.Playing))));
        engine.Stop();
    }

    [Fact]
    public async Task AFailedPauseStillEndsTheSong()
    {
        var (_, http, device, events) = await Playing(at: 198.5);
        http.Respond = r => r.Path == "/v1/me/player/pause" ? FakeHttp.Status(HttpStatusCode.Forbidden) : device.Answer(r);
        device.Set("spotify:track:next", 0.2, 120);
        Assert.True(await Until(() => events.Contains(PlaybackEvent.Finished.Instance)));
    }

    // MARK: On a phone

    private static readonly SpotifyConnectEngine.Place Phone = new("Pixel", IsPhone: true);

    [Fact]
    public void OnAPhoneWhatIsActivePlaysElseThePhone()
    {
        var pc = new SpotifyConnectEngine.Device("1", "PC", "Computer", false);
        var other = new SpotifyConnectEngine.Device("2", "Old phone", "Smartphone", false);
        var own = new SpotifyConnectEngine.Device("3", "pixel", "Smartphone", false);
        var speaker = new SpotifyConnectEngine.Device("4", "Kitchen", "Speaker", true);
        Assert.Equal("4", SpotifyConnectEngine.Pick([pc, other, own, speaker], Phone)!.Id);
        Assert.Equal("1", SpotifyConnectEngine.Pick([pc, other, own, speaker], Phone, "1")!.Id);
        Assert.Equal("4", SpotifyConnectEngine.Pick([pc, speaker], Phone, "gone")!.Id);
        Assert.Equal("3", SpotifyConnectEngine.Pick([pc, other, own], Phone)!.Id);
        Assert.Equal("2", SpotifyConnectEngine.Pick([pc, other], Phone)!.Id);
        Assert.True(SpotifyConnectEngine.NeedsWake([pc], Phone, null));
        Assert.False(SpotifyConnectEngine.NeedsWake([pc], Phone, "1"));
        Assert.False(SpotifyConnectEngine.NeedsWake([pc, other], Phone, null));
        Assert.False(SpotifyConnectEngine.NeedsWake([speaker], Phone, null));
    }

    /// <param name="listed">Spotify lists the phone although it sleeps, and can't reach it; else it lists nothing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASleepingPhoneIsWokenOnceAndItsVolumeStaysAlone(bool listed)
    {
        var http = new FakeHttp();
        var device = new Device();
        var (awake, woken, back) = (false, 0, 0);
        const string phone = """{"devices":[{"id":"p1","name":"Pixel","type":"Smartphone","is_active":false}]}""";
        http.Respond = r => (r.Method.Method, r.Path) switch
        {
            ("GET", "/v1/me/player/devices") => FakeHttp.Json(awake || listed ? phone : """{"devices":[]}"""),
            ("PUT", "/v1/me/player/play") when !awake => FakeHttp.Status(HttpStatusCode.BadGateway),
            _ => device.Answer(r),
        };
        var provider = new SpotifyProvider(new SpotifyProviderOptions
        {
            Store = new Store(), Handler = http, Here = Phone, Woken = () => back++,
            WakeApp = uri => { Assert.Equal("spotify:track:own", uri); woken++; awake = true; return Task.FromResult(true); },
        });
        await provider.RestoreSessionAsync();
        provider.Engine.WakeLook = TimeSpan.FromMilliseconds(5);
        device.Set("spotify:track:own", 0, 200);
        await provider.Engine.LoadAsync(Own, 0, autoplay: true, CancellationToken.None);
        Assert.Equal((1, 1), (woken, back));
        Assert.Equal("p1", http.Requests.Last(r => r.Method == HttpMethod.Put && r.Path == "/v1/me/player/play").Query("device_id"));
        provider.Engine.Volume = 0.4f;
        await Task.Delay(50);
        Assert.DoesNotContain("volume", Commands(http));
        provider.Engine.Stop();
    }

    [Fact]
    public async Task WithoutTheSpotifyAppTheSongIsLeftToItsStandIn()
    {
        var http = new FakeHttp();
        var device = new Device();
        var back = 0;
        http.Respond = r => r.Path == "/v1/me/player/devices" ? FakeHttp.Json("""{"devices":[]}""") : device.Answer(r);
        var provider = new SpotifyProvider(new SpotifyProviderOptions { Store = new Store(), Handler = http, Here = Phone, Woken = () => back++, WakeApp = _ => Task.FromResult(false) });
        await provider.RestoreSessionAsync();
        var e = await Assert.ThrowsAsync<ProviderException>(() => provider.Engine.LoadAsync(Own, 0, autoplay: true, CancellationToken.None));
        Assert.Equal(ProviderErrorKind.Unplayable, e.Kind);
        Assert.Equal(0, back);
        Assert.Empty(Commands(http));
    }
}
