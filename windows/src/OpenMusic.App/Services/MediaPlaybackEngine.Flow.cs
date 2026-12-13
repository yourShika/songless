using System.Diagnostics;
using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace OpenMusic.App.Services;

/// <summary>
/// Flow (port of the iPhone's AVPlaybackEngine "MARK: Flow"): the next song blends into this one like a mix. Both songs
/// are measured (<see cref="Core.FlowAnalyzer"/>), the next one opens on the other player 75 s before the end, the
/// planner says where (<see cref="FlowPlanner"/>), and the next song starts so that it reaches the planned beat exactly
/// when this one reaches its own, at a bent rate (at most 8 %). AVPlayer can start at a moment of the device clock;
/// MediaPlayer can't, so the next song starts up to 2 s early, silent, from that much earlier in it, timed against this
/// song's position (the delay from Play to sound is learned from each start). Its rate is set before it starts and not
/// touched while it's heard: MediaPlayer holds a song up for 0.1 to 0.2 s at every rate change (measured, with and
/// without the effect), so there is no steering, and the tempo goes back to the song's own when the transition is over, on
/// the other player (<see cref="ReturnToOwnTempo"/>), instead of over 16 beats. <see cref="FlowPlan.Fx"/> drives both volumes and both players'
/// effects (<see cref="FlowHost"/>) 60 times a second. For 20 s after, the new song's sound is watched (the iPhone's
/// watchSoundAfterFlow).
/// </summary>
public sealed partial class MediaPlaybackEngine
{
    private readonly DispatcherQueueTimer _flowTimer;

    /// <summary>Measures songs for Flow (set by AppServices).</summary>
    public FlowAnalyzer? FlowAnalyzer { get; set; }

    /// <summary>The transition from one song into the next (null: none, the crossfade setting as before).</summary>
    public Func<string, string?, TransitionChoice?>? Transition { get; set; }

    /// <summary>Whether any song may get a Flow transition now (songs are then measured).</summary>
    public Func<bool>? FlowWanted { get; set; }

    /// <summary>Whether the song has a transition of its own (one picked for it plays even within an album).</summary>
    public Func<string, string?, bool>? HasOwnTransition { get; set; }

    /// <summary>Flow is on for the playlist (or album) that plays: its songs blend even where Gapless Albums would keep
    /// two songs of one album together.</summary>
    public Func<bool>? FlowOnForContext { get; set; }

    /// <summary>The id transitions are kept under: the song as listed (a stand-in plays under its original's id), as the
    /// iPhone's flowID.</summary>
    public static string FlowId(Track track) => track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;

    /// <summary>The transition planned for the current and the next song (made again on every tick until it starts, so
    /// it follows what is measured, a seek and the songs), the pair it is for, and whether the next song's beat is known
    /// (or known not to be measurable), so it may start.</summary>
    private FlowPlan? _flowPlan;
    private string? _flowPlanFor;
    private bool _flowPlanReady;
    /// <summary>A planned start that was missed (a seek past it, a start that came too late): the transition starts no
    /// sooner than this, on a later bar or as a short fade.</summary>
    private double? _flowEarliest;
    /// <summary>Starts of this pair called off for timing (the next song started late, or not playing at the beat):
    /// after two, the transition is a plain fade.</summary>
    private int _flowRetries;
    /// <summary>When the next song may be opened again after it failed to open.</summary>
    private DateTime _standbyRetryAt;
    private static readonly TimeSpan StandbyRetry = TimeSpan.FromSeconds(10);
    /// <summary>The pair whose transition failed to start (it isn't tried again).</summary>
    private string? _flowFailedFor;
    /// <summary>The transition starting (the next song running up silently) or running.</summary>
    private FlowRun? _flowRun;
    private CancellationTokenSource? _soundWatch;
    /// <summary>How long MediaPlayer takes from Play to sound, learned from each start (seconds).</summary>
    private static double _startLatency = 0.05;

