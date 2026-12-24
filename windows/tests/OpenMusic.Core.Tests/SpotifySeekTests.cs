using System.Globalization;
using System.Net;
using OpenMusic.Providers.Spotify;

namespace OpenMusic.Core.Tests;

/// <summary>Jumps in a song that plays in Spotify, against a pretend Spotify whose answers take their time and lag behind,
/// on a clock the test moves (Swift: PlaybackIntentTests). The bar and the lyrics follow <see cref="SpotifyConnectEngine.CurrentTime"/>
/// and the time events: neither may go back to a place the listener left.</summary>
public class SpotifySeekTests
{
    private sealed class Store : ISpotifyTokenStore
    {
        public SpotifyToken? Load() => new("access-1", "refresh-1", DateTimeOffset.UtcNow.AddHours(1), "scope", "0123456789abcdef0123456789abcdef");
        public bool Save(SpotifyToken? token) => true;
        public AccountInfo? LoadAccount() => new AccountInfo("Listener");
        public void SaveAccount(AccountInfo? account) { }
    }

    /// <summary>Stands until <see cref="Advance"/>; what waits for it goes on before that returns.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private sealed class Timer(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            public long At = long.MaxValue;
            public void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock._timers)
                {
                    clock._timers.Remove(this);
                    At = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock._now + dueTime.Ticks;
                    if (At != long.MaxValue) clock._timers.Add(this);
                }
                return true;
            }
            public void Dispose() { lock (clock._timers) clock._timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }

        private readonly List<Timer> _timers = [];
        private long _now = TimeSpan.TicksPerHour;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (_timers) return _now; }
        public double Seconds => GetTimestamp() / (double)TimeSpan.TicksPerSecond;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        /// <summary>Each step in its order; <paramref name="look"/> after each.</summary>
        public void Advance(double seconds, Action? look = null)
        {
            var end = GetTimestamp() + (long)(seconds * TimeSpan.TicksPerSecond);
            for (var next = GetTimestamp(); next < end;)
            {
                next = Math.Min(end, next + TimeSpan.TicksPerMillisecond * 50);
                while (true)
                {
                    Timer? due;
                    lock (_timers)
                    {
                        due = _timers.Where(t => t.At <= next).MinBy(t => t.At);
                        _now = due is null ? next : Math.Max(_now, due.At);
                        if (due is not null) _timers.Remove(due);
                    }
                    if (due is null) break;
                    due.Fire();
                }
                look?.Invoke();
            }
        }
    }

    /// <summary>Spotify with a device: a command counts when its answer comes, and what it tells is <see cref="Lag"/> seconds
    /// old in its state (the place in it goes on).</summary>
    private sealed class Spotify(ManualClock clock) : HttpMessageHandler
    {
        private sealed record State(double Since, string Uri, double At, double Duration, bool Playing);
        private readonly List<State> _states = [new(double.NegativeInfinity, "spotify:track:own", 0, 200, false)];

        public double Lag { get; set; }
        /// <summary>Seconds until the answer.</summary>
        public Func<string, double> Takes { get; set; } = _ => 0;
        public Func<string, bool> Refuses { get; set; } = _ => false;
        public List<string> Sent { get; } = [];
        /// <summary>When it was asked where the song is.</summary>
        public List<double> Looks { get; } = [];

        private static double Place(State s, double now) => s.Playing ? Math.Min(s.Duration, s.At + now - s.Since) : s.At;
        public double Now => Place(_states[^1], clock.Seconds);
        public bool Plays => _states[^1].Playing;
        public string Uri => _states[^1].Uri;

        public void Is(double? at = null, bool? playing = null, string? uri = null, double? duration = null)
        {
            var (now, last) = (clock.Seconds, _states[^1]);
            _states.Add(new(now, uri ?? last.Uri, at ?? Place(last, now), duration ?? last.Duration, playing ?? last.Playing));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            var command = request.Method == HttpMethod.Put ? path.Split('/')[^1] : null;
            var place = command == "seek" ? double.Parse(query.Split("position_ms=")[1].Split('&')[0], CultureInfo.InvariantCulture) / 1000 : 0;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var what = command == "seek" ? $"seek {place.ToString(CultureInfo.InvariantCulture)}" : command ?? path;
            if (command is not null) Sent.Add(what);
            if (path == "/v1/me/player") Looks.Add(clock.Seconds);
            if (Takes(what) is var takes and > 0) await Task.Delay(TimeSpan.FromSeconds(takes), clock, ct).ConfigureAwait(false);
            if (Refuses(what)) return FakeHttp.Status(HttpStatusCode.NotFound);
            switch (command)
            {
                case "seek": Is(at: place); break;
                case "pause": Is(playing: false); break;
                case "play" when body.Length == 0: Is(playing: true); break;
                case "play":
                    using (var json = System.Text.Json.JsonDocument.Parse(body))
                        Is(json.RootElement.GetProperty("position_ms").GetDouble() / 1000, true, json.RootElement.GetProperty("uris")[0].GetString(), 200);
                    break;
            }
            if (command is not null) return FakeHttp.Status(HttpStatusCode.NoContent);
            if (path == "/v1/me") return FakeHttp.Json("""{"id":"me","display_name":"Listener"}""");
            if (path == "/v1/me/player/devices") return FakeHttp.Json("""{"devices":[{"id":"d1","name":"Speaker","type":"Speaker","is_active":true}]}""");
            var told = _states.Last(s => s.Since <= clock.Seconds - Lag || s == _states[0]);
            return FakeHttp.Json(string.Create(CultureInfo.InvariantCulture,
                $$"""{"is_playing":{{(told.Playing ? "true" : "false")}},"repeat_state":"off","progress_ms":{{(int)(Place(told, clock.Seconds) * 1000)}},"item":{"duration_ms":{{(int)(told.Duration * 1000)}},"uri":"{{told.Uri}}"} }"""));
        }
    }

    private static readonly Track Own = new() { ProviderID = "own", Provider = ProviderId.Spotify, Title = "Own", Artists = [], Duration = 200 };

    private sealed class Rig
    {
        public readonly ManualClock Clock = new();
        public readonly Spotify Spotify;
        public readonly SpotifyConnectEngine Engine;
        public readonly List<PlaybackEvent> Events = [];
        /// <summary>Every place shown since <see cref="Jump"/>, with the seconds since then.</summary>
        public readonly List<(double After, double Place)> Shown = [];
        private double _jumped;

        /// <param name="app">The app's thread. Only the provider knows it: with it set here, the clock's steps would go on
        /// elsewhere (see <see cref="Run"/>).</param>
        public Rig(double at, bool plays = true, SynchronizationContext? app = null)
        {
            Spotify = new Spotify(Clock);
            SynchronizationContext.SetSynchronizationContext(app);
            var provider = new SpotifyProvider(new SpotifyProviderOptions { Store = new Store(), Handler = Spotify });
            SynchronizationContext.SetSynchronizationContext(null);
            provider.RestoreSessionAsync().GetAwaiter().GetResult();
            Engine = provider.Engine;
            Engine.Clock = Clock;
            Engine.OnEvent = e =>
            {
                Events.Add(e);
                if (e is PlaybackEvent.Time t) Note(t.Current);
            };
            Engine.LoadAsync(Own, at, plays, CancellationToken.None).GetAwaiter().GetResult();
            Advance(4);
            Assert.InRange(Engine.CurrentTime, at + (plays ? 3.9 : 0), at + (plays ? 4.1 : 0));
        }

        private void Note(double place) => Shown.Add((Clock.Seconds - _jumped, place));
        public void Advance(double seconds) => Clock.Advance(seconds, () => Note(Engine.CurrentTime));

        public void Jump(double to)
        {
            _jumped = Clock.Seconds;
            Shown.Clear();
            Engine.Seek(to);
            Note(Engine.CurrentTime);
        }

        /// <summary>From the jump on the song went on from there, never elsewhere.</summary>
        public void AssertGoesOnFrom(double place, double off = 0.05, bool plays = true) =>
            Assert.Empty(Shown.Where(s => Math.Abs(s.Place - place - (plays ? s.After : 0)) > off)
                .Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Place:0.00} after {s.After:0.00} s")));

        public bool Has<T>() where T : PlaybackEvent => Events.OfType<T>().Any();
    }

    /// <summary>Without a synchronization context (xunit has one), so that everything a moved clock sets off has happened
    /// when it stands again.</summary>
    private static Task Run(Action test) => Task.Factory.StartNew(test, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    [Fact]
    public Task AnEarlierJumpNeverPullsALaterOneBack() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Takes = what => what == "seek 20" ? 1 : what == "seek 60" ? 0.6 : 0;
        rig.Jump(20);
        rig.Advance(0.2);
        rig.Jump(60);
        rig.Advance(0.7);
        rig.AssertGoesOnFrom(60);
        // Spotify itself got there 1.4 s late: that counts once it tells it.
        rig.Advance(5);
        rig.AssertGoesOnFrom(60, off: 1.45);
        Assert.Equal(rig.Spotify.Now, rig.Engine.CurrentTime, 0.1);
    });

    /// <summary>The first one takes longer than the second: Spotify gets them one after the other all the same.</summary>
    [Fact]
    public Task QuickJumpsReachSpotifyInTheirOrder() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Takes = what => what == "seek 20" ? 1 : 0;
        rig.Jump(20);
        rig.Advance(0.2);
        rig.Jump(60);
        rig.Advance(10);
        Assert.Equal(["seek 20", "seek 60"], rig.Spotify.Sent.Where(s => s.StartsWith("seek", StringComparison.Ordinal)));
        Assert.InRange(rig.Spotify.Now, 60 + 9, 60 + 10.3);
        Assert.Equal(rig.Spotify.Now, rig.Engine.CurrentTime, 0.1);
    });

    [Fact]
    public Task ASlowAnswerDoesNotHoldTheSongBack() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Takes = what => what.StartsWith("seek", StringComparison.Ordinal) ? 0.9 : 0;
        rig.Jump(60);
        // Told at once, not when Spotify answered.
        Assert.Contains(new PlaybackEvent.Time(60, 200), rig.Events);
        // Until the next look, which tells that Spotify went there 0.9 s late.
        rig.Advance(0.95);
        rig.AssertGoesOnFrom(60);
    });

    [Theory]
    [InlineData(20)]
    [InlineData(150)]
    public Task TheOldPlaceAfterASeekIsNotShownAndSpotifyIsAskedAgainSoon(double to) => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Lag = 2.4;
        // The next look is a moment away.
        rig.Advance(1.9);
        rig.Jump(to);
        var jumped = rig.Clock.Seconds;
        rig.Advance(2.8);
        rig.AssertGoesOnFrom(to);
        var looks = rig.Spotify.Looks.Where(l => l > jumped).Select(l => l - jumped).ToList();
        Assert.Equal([0.1, 1.1, 2.1], looks, (a, b) => Math.Abs(a - b) < 0.06);
        // Once it is there, as before.
        rig.Advance(6);
        rig.AssertGoesOnFrom(to);
        Assert.Equal([3.1, 6.1], rig.Spotify.Looks.Where(l => l > jumped).Select(l => l - jumped).Skip(3).Take(2), (a, b) => Math.Abs(a - b) < 0.06);
    });

    [Fact]
    public Task AJumpWhilePausedStaysAndPlaysOnFromThere() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Engine.Pause();
        rig.Advance(1.9);
        rig.Spotify.Lag = 1.5;
        rig.Jump(40);
        rig.Advance(10);
        rig.AssertGoesOnFrom(40, plays: false);
        rig.Spotify.Lag = 0;
        rig.Engine.Play();
        rig.Jump(rig.Engine.CurrentTime);
        rig.Advance(8);
        rig.AssertGoesOnFrom(40);
    });

    /// <summary>Paused, a jump, Play right after it, and the answers to both late: the time between isn't counted.</summary>
    [Fact]
    public Task TheTimeBetweenAJumpAndPlayIsNotCounted() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Engine.Pause();
        rig.Advance(1.9);
        rig.Spotify.Takes = what => what == "seek 40" ? 1.5 : 0;
        rig.Jump(40);
        rig.Advance(1);
        rig.Engine.Play();
        rig.Advance(4.5);
        Assert.All(rig.Shown, s => Assert.InRange(s.Place, 40, 40 + Math.Max(0, s.After - 1) + 0.05));
        Assert.Equal(rig.Spotify.Now, rig.Engine.CurrentTime, 0.1);
    });

    /// <summary>Spotify refused it: shown for as long as an answer may take, then where the song really is.</summary>
    [Fact]
    public Task AJumpSpotifyDoesNotTakeIsGivenUp() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Refuses = what => what.StartsWith("seek", StringComparison.Ordinal);
        rig.Jump(20);
        rig.Advance(2.9);
        rig.AssertGoesOnFrom(20);
        rig.Advance(1.5);
        Assert.Equal(rig.Spotify.Now, rig.Engine.CurrentTime, 0.1);
        Assert.False(rig.Has<PlaybackEvent.Failed>());
    });

    [Fact]
    public Task AFarJumpBackPlaysOn() => Run(() =>
    {
        var rig = new Rig(at: 150);
        rig.Spotify.Lag = 1;
        rig.Jump(10);
        rig.Advance(40);
        rig.AssertGoesOnFrom(10);
        Assert.False(rig.Has<PlaybackEvent.Finished>() || rig.Has<PlaybackEvent.Failed>());
        Assert.Single(rig.Events.OfType<PlaybackEvent.StateChanged>());
    });

    /// <summary>From the first seconds to the last ones: the old place told once more isn't the song starting over.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FromTheStartToTheEndIsNotTheEndYet(bool plays) => Run(() =>
    {
        var rig = new Rig(at: 0, plays);
        rig.Advance(1.9);
        rig.Spotify.Lag = 1.5;
        rig.Jump(198 - (plays ? 8 : 0));
        rig.Advance(2.5);
        Assert.False(rig.Has<PlaybackEvent.Finished>());
        rig.AssertGoesOnFrom(plays ? 190 : 198, plays: plays);
        if (!plays) return;
        // It does end.
        rig.Advance(7.4);
        rig.Spotify.Is(at: 0, playing: false);
        rig.Advance(3);
        Assert.True(rig.Has<PlaybackEvent.Finished>());
    });

    /// <summary>Spotify takes longer than its answers lag, or refuses: the song isn't over because it still plays its first
    /// seconds.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task ASlowOrRefusedJumpToTheEndDoesNotEndTheSong(bool plays, bool refused) => Run(() =>
    {
        var rig = new Rig(at: 0, plays);
        rig.Spotify.Takes = what => what.StartsWith("seek", StringComparison.Ordinal) ? 5 : 0;
        rig.Spotify.Refuses = what => refused && what.StartsWith("seek", StringComparison.Ordinal);
        rig.Jump(188);
        rig.Advance(9);
        Assert.False(rig.Has<PlaybackEvent.Finished>());
        Assert.Equal(rig.Spotify.Now, rig.Engine.CurrentTime, 0.1);
        Assert.Equal(plays, rig.Spotify.Plays);
    });

    /// <summary>Those overtaken while they waited don't hold the last one up.</summary>
    [Fact]
    public Task OnlyTheLastOfTheWaitingJumpsGoesOut() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Takes = what => what.StartsWith("seek", StringComparison.Ordinal) ? 1 : 0;
        for (var place = 10; place < 80; place += 10)
        {
            rig.Jump(place);
            rig.Advance(0.1);
        }
        rig.Jump(80);
        rig.Advance(12);
        rig.AssertGoesOnFrom(80, off: 1.5);
        Assert.Equal(["seek 10", "seek 80"], rig.Spotify.Sent.Where(s => s.StartsWith("seek", StringComparison.Ordinal)));
    });

    /// <summary>Else Spotify's own next song would be heard until the look that was planned.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TheEndRightAfterAJumpIsSeenAtOnce(bool plays) => Run(() =>
    {
        var rig = new Rig(at: 100, plays);
        // Just looked.
        rig.Advance(2.1);
        rig.Jump(198);
        if (!plays)
        {
            rig.Advance(3.1);
            rig.Engine.Play();
        }
        rig.Advance(2);
        Assert.False(rig.Has<PlaybackEvent.Finished>());
        rig.Spotify.Is(at: 0, uri: "spotify:track:other", duration: 90);
        rig.Advance(0.4);
        Assert.True(rig.Has<PlaybackEvent.Finished>());
        Assert.False(rig.Spotify.Plays);
    });

    /// <summary>A paused song moved to its very end rests there, also when Spotify lets go of it. Nor is Spotify asked all the
    /// time meanwhile.</summary>
    [Fact]
    public Task APausedSongMovedToItsEndRests() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Engine.Pause();
        rig.Jump(200);
        rig.Advance(4);
        var looks = rig.Spotify.Looks.Count;
        rig.Advance(30);
        Assert.InRange(rig.Spotify.Looks.Count - looks, 9, 11);
        rig.AssertGoesOnFrom(200, plays: false);
        rig.Spotify.Is(at: 0, uri: "spotify:track:other", duration: 90);
        rig.Advance(4);
        Assert.False(rig.Has<PlaybackEvent.Finished>());
        Assert.Equal(new PlaybackEvent.StateChanged(PlaybackState.Paused), rig.Events.Last(e => e is PlaybackEvent.StateChanged));
    });

    /// <summary>Spotify was in its own next song already: that one goes quiet, and the queue goes on.</summary>
    [Fact]
    public Task AJumpBackThatComesTooLateIsTheEnd() => Run(() =>
    {
        var rig = new Rig(at: 195.5);
        rig.Spotify.Takes = what => what.StartsWith("seek", StringComparison.Ordinal) ? 2 : 0;
        rig.Jump(10);
        rig.Advance(0.5);
        rig.Spotify.Is(at: 0, uri: "spotify:track:other", duration: 90);
        rig.Advance(1.1);
        Assert.True(rig.Has<PlaybackEvent.Finished>());
        Assert.False(rig.Spotify.Plays);
    });

    /// <summary>On its way for long (Spotify may tell us to wait): it doesn't move the song after it.</summary>
    [Fact]
    public Task AJumpStillOnItsWayDoesNotReachTheNextSong() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Takes = what => what == "seek 60" ? 5 : 0;
        rig.Jump(60);
        rig.Advance(1);
        rig.Engine.LoadAsync(Own with { ProviderID = "new" }, 0, true, CancellationToken.None).GetAwaiter().GetResult();
        rig.Jump(30);
        // The one before it is called off on another thread, whatever this clock says.
        Assert.True(SpinWait.SpinUntil(() => rig.Spotify.Now == 30, TimeSpan.FromSeconds(10)));
        rig.Advance(8);
        Assert.Equal(38, rig.Spotify.Now, 0.1);
        rig.AssertGoesOnFrom(30);
    });

    /// <summary>Asked again soon after a jump, but not counted as lost sooner.</summary>
    [Fact]
    public Task AShortOutageAfterAJumpIsNotTheEndOfIt() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Refuses = what => what == "/v1/me/player";
        rig.Jump(20);
        rig.Advance(8);
        rig.Spotify.Refuses = _ => false;
        rig.Advance(4);
        Assert.False(rig.Has<PlaybackEvent.Failed>());
        rig.AssertGoesOnFrom(20);
    });

    /// <summary>The answer to a jump in a song that was left belongs to nobody.</summary>
    [Fact]
    public Task ALateAnswerDoesNotMoveTheNextSong() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Takes = what => what == "seek 60" ? 1 : 0;
        rig.Jump(60);
        rig.Jump(80);
        rig.Engine.LoadAsync(Own with { ProviderID = "new" }, 0, true, CancellationToken.None).GetAwaiter().GetResult();
        rig.Events.Clear();
        rig.Advance(0.9);
        Assert.InRange(rig.Engine.CurrentTime, 0.8, 1);
        rig.Advance(0.3);
        Assert.InRange(rig.Engine.CurrentTime, 1.1, 1.3);
        Assert.All(rig.Events.OfType<PlaybackEvent.Time>(), t => Assert.InRange(t.Current, 0, 1.3));
        // The one still waiting doesn't go out to the new song.
        Assert.DoesNotContain("seek 80", rig.Spotify.Sent);
    });

    /// <summary>A jump while our song starts again after another one was picked in Spotify.</summary>
    [Fact]
    public Task AJumpWhileOurSongStartsAgainCounts() => Run(() =>
    {
        var rig = new Rig(at: 100);
        rig.Spotify.Is(at: 3, uri: "spotify:track:other", duration: 90);
        rig.Advance(4);
        Assert.Equal(new PlaybackEvent.StateChanged(PlaybackState.Paused), rig.Events.Last(e => e is PlaybackEvent.StateChanged));
        rig.Spotify.Takes = what => what == "play" ? 1 : 0;
        rig.Spotify.Lag = 1.9;
        rig.Engine.Play();
        rig.Advance(0.5);
        rig.Jump(30);
        rig.Advance(0.5);
        rig.Jump(30);
        rig.Advance(9);
        rig.AssertGoesOnFrom(30, off: 0.1);
        Assert.Equal("spotify:track:own", rig.Spotify.Uri);
    });

    /// <summary>The app's thread was busy while a time was told: when it gets to it, it tells the place of then.</summary>
    [Fact]
    public Task ATimeDeliveredLateIsNotTheOldPlace() => Run(() =>
    {
        var app = new Waiting();
        var rig = new Rig(at: 100, app: app);
        app.Deliver();
        rig.Advance(0.6);
        Assert.NotEmpty(app.Posts);
        app.On(() => rig.Jump(20));
        app.Deliver();
        rig.AssertGoesOnFrom(20);
    });

    private sealed class Waiting : SynchronizationContext
    {
        public readonly Queue<Action> Posts = new();
        public override void Post(SendOrPostCallback d, object? state) => Posts.Enqueue(() => d(state));
        public void On(Action what)
        {
            SetSynchronizationContext(this);
            try { what(); }
            finally { SetSynchronizationContext(null); }
        }
        public void Deliver() => On(() => { while (Posts.TryDequeue(out var post)) post(); });
    }
}
