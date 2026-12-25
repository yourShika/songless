using System.Diagnostics;
using OpenMusic.Core;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace OpenMusic.App.Services;

/// <summary>
/// After a Flow transition the new song goes back from the tempo it came in at to its own. Written on the player that
/// sounds, the new rate makes MediaPlayer build its audio graph anew: silence, measured at what goes to Windows 0.02 to 0.07 s
/// from a file, 0.1 to 0.5 s from a stream and 2 s from a slow one. So the song is opened once more on the player the last
/// song left, at its own tempo, silent and a little ahead; its sound is held back so that the two are at the same place at a
/// moment soon to come (<see cref="JoinAsync"/>), and there the sound moves over within a few hundredths of a second. A song
/// that came in at its own tempo but far behind its player's position (<see cref="FlowDelay"/>) goes over in the same way.
/// When that can't be done (a stream that doesn't open, the end too near), the song keeps the tempo it came in at
/// (<see cref="KeepTempo"/>): never the single step while it is heard. Only a song far from its own tempo, as the listener may
/// have set it for the transition, takes that step then (<see cref="TempoPatience.IsFar"/>).
/// </summary>
public sealed partial class MediaPlaybackEngine
{
    private sealed class TempoReturn
    {
        public CancellationTokenSource Cancel { get; } = new();
        public MediaPlaybackItem? Item { get; set; }
        public MediaSource? Source { get; set; }
        /// <summary>The sound is moving over: both volumes belong to it.</summary>
        public bool Swapping { get; set; }
        /// <summary>How long before its start the second player is sent to its place (s).</summary>
        public double Notice { get; set; } = 0.8;
    }

    private TempoReturn? _tempoReturn;

    /// <summary>The time the two players drift towards each other before they meet (s).</summary>
    private const double TempoMeet = 1.2;
    /// <summary>The longest wait for it; started further apart, the second player starts again.</summary>
    private const double LongestMeet = 4;
    private const double TempoSwap = 0.08;
    /// <summary>Far from its own tempo it moves over faster: the two part again by up to 0.4 s in a second.</summary>
    private const double FarSwap = 0.05;
    /// <summary>So much later (s) nothing more is tried for such a song.</summary>
    private const double FarTries = 6;
    /// <summary>The second player's sound is held back by about as much at the end (s), and by this at most: what is held back
    /// is lost when the song is moved.</summary>
    private const double TempoHeld = 0.15, MostHeld = 0.5;
    /// <summary>How long the second player takes from Play to sound, right after it was sent to its place: longer than a
    /// player that waited there (<see cref="_startLatency"/>), a stream only loads then. Learned from each start (s).</summary>
    private static double _returnLatency = 0.12;
    /// <summary>With less than this left (s) no second start is made: the next song needs the other player.</summary>
    private const double TempoLeaves = 40;

    /// <summary>How long until the song is left: at its end, or where the next transition begins (s by the clock).</summary>
    private double LeftToPlay()
    {
        if (Duration is not { } length) return double.PositiveInfinity;
        var end = EndOf(length);
        if (_flowPlan is { } plan && plan.OutStart < end) end = plan.OutStart;
        return (end - Heard(_active)) / Active.PlaybackSession.PlaybackRate;
    }

    /// <summary>The song whose way back is tried again soon: the soft Next's next song leaves it the other player.</summary>
    private MediaPlaybackItem? _returnsLater;

    /// <summary>Self-test: how the last return went.</summary>
    internal string TempoReturnResult { get; private set; } = "none";

    /// <summary>Self-test: both players.</summary>
    internal IReadOnlyList<MediaPlayer> Players => _players;