    /// <summary>The learned delay from Play to sound (the transition editor's preview starts by it too).</summary>
    internal static double StartLatency => _startLatency;

    /// <summary>How long the next song may run silently before the transition to line its beat up.</summary>
    private const double MaxRunUp = 2.0;

    /// <summary>How far the next song may be off its beat at the start (seconds of the last song's time) before the
    /// start is called off for a later bar: past this the two beats are heard apart.</summary>
    private const double MaxOffBeat = 0.15;

    /// <summary>How long a plain fade waits for the next song to move (at most half the fade) before it is called off.</summary>
    private const double MaxFadeWait = 2.0;

    private sealed class FlowRun(FlowPlan plan, MediaPlayer a, MediaPlayer b, int slotA, int slotB, Standby standby, Track from)
    {
        public FlowPlan Plan { get; } = plan;
        public MediaPlayer A { get; } = a;
        public MediaPlayer B { get; } = b;
        public int SlotA { get; } = slotA;
        public int SlotB { get; } = slotB;
        public Standby Standby { get; } = standby;
        public Track From { get; } = from;
        /// <summary>A's own tempo: its time runs this much faster than the clock.</summary>
        public double RateA { get; init; } = 1;
        public CancellationTokenSource Cancel { get; } = new();
        /// <summary>Where B was started.</summary>
        public double StartedAt { get; set; }
        /// <summary>A plain fade waits for B's first sound: how long that took (s of A's time).</summary>
        public double Waited { get; set; }
        public MediaSource? OutgoingSource { get; set; }
        /// <summary>B was started (silently, before the transition).</summary>
        public bool Started { get; set; }
        /// <summary>The transition began: B is the current song.</summary>
        public bool Begun { get; set; }
        public Stopwatch Clock { get; } = new();
        /// <summary>The phase error (A's time, s; positive: B behind), smoothed.</summary>
        public double? Error { get; set; }
        public double? FirstError { get; set; }
        public double? ErrorAtStart { get; set; }
        public double MaxHeardError { get; set; }
        public int HeardSamples { get; set; }
        public double HeardSum { get; set; }
        public double LastLog { get; set; } = double.NegativeInfinity;
        /// <summary>A stopped sounding (its state, s of A's clock without moving).</summary>
        public double LastA { get; set; } = -1;
        public double AStillSince { get; set; }
        /// <summary>B was started on time (its first reading may teach the start delay; a late one can't).</summary>
        public bool OnTime { get; set; }
    }

    /// <summary>Settings were saved (any of them: the volume, a sync, a transition). Plans are made again on every tick,
    /// so a changed transition needs nothing here; Flow turned off calls off a start still waiting for its moment. (It
    /// used to call off every start, so a volume change in the run-up cost the transition its beat.)</summary>
    public void InvalidateFlowPlan()
    {
        _flowFailedFor = null;
        if (_flowRun is { Started: false } && FlowWanted?.Invoke() != true) CancelFlowStart();
    }

    /// <summary>The transition from <paramref name="current"/> into <paramref name="next"/>, when Flow is wanted and
    /// one applies. Songs of one album run on gapless (when that setting is on) unless the song was given its own or
    /// Flow is on for the playlist (or album) itself.</summary>
    private TransitionChoice? FlowTransition(Track current, Track next)
    {
        var (a, b) = (FlowId(current), FlowId(next));
        if (FlowWanted?.Invoke() != true || Transition?.Invoke(a, b) is not { } choice) return null;
        if (Style.GaplessAlbums && current.Album?.Id is { } album && album == next.Album?.Id && current.Provider == next.Provider
            && HasOwnTransition?.Invoke(a, b) != true && FlowOnForContext?.Invoke() != true)
            return null;
        return choice;
    }

    /// <summary>Measures the song for Flow in the background (once; cached by the analyzer), when Flow is wanted.</summary>
    private void MeasureForFlow(Track track)
    {
        if (FlowAnalyzer is not { } analyzer || FlowWanted?.Invoke() != true) return;
        if (analyzer.Cached(track) is not null || analyzer.IsMeasuring(track)) return;
        _ = MeasureAsync(analyzer, track);
    }

    private static async Task MeasureAsync(FlowAnalyzer analyzer, Track track) =>
        // The next tick plans with it (plans are made on every tick).
        await analyzer.InfoAsync(track);

    /// <summary>Each tick while a transition applies: both songs measured (the next one as soon as it is known), the plan
    /// made again (so the mark on the progress bar shows as soon as the transition's place is known and follows the
    /// plan), the next song opened in time, and the start set off when the planned beat is near. A start that was
    /// missed moves to a later bar, or becomes a short fade over what is left.</summary>
    private void FlowTick(Track current, Track next, TransitionChoice choice, double duration, double remaining)
    {
        if (_flowRun is not null) return;
        var pair = FlowSettings.PairKey(current.Id, next.Id);
        if (_flowFailedFor == pair)
        {
            FlowMarker.Clear();
            return;
        }
        if (_flowPlanFor != pair)
        {
            (_flowPlanFor, _flowPlan, _flowPlanReady, _flowEarliest, _flowRetries) = (pair, null, false, null, 0);
        }
        MeasureForFlow(current);
        MeasureForFlow(next);
        var now = CurrentTime;
        var aEnd = duration;
        var rate = RateOf(current);
        var made = MakeFlowPlan(current, next, choice, aEnd, now);
        if (made is { Plan: var missed } && missed.OutStart - now <= -0.25)
        {
            // Missed (a seek past it, the next song measured or opened too late, a start that came too late): a later
            // bar from here, or a short fade over what is left, never a mark the song has already passed. A miss because
            // the next song wasn't open and ready goes straight to the fade at the end (a later bar would likely be
            // missed the same way, and the mark would hop along the bar); missed again for that, there is no transition.
            if (_standby is { Ready: true } open && open.TrackId == next.Id)
            {
                _flowEarliest = now + 1.5 * rate;
            }
            else
            {
                _flowRetries = Math.Max(_flowRetries + 1, 2);
                _flowEarliest = _flowRetries > 2 ? aEnd : now + 1.5 * rate;
            }
            made = MakeFlowPlan(current, next, choice, aEnd, now);
            Log.Info(FormattableString.Invariant($"flow: {current.Title} → {next.Title}: the start at {missed.OutStart:F2} s was missed (now {now:F2} s): ")
                     + (made is { Plan: var later } ? FormattableString.Invariant($"{later.Style.RawValue()} at {later.OutStart:F2} s instead") : "no time left, no transition"));
        }
        // The next song opens on the other player in time for the transition (75 s ahead, more for an early one).
        var openLead = Math.Max(75, CrossfadeDuration + 10);
        if (made is { Plan: var early }) openLead = Math.Max(openLead, (aEnd - early.OutStart) / rate + 15);
        OpenStandbyIfDue(next, remaining, OpenLead(openLead));
        if (made is not { } chosen)
        {
            if (_flowPlan is not null) Log.Info($"flow: {current.Title} → {next.Title}: no transition");
            (_flowPlan, _flowPlanReady) = (null, false);
            FlowMarker.Clear();
            return;
        }
        var (plan, ready) = chosen;
        if (_flowPlan is not { } before || before.Style != plan.Style || Math.Abs(before.OutStart - plan.OutStart) > 0.5
            || Math.Abs(before.InStart - plan.InStart) > 0.01 || ready != _flowPlanReady)
        {
            var infoA = FlowAnalyzer?.Cached(current);
            var infoB = FlowAnalyzer?.Cached(next);
            Log.Info(FormattableString.Invariant($"flow: {current.Title} → {next.Title}: {plan.Style.RawValue()} at {plan.OutStart:F2} s, {plan.Beats} beats, tempo ×{plan.Rate:F3}, in at {plan.InStart:F2} s (A {FlowAnalyzer.Describe(infoA?.Tail)}, B {FlowAnalyzer.Describe(infoB?.Intro)}){(ready ? "" : ", next song still being measured")}"));
        }
        (_flowPlan, _flowPlanReady) = (plan, ready);
        FlowMarker.Set(current.Id, next.Id, plan.OutStart, plan.OutEnd);
        if (!ready || _standby is not { Ready: true } standby || standby.TrackId != next.Id) return;
        var lead = (plan.OutStart - now) / rate;
        if (lead > 3 + MaxRunUp) return;
        StartFlow(plan, standby, current);
    }