    /// <param name="retry">How often it was tried again already.</param>
    private async void ReturnToOwnTempo(Track track, int retry = 0)
    {
        CancelTempoReturn(apply: false);
        var slot = 1 - _active;
        var (old, fresh) = (Active, Other);
        var item = _item;
        var isFar = TempoPatience.IsFar(old.PlaybackSession.PlaybackRate, RateOf(track));
        var since = Stopwatch.StartNew();
        if (_streams[_active] is not { } playing || playing.TrackId != track.Id || _standby is not null
            || LeftToPlay() < 15)
        {
            KeepTempo(track, "no time or no stream for a second player", retry, tryAgain: false);
            return;
        }
        // (a return called off just now lets it fall, up to 1 % a second: the second player would miss it each time)
        FlowHost.Control(_active).StopDelayFall();
        var run = _tempoReturn = new TempoReturn();
        var token = run.Cancel.Token;
        bool Current() => ReferenceEquals(_tempoReturn, run) && !token.IsCancellationRequested && ReferenceEquals(_item, item) && _opened && _wantsToPlay;
        try
        {
            var source = await CreateSourceAsync(playing.Stream, token);
            if (!Current())
            {
                source.Dispose();
                return;
            }
            run.Source = source;
#if DEBUG
            if (TestNoWayBack) throw new InvalidOperationException("self-test");
#endif
            run.Item = new MediaPlaybackItem(source);
            _loudness[slot] = _loudness[_active];
            _streams[slot] = playing;
            fresh.Volume = 0;
            await OpenAsync(fresh, run.Item, token).WaitAsync(TimeSpan.FromSeconds(isFar ? TempoPatience.FarOpening : 8), token);
            if (!Current()) return;
            FlowHost.Control(slot).Clear();
            ApplyTempo(slot, track);
            var same = Math.Abs(old.PlaybackSession.PlaybackRate - RateOf(track)) < 0.0005;
            var holds = FlowHost.EffectsAvailable;
            var latency = holds ? _returnLatency : _startLatency;
            for (var attempt = 1; attempt <= 5; attempt++)
            {
                if (attempt > 1 && isFar && since.Elapsed.TotalSeconds > FarTries)
                {
                    Fail("it took too long");
                    return;
                }
                if (attempt > 1 && LeftToPlay() < TempoLeaves)
                {
                    Fail("the next song needs the player");
                    return;
                }
                var off = holds
                    ? await JoinAsync(run, old, () => Sounding(1 - slot), fresh, slot, latency, Current, token)
                    : await MeetAsync(run, old, () => Sounding(1 - slot), fresh, RateOf(track), latency, attempt == 5, Current, token);
                if (!Current()) return;
                if (off.Met is { } met)
                {
                    await SwapAsync(run, slot, track, isFar ? FarSwap : TempoSwap, Current, token);
                    if (!ReferenceEquals(_tempoReturn, run)) return;
                    _tempoReturn = null;
                    TempoReturnResult = FormattableString.Invariant($"without a gap, {met * 1000:+0.0;-0.0} ms apart, try {attempt}");
                    Log.Info($"flow: {(same ? "over to a player on time" : "back to the song's own tempo")} {TempoReturnResult}");
                    if (holds)
                    {
                        _returnLatency = Math.Clamp(latency + 0.7 * off.Late, 0, 2.5);
                        FlowHost.Control(_active).LetDelayFall();
                    }
                    WatchSoundAfterFlow(_active);
                    CheckPace(_active, track);
                    return;
                }
                Log.Info(FormattableString.Invariant($"flow: the second player wasn't there in time, try {attempt}: {off.Late * 1000:+0;-0} ms off, counted on {latency * 1000:F0} ms, {run.Notice:F1} s ahead ({off.Why})"));
                latency = Math.Clamp(latency + off.Late, 0, 2.5);
                fresh.Pause();
            }
            _returnLatency = latency;
            Fail("the second player never met the first");
        }
        catch (OperationCanceledException)
        {
            // Paused, moved or another song: whoever called it off looked after the tempo.
        }
        catch (Exception e)
        {
            Fail(e.GetType().Name);
        }

        void Fail(string why)
        {
            if (!ReferenceEquals(_tempoReturn, run)) return;
            CancelTempoReturn(apply: false);
            KeepTempo(track, why, retry);
        }
    }

    /// <summary>No second player took the song over. One far from its own tempo takes it here and now: a moment's gap is heard
    /// less than a song that runs wrong. Any other keeps the tempo it came in at (<see cref="_keptBend"/>) until a
    /// pause, a seek or the next song hides the change, and the way back is tried again while there is time for it: a step
    /// on the player that sounds would be silent.</summary>
    /// <param name="retry">How often it was tried again already.</param>
    private void KeepTempo(Track track, string why, int retry, bool tryAgain = true)
    {
        var slot = _active;
        var control = FlowHost.Control(slot);
        var bent = Active.PlaybackSession.PlaybackRate;
        if (TempoPatience.IsFar(bent, RateOf(track)))
        {
            if (control.Delay > 0)
            {
                // (what is held back would be lost, and as much silence come instead, see CancelTempoReturn)
                var here = Heard(slot);
                control.Clear();
                Active.PlaybackSession.Position = TimeSpan.FromSeconds(here);
            }
            ApplyTempo(slot, track);
            WatchSoundAfterFlow(slot);
            CheckPace(slot, track);
            TempoReturnResult = FormattableString.Invariant($"at once, from ×{bent:F4} ({why})");
            Log.Info($"flow: back to the song's own tempo {TempoReturnResult}");
            return;
        }
        WatchSoundAfterFlow(slot);
        CheckPace(slot, track);
        if (bent == RateOf(track))
        {
            // Only its sound lies behind: it catches up by itself.
            TempoReturnResult = $"kept, its sound catches up ({why})";
            Log.Info($"flow: {TempoReturnResult}");
            control.LetDelayFall();
            return;
        }
        var kept = (slot, track.Id, bent);
        _keptBend = kept;
        PitchHost.Set(slot, AdjustmentOf(track).Tempo);
        var again = tryAgain ? TempoPatience.Again(retry + 1, LeftToPlay()) : null;
        TempoReturnResult = FormattableString.Invariant($"not yet, kept at ×{bent:F4} ({why})");
        Log.Info($"flow: back to the song's own tempo {TempoReturnResult}{(again is { } s ? FormattableString.Invariant($", again in {s} s") : "")}");
        if (again is { } wait) _ = Later(wait);
        else control.LetDelayFall();

        async Task Later(double seconds)
        {
            // (its sound stays as far behind as it is until then: one that catches up can't be met)
            control.StopDelayFall();
            var item = _returnsLater = _item;
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            if (ReferenceEquals(_returnsLater, item)) _returnsLater = null;
            if (_keptBend != kept || !ReferenceEquals(_item, item) || !_opened || !_wantsToPlay || InTime) return;
            if (_flowRun is null && _fade is null && _standbyFor is null) ReturnToOwnTempo(track, retry + 1);
            else control.LetDelayFall();
        }
    }

    /// <summary>Starts <paramref name="fresh"/> so that it meets <paramref name="old"/> soon, and waits for that.
    /// <c>Met</c>: how far apart they are now (s). Null: they won't meet, and the start was <c>Late</c> by so much.</summary>
    private static async Task<(double? Met, double Late, string Why)> MeetAsync(TempoReturn run, MediaPlayer old, Func<double> oldAt, MediaPlayer fresh, double own, double latency, bool last, Func<bool> current, CancellationToken ct)
    {
        double Old() => oldAt();
        var bent = old.PlaybackSession.PlaybackRate;
        // How much the second player gains on the first each second.
        var drift = own - bent;
        var from = Old() + run.Notice * bent;
        // When the first one is here, the second is told to play.
        var start = from + drift * TempoMeet - latency * bent;
        // (The first one's place is where it sounds, behind its position while it is bent; so is the second's at a tempo of
        // its own.)
        var behind = FlowTempo.Behind(own);
        await SeekAsync(fresh, from + behind, ct);
        if (!current()) return (null, 0, "called off");
        var wait = (start - Old()) / bent;
        if (wait < 0)
        {
            run.Notice = Math.Min(6, run.Notice - wait + 0.3);
            return (null, 0, "it took long to get to its place");
        }
        var clock = Stopwatch.StartNew();
        if (wait > 0.03) await Task.Delay(TimeSpan.FromSeconds(wait - 0.02), ct);
        // The last moments on a worker: Task.Delay is only as fine as the system timer.
        await Task.Run(() =>
        {
            while (clock.Elapsed.TotalSeconds < wait && !ct.IsCancellationRequested) Thread.SpinWait(200);
            if (!ct.IsCancellationRequested) fresh.Play();
        }, ct);
        clock.Restart();
        // Its position means nothing until it plays.
        while (clock.Elapsed.TotalSeconds < 0.35 || fresh.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
        {
            if (!current() || clock.Elapsed.TotalSeconds > 3) return (null, 0, "it didn't play");
            await Task.Delay(10, ct);
        }
        double Fresh() => fresh.PlaybackSession.Position.TotalSeconds - behind;
        double Apart() => Fresh() - Old();
        var at = Old();
        var expected = from + own * ((at - start) / bent - latency);
        var late = (expected - Fresh()) / own;
        var apart = Apart();
        // Near enough for the ear, or on the way there.
        const double Near = 0.004;
        var meets = -apart / drift;
        if (Math.Abs(apart) > Near && meets is < 0 or > LongestMeet) return last && Math.Abs(apart) < 0.02 ? (apart, late, "") : (null, late, "they would meet too late");
        var before = apart;
        var limit = clock.Elapsed.TotalSeconds + LongestMeet + 0.5;
        while (Math.Abs(apart) > Near && Math.Sign(apart) == Math.Sign(before))
        {
            if (!current() || clock.Elapsed.TotalSeconds > limit) return (null, late, "they didn't meet");
            await Task.Delay(8, ct);
            apart = Apart();
        }
        return (apart, late, "");
    }

    /// <summary>Starts <paramref name="fresh"/> a little ahead and holds its sound back by exactly so much that both are at the
    /// same place where the sound moves over: nothing depends on how fast the player starts, or on how slowly the two drift
    /// together (17 ms a second for a song 1.7 % off, so that a start 70 ms late was a miss). <c>Met</c>: how far apart they
    /// are there (s). Null: started <c>Late</c> by too much (or too early), or not at all.</summary>
    private static async Task<(double? Met, double Late, string Why)> JoinAsync(TempoReturn run, MediaPlayer old, Func<double> oldAt, MediaPlayer fresh, int slot, double latency, Func<bool> current, CancellationToken ct)
    {
        var (bent, own) = (old.PlaybackSession.PlaybackRate, fresh.PlaybackSession.PlaybackRate);
        // How much the second player gains on the first each second.
        var drift = own - bent;
        var control = FlowHost.Control(slot);
        var behind = FlowTempo.Behind(own);
        // They are at one place in the middle of the move, and that far apart when it begins: at tempos far apart that counts.
        var isFar = TempoPatience.IsFar(bent, own);
        var swap = isFar ? FarSwap : TempoSwap;
        var begins = isFar ? -drift * swap / 2 : 0;
        // It is measured for a moment, and what its effect does then is heard only when its player gets there.
        const double Look = 0.6, Settle = 0.2;
        const int Rounds = 3;
        var ahead = TempoHeld - drift * (Look + FlowHost.Control(1 - slot).Ahead(old.PlaybackSession.Position.TotalSeconds) + Settle);
        var from = oldAt() + (run.Notice + latency) * bent + ahead;
        control.HoldBack(TempoHeld);
        await SeekAsync(fresh, from + behind, ct);
        if (!current()) return (null, 0, "called off");
        var wait = (from - ahead - oldAt()) / bent - latency;
        if (wait < 0)
        {
            // Getting to its place took longer than that (a slow stream): more time for it.
            run.Notice = Math.Min(6, run.Notice - wait + 0.3);
            return (null, 0, "it took long to get to its place");
        }
        await Task.Delay(TimeSpan.FromSeconds(wait), ct);
        if (!current()) return (null, 0, "called off");
        fresh.Play();
        var clock = Stopwatch.StartNew();
        var late = 0.0;
        for (var round = 1; ; round++)
        {
            // Read on a worker: with a busy window thread there would be few readings, each of them late.
            var readings = await Task.Run(ReadAsync, ct);
            if (!current()) return (null, 0, "called off");
            if (readings.Count == 0) return (null, 0, "it didn't play");
            var meet = clock.Elapsed.TotalSeconds + control.Ahead(fresh.PlaybackSession.Position.TotalSeconds) / own + Settle;
            var lead = FlowTempo.LeadAt(meet, readings, drift);
            if (lead is < 0 or > MostHeld) return (null, (TempoHeld - lead) / bent, lead < 0 ? "it started late" : "it started early");
            if (round == 1) late = (TempoHeld - lead) / bent;
            control.HoldBack(lead);
            var apart = await Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, meet - swap / 2 - clock.Elapsed.TotalSeconds)), ct);
                var at = fresh.PlaybackSession.Position.TotalSeconds;
                return at - behind - control.DelayAt(at) - oldAt() - begins;
            }, ct);
            if (Math.Abs(apart) < 0.012 + (isFar ? 0 : Math.Abs(drift) * swap)) return (apart, late, "");
            // One of them was held up meanwhile (a busy PC): measured again.
            if (round == Rounds) return (null, 0, FormattableString.Invariant($"{apart * 1000:+0;-0} ms apart where they should have met"));
        }

        // How far ahead it is, again and again until it has played for a moment. None: it doesn't play.
        async Task<List<(double At, double Ahead)>> ReadAsync()
        {
            var readings = new List<(double At, double Ahead)>();
            double? playing = null;
            var limit = clock.Elapsed.TotalSeconds + 5;
            // Its position means nothing until it plays, and a stream may have to load first.
            while (playing is not { } since || clock.Elapsed.TotalSeconds - since < Look - 0.1 || readings.Count < 12)
            {
                if (clock.Elapsed.TotalSeconds > limit) return [];
                await Task.Delay(10, ct);
                if (fresh.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
                {
                    playing = null;
                    readings.Clear();
                    continue;
                }
                playing ??= clock.Elapsed.TotalSeconds;
                if (clock.Elapsed.TotalSeconds - playing > 0.25)
                    readings.Add((clock.Elapsed.TotalSeconds, fresh.PlaybackSession.Position.TotalSeconds - behind - oldAt()));
            }
            return readings;
        }
    }

    /// <summary>The sound moves from the player at the bent tempo to the one at the song's own, which is the current one
    /// from then on.</summary>
    private async Task SwapAsync(TempoReturn run, int slot, Track track, double seconds, Func<bool> current, CancellationToken ct)
    {
        var oldSlot = _active;
        var clock = Stopwatch.StartNew();
        run.Swapping = true;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            var p = clock.Elapsed.TotalSeconds / seconds;
            // The same sound on both: between a straight line (exactly alike) and equal power (not alike at all).
            _players[slot].Volume = Level(slot, Math.Pow(p, 0.8));
            _players[oldSlot].Volume = Level(oldSlot, Math.Pow(1 - p, 0.8));
            await Task.Delay(8, ct);
            if (!current()) return;
        }
        var (old, oldSource) = (_players[oldSlot], _source);
        _active = slot;
        _item = run.Item;
        _source = run.Source;
        (run.Item, run.Source) = (null, null);
        Active.Volume = Level(_active);
        CurrentTime = Heard(_active);
        old.Volume = 0;
        old.Pause();
        old.Source = null;
        FlowHost.Control(oldSlot).Clear();
        ApplyTempo(oldSlot, null);
        if (oldSource is not null) Dispose(oldSource);
        if (Style.SkipSilence && _silence is null && Silence is { } analyzer) _ = LateSilence(analyzer, track, _item);
    }

    /// <summary>The second player is given up. <paramref name="apply"/>: the song takes its own tempo at once (a pause or a
    /// seek hides the step).</summary>
    private void CancelTempoReturn(bool apply)
    {
        if (_tempoReturn is not { } run) return;
        _tempoReturn = null;
        run.Cancel.Cancel();
        if (run.Item is { } item && ReferenceEquals(Other.Source, item))
        {
            Other.Pause();
            Other.Source = null;
        }
        Other.Volume = 0;
        if (run.Source is { } source) Dispose(source);
        if (!_opened) return;
        Active.Volume = Level(_active);
        if (apply && FlowHost.Control(_active).Delay > 0)
        {
            // The new rate builds the audio graph anew, and what the effect held back is gone with it: the song would come
            // back after that much silence (up to 2 s). So it goes on from where it is heard, with nothing held back.
            var here = Heard(_active);
            FlowHost.Control(_active).Clear();
            Active.PlaybackSession.Position = TimeSpan.FromSeconds(here);
        }
        if (apply) ApplyTempo(_active, _track);
        FlowHost.Control(_active).LetDelayFall();
    }
}