    /// <summary>The transition as far as it can be known now, and whether it may start (the next song's beat known, or
    /// known not to be measurable, or no time left to wait for it). Null: nothing to show yet, or no time left at all.</summary>
    private (FlowPlan Plan, bool Ready)? MakeFlowPlan(Track current, Track next, TransitionChoice choice, double aEnd, double now)
    {
        if (FlowAnalyzer is not { } analyzer) return null;
        FlowInfo infoA;
        if (analyzer.Cached(current) is { } measured) infoA = measured;
        else if (analyzer.HasFailed(current)) infoA = FlowPlanner.Unmeasured;
        // Still measuring this song: nothing to show yet; near its end, planned without its beat.
        else if (aEnd - now > 8) return null;
        else infoA = FlowPlanner.Unmeasured;
        var effects = FlowHost.EffectsAvailable;
        var (rateA, rateB) = (RateOf(current), RateOf(next));
        infoA = infoA.EndingAt(OwnEnd(Duration));
        // The next song where it starts without a beat to come in on (the start set for it, Skip Silence: its first sound).
        var ownIn = OwnStart(next, _standby is { Ready: true } open && open.TrackId == next.Id ? open.Duration : next.Duration);
        var plainIn = ownIn ?? (Style.SkipSilence ? Silence?.Cached(next)?.IntroSkip ?? 0 : 0);
        var unmeasuredB = new FlowInfo { Lead = plainIn };
        var fallback = FlowTempo.FallbackFade(aEnd, Math.Max(_flowEarliest ?? 0, now + 0.3), plainIn, rateA, rateB);
        // Its beat couldn't be met twice: a fade.
        if (_flowRetries >= 2) return fallback is { } fade ? (fade, true) : null;
        var infoB = analyzer.Cached(next)?.StartingAt(ownIn);
        var plan = FlowTempo.Plan(infoA, infoB ?? unmeasuredB, aEnd, choice, effects, _flowEarliest, rateA, rateB) ?? fallback;
        if (plan is null) return null;
        // Measured, or known not to be measurable: it may start. Still being measured: where the transition leaves this
        // song is known already (the next song only decides how it comes in), so it is marked; too close to wait for
        // its beat any longer, it goes ahead with what is known.
        var ready = infoB is not null || analyzer.HasFailed(next) || (plan.OutStart - now) / rateA <= 3.5 + MaxRunUp;
        return (plan, ready);
    }

    /// <summary>Opens the next song on the other player once it is due (<paramref name="lead"/> seconds before the end).
    /// One try per song; after a failure another after <see cref="StandbyRetry"/>.</summary>
    private void OpenStandbyIfDue(Track next, double remaining, double lead)
    {
        if (_standby is not null || _standbyFor == next.Id || remaining > lead || _tempoReturn is not null || DateTime.UtcNow < _standbyRetryAt) return;
        _standbyFor = next.Id;
        _ = OpenStandby(next);
    }

    /// <summary>Starts the next song (silently, <see cref="MaxRunUp"/> early where it can) so that it reaches
    /// <see cref="FlowPlan.InStart"/> when this one reaches <see cref="FlowPlan.OutStart"/>.</summary>
    private async void StartFlow(FlowPlan plan, Standby standby, Track from)
    {
        var a = Active;
        var b = Other;
        if (!ReferenceEquals(b.Source, standby.Item)) return;
        var run = new FlowRun(plan, a, b, _active, 1 - _active, standby, from) { RateA = RateOf(from) };
        _flowRun = run;
        var token = run.Cancel.Token;
        try
        {
            b.Volume = 0;
            FlowHost.Control(run.SlotB).Set(plan.Fx(0).B);
            // As much of B as can play before its planned beat, up to MaxRunUp of A's time.
            var runUp = Math.Min(MaxRunUp, plan.InStart / plan.Rate);
            var bFrom = Math.Max(0, plan.InStart - runUp * plan.Rate);
            run.StartedAt = bFrom;
            b.PlaybackSession.PlaybackRate = plan.Rate;
            await SeekAsync(b, bFrom, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_flowRun, run) || !_wantsToPlay) return;
            // When A reaches the moment B has to start (its own rate: it may still be easing back from a bend).
            var aRate = Math.Max(0.1, a.PlaybackSession.PlaybackRate);
            var target = (plan.OutStart - runUp * run.RateA - a.PlaybackSession.Position.TotalSeconds) / aRate - _startLatency;
            // Opening and seeking the next song took longer than the lead: started now it would be off the beat by as
            // much. A later bar instead (or a fade over what is left).
            if (target < -0.03)
            {
                AbandonFlowStart(run, FormattableString.Invariant($"the next song was ready {-target:F2} s too late"));
                return;
            }
            run.OnTime = true;
            var started = Stopwatch.StartNew();
            if (target > 0.03) await Task.Delay(TimeSpan.FromSeconds(target - 0.02), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_flowRun, run) || !_wantsToPlay) return;
            // The last moments on a worker: Task.Delay is only as fine as the system timer.
            await Task.Run(() =>
            {
                while (started.Elapsed.TotalSeconds < target && !token.IsCancellationRequested) Thread.SpinWait(200);
                if (!token.IsCancellationRequested) b.Play();
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_flowRun, run)) return;
            run.Started = true;
            run.Clock.Start();
            Log.Info(FormattableString.Invariant($"flow: next song running silently {runUp:F2} s ahead of the mix, as planned, at {bFrom:F2} s (×{plan.Rate:F3}), start latency guess {_startLatency * 1000:F0} ms"));
            _flowTimer.Start();
            FlowStep();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Error("flow: couldn't start the transition", e);
            if (ReferenceEquals(_flowRun, run)) CancelFlowStart();
            // Not again for these two songs: the song plays out and the next one follows as without Flow.
            _flowFailedFor = FlowSettings.PairKey(from.Id, standby.TrackId);
        }
    }

    private static async Task SeekAsync(MediaPlayer player, double seconds, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSeek(MediaPlaybackSession s, object e) => done.TrySetResult();
        player.PlaybackSession.SeekCompleted += OnSeek;
        try
        {
            player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
            await Task.WhenAny(done.Task, Task.Delay(1000, ct));
        }
        finally
        {
            player.PlaybackSession.SeekCompleted -= OnSeek;
        }
    }

    /// <summary>60 times a second while a transition runs: B's phase measured, the transition begun at its beat, both
    /// songs' volumes and effects set, and the end.</summary>
    private void FlowStep()
    {
        if (_flowRun is not { Started: true } run)
        {
            _flowTimer.Stop();
            return;
        }
        var plan = run.Plan;
        var aPos = run.A.PlaybackSession.Position.TotalSeconds;
        var bPos = run.B.PlaybackSession.Position.TotalSeconds;
        var t = aPos - plan.OutStart;
        Measure(run, t, bPos);
        if (!run.Begun && t >= 0)
        {
            // The next song has to be playing, and on its beat (a plain fade needs no beat), or the mix stumbles: then a
            // later bar instead, with this song going on untouched (the next one was silent so far).
            var playing = run.B.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            var off = plan.Style != TransitionStyle.Fade && run.Error is { } error && Math.Abs(error) > MaxOffBeat ? run.Error : null;
            if (off is { } offBy)
            {
                AbandonFlowStart(run, FormattableString.Invariant($"the next song is {offBy * 1000:+0;-0} ms off the beat"));
                return;
            }
            // A plain fade often starts B just then, and MediaPlayer says Playing before anything sounds: this song isn't
            // turned down until B's position moves.
            var fade = plan.Style == TransitionStyle.Fade;
            if (playing && (!fade || bPos > run.StartedAt + 0.01))
            {
                if (fade) run.Waited = t;
                BeginFlow(run, bPos);
            }
            else if (t > (fade ? Math.Min(MaxFadeWait, plan.Length / 2) : 0.25))
            {
                AbandonFlowStart(run, $"the next song isn't playing at the beat ({run.B.PlaybackSession.PlaybackState})");
                return;
            }
        }
        // A fade that waited takes what is left of its time, from its start.
        var (fa, fb) = plan.Fx(Math.Max(0, run.Waited > 0 ? (t - run.Waited) * plan.Length / (plan.Length - run.Waited) : t));
        if (!run.Begun)
        {
            // Still before the beat: A as it is, B silent.
            fa = FlowFX.Neutral;
            fb.Gain = 0;
        }
        run.A.Volume = Level(run.SlotA, fa.Gain);
        run.B.Volume = Level(run.SlotB, fb.Gain);
        FlowHost.Control(run.SlotA).Set(fa);
        FlowHost.Control(run.SlotB).Set(fb);
        if (!run.Begun) return;
        // A has gone quiet (its end came first, or it stopped): the transition is over.
        var elapsed = run.Clock.Elapsed.TotalSeconds;
        if (Math.Abs(aPos - run.LastA) > 0.0005)
        {
            run.LastA = aPos;
            run.AStillSince = elapsed;
        }
        var aStopped = elapsed - run.AStillSince > 0.3;
        if (t >= plan.Length || aStopped) FinishFlow(aStopped ? "the last song stopped" : null);
    }

    /// <summary>How far B is from where the plan wants it (logged twice a second; the first reading teaches the start
    /// delay). Nothing is corrected: a rate change would hold B up (see the class).</summary>
    private static void Measure(FlowRun run, double t, double bPos)
    {
        var plan = run.Plan;
        var elapsed = run.Clock.Elapsed.TotalSeconds;
        // Its position means nothing until it plays.
        if (elapsed < 0.15 || run.B.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) return;
        var expected = plan.InStart + t / run.RateA * plan.Rate;
        var error = (expected - bPos) / plan.Rate;
        if (run.FirstError is null)
        {
            run.FirstError = error;
            // A late start shows as B behind: the next one starts that much earlier (only from a start that was made on
            // time: one made late says nothing about the delay).
            if (run.OnTime) _startLatency = Math.Clamp(_startLatency + 0.7 * error, 0, 0.3);
            run.Error = error;
        }
        else run.Error = run.Error!.Value * 0.7 + error * 0.3;
        if (run.Begun)
        {
            run.HeardSamples++;
            run.HeardSum += Math.Abs(error);
            run.MaxHeardError = Math.Max(run.MaxHeardError, Math.Abs(error));
        }
        if (elapsed - run.LastLog < 0.5) return;
        run.LastLog = elapsed;
        Log.Info(FormattableString.Invariant($"flow: t {t:+0.00;-0.00} s, A {run.A.PlaybackSession.Position.TotalSeconds:F3}, B {bPos:F3} (wanted {expected:F3}), off by {error * 1000:+0;-0} ms"));
    }

    /// <summary>The planned beat: B is the current song now, A plays out under it, and the controller moves on.</summary>
    private void BeginFlow(FlowRun run, double bPos)
    {
        run.Begun = true;
        run.ErrorAtStart = run.Error;
        run.OutgoingSource = _source;
        _active = run.SlotB;
        _standby = null;
        _source = run.Standby.Source;
        _item = run.Standby.Item;
        var finished = _track;
        _track = _next;
        _next = null;
        _handedOffTrackId = run.Standby.TrackId;
        Duration = run.Standby.Duration;
        CurrentTime = bPos;
        _ended = false;
        // It is playing (checked by the caller). Skip Silence: where the new song's quiet ending starts, not the last
        // one's (which would end the new song at the old one's end).
        _heardPlaying = true;
        _silence = Style.SkipSilence && _track is { } incoming ? Silence?.Cached(incoming) : null;
        _pastOwnEnd = false;
        run.LastA = run.A.PlaybackSession.Position.TotalSeconds;
        run.AStillSince = run.Clock.Elapsed.TotalSeconds;
        Log.Info(FormattableString.Invariant($"flow: began {run.Plan.Style.RawValue()} from {finished?.Title} into {_track?.Title} at A {run.LastA:F3} s (planned {run.Plan.OutStart:F3}), B {bPos:F3} s (planned {run.Plan.InStart:F3}), off by {(run.Error ?? double.NaN) * 1000:+0;-0} ms"));
        // The controller moves on to the next song (and adopts it in LoadAsync).
        OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
    }

    /// <summary>The transition is over (or cut short by a pause, a seek or a skip): the last song stops, the new one
    /// plays untouched, back at its own tempo.</summary>
    private void FinishFlow(string? why = null, bool transport = false)
    {
        _flowTimer.Stop();
        if (_flowRun is not { } run) return;
        _flowRun = null;
        _flowPlan = null;
        _flowPlanFor = null;
        FlowMarker.Clear();
        run.A.Pause();
        run.A.Source = null;
        run.A.Volume = 0;
        ApplyTempo(run.SlotA, null);
        if (run.OutgoingSource is { } source) Dispose(source);
        FlowHost.Control(run.SlotA).Set(FlowFX.Neutral);
        FlowHost.Control(run.SlotB).Set(FlowFX.Neutral);
        run.B.Volume = Level(run.SlotB);
        var heard = run.HeardSamples > 0 ? run.HeardSum / run.HeardSamples : double.NaN;
        Log.Info(FormattableString.Invariant($"flow: transition done{(why is null ? "" : $" ({why})")}: volume {run.B.Volume:F2}, rate ×{run.B.PlaybackSession.PlaybackRate:F4}; beat offset at the start {(run.ErrorAtStart ?? double.NaN) * 1000:+0;-0} ms, while heard mean {heard * 1000:F1} ms, max {run.MaxHeardError * 1000:F1} ms"));
        // Back to its own tempo (and pitch: the listener may have changed either while both songs played). Changed on the
        // player that sounds it would be silent for a moment (see the class); a pause, a seek or a new song hides that.
        if (Math.Abs(run.B.PlaybackSession.PlaybackRate - RateOf(run.Standby.Track)) > 0.0005 && !transport && _wantsToPlay)
        {
            ReturnToOwnTempo(run.Standby.Track);
            return;
        }
        ApplyTempo(run.SlotB, run.Standby.Track);
        WatchSoundAfterFlow(run.SlotB);
    }

    /// <summary>A pause or a seek: a running transition ends (the new song goes on alone, at its own tempo); one that
    /// hasn't begun is called off and waits again.</summary>
    private void StopFlowForTransport()
    {
        if (_flowRun is { Begun: true }) FinishFlow("paused or moved", transport: true);
        else CancelFlowStart();
        CancelTempoReturn(apply: true);
    }

    /// <summary>A load or a stop: everything Flow had going is dropped.</summary>
    private void AbortFlow()
    {
        if (_flowRun is { Begun: true }) FinishFlow("replaced", transport: true);
        else CancelFlowStart();
        CancelTempoReturn(apply: false);
        _soundWatch?.Cancel();
        _soundWatch = null;
        _flowPlanFor = null;
        FlowMarker.Clear();
    }

    /// <summary>A start that can't go ahead on its beat: called off, and a later bar planned (after two, a fade).</summary>
    private void AbandonFlowStart(FlowRun run, string why)
    {
        if (!ReferenceEquals(_flowRun, run) || run.Begun) return;
        CancelFlowStart(why + ", planning a later bar");
        _flowEarliest = CurrentTime + 1.5 * run.RateA;
        _flowRetries++;
    }

    /// <summary>A planned start that hasn't begun is called off: the next song waits, silent, at its start again. (The
    /// plan is made again on the next tick.)</summary>
    private void CancelFlowStart(string why = "called off")
    {
        if (_flowRun is not { Begun: false } run) return;
        run.Cancel.Cancel();
        _flowRun = null;
        _flowTimer.Stop();
        run.B.Pause();
        run.B.Volume = 0;
        run.B.PlaybackSession.PlaybackRate = RateOf(run.Standby.Track);
        if (ReferenceEquals(run.B.Source, run.Standby.Item))
            run.B.PlaybackSession.Position = TimeSpan.FromSeconds(OwnStart(run.Standby.Track, run.Standby.Duration) ?? 0);
        FlowHost.Control(run.SlotB).Set(FlowFX.Neutral);
        FlowHost.Control(run.SlotA).Set(FlowFX.Neutral);
        run.A.Volume = Level(run.SlotA);
        Log.Info($"flow: start {why}");
    }

    /// <summary>
    /// After a transition the new song has been seen (on the iPhone) to keep its clock running with no sound at all.
    /// For 20 s: a volume left down is put back; when its effect stops getting audio while the song plays, the song is
    /// nudged with a seek in place, then, if that doesn't bring it back, opened again where it is.
    /// </summary>
    private void WatchSoundAfterFlow(int slot)
    {
        _soundWatch?.Cancel();
        var watch = _soundWatch = new CancellationTokenSource();
        _ = WatchAsync(slot, _item, watch.Token);
    }

    private async Task WatchAsync(int slot, MediaPlaybackItem? item, CancellationToken ct)
    {
        var control = FlowHost.Control(slot);
        var player = _players[slot];
        var last = control.RenderedBlocks;
        var first = last;
        var quiet = 0.0;
        var nudged = false;
        try
        {
            for (var i = 0; i < 40; i++)
            {
                await Task.Delay(500, ct);
                if (_active != slot || !ReferenceEquals(_item, item) || _flowRun is not null || !_opened) return;
                var playing = player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
                if (playing && _fade is null && player.Volume < Level(slot) * 0.99)
                {
                    Log.Info(FormattableString.Invariant($"flow: the new song was left at volume {player.Volume:F2} after the transition, back to full"));
                    player.Volume = Level(slot);
                }
                if (!FlowHost.EffectsAvailable) continue;
                var now = control.RenderedBlocks;
                if (!playing || now != last)
                {
                    quiet = 0;
                    last = now;
                    continue;
                }
                quiet += 0.5;
                if (quiet < 1.5) continue;
                quiet = 0;
                if (!nudged)
                {
                    nudged = true;
                    Log.Info(FormattableString.Invariant($"flow: no sound after the transition (volume {player.Volume:F2}, rate {player.PlaybackSession.PlaybackRate:F3}): seeking in place"));
                    player.PlaybackSession.Position = player.PlaybackSession.Position;
                    last = control.RenderedBlocks;
                }
                else
                {
                    Log.Info("flow: still no sound after the transition: opening the song again");
                    var at = player.PlaybackSession.Position;
                    player.Source = null;
                    player.Source = item;
                    player.PlaybackSession.Position = at;
                    player.Play();
                    return;
                }
            }
            Log.Info($"flow: sound after the transition checked for 20 s: {control.RenderedBlocks - first} blocks of audio, volume {player.Volume:F2}");
        }
        catch (OperationCanceledException)
        {
        }
    }
}
