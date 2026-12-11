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
/// touched while it's heard: MediaPlayer holds a song up for about 0.12 s at every rate change (measured, with and
/// without the effect), so there is no steering, and the tempo goes back to the song's own in one step when the
/// transition is over instead of over 16 beats. <see cref="FlowPlan.Fx"/> drives both volumes and both players'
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

    /// <summary>The transition planned for the current and the next song.</summary>
    private FlowPlan? _flowPlan;
    private string? _flowPlanFor;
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

    private sealed class FlowRun(FlowPlan plan, MediaPlayer a, MediaPlayer b, int slotA, int slotB, Standby standby, Track from)
    {
        public FlowPlan Plan { get; } = plan;
        public MediaPlayer A { get; } = a;
        public MediaPlayer B { get; } = b;
        public int SlotA { get; } = slotA;
        public int SlotB { get; } = slotB;
        public Standby Standby { get; } = standby;
        public Track From { get; } = from;
        public CancellationTokenSource Cancel { get; } = new();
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
    }

    /// <summary>A transition planned or started is dropped (settings changed): it's planned again.</summary>
    public void InvalidateFlowPlan()
    {
        if (_flowRun is { Started: true }) return;
        CancelFlowStart();
        _flowPlanFor = null;
    }

    /// <summary>The transition from <paramref name="current"/> into <paramref name="next"/>, when Flow is wanted and
    /// one applies. Songs of one album run on gapless (when that setting is on) unless the song was given its own.</summary>
    private TransitionChoice? FlowTransition(Track current, Track next)
    {
        if (FlowWanted?.Invoke() != true || Transition?.Invoke(current.Id, next.Id) is not { } choice) return null;
        if (Style.GaplessAlbums && current.Album?.Id is { } album && album == next.Album?.Id && current.Provider == next.Provider
            && HasOwnTransition?.Invoke(current.Id, next.Id) != true)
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

    private async Task MeasureAsync(FlowAnalyzer analyzer, Track track)
    {
        var info = await analyzer.InfoAsync(track);
        // Back on the UI thread: plan again with it.
        if (info is not null && _flowRun is null) _flowPlanFor = null;
    }

    /// <summary>Each tick while a transition applies: the next song opened and measured in time, the plan made once
    /// both are measured, and the start set off when the planned beat is near.</summary>
    private void FlowTick(Track current, Track next, TransitionChoice choice, double duration, double remaining)
    {
        if (_flowRun is not null || _flowFailedFor == FlowSettings.PairKey(current.Id, next.Id)) return;
        // Flow needs the next song early enough to measure it and line its beat up.
        if (_standby is null && _standbyFor != next.Id && remaining <= Math.Max(75, CrossfadeDuration + 10))
        {
            _standbyFor = next.Id;
            _ = OpenStandby(next);
        }
        MeasureForFlow(current);
        if (_standby is not { Ready: true } standby || standby.TrackId != next.Id) return;
        var now = CurrentTime;
        var aEnd = duration;
        var pair = FlowSettings.PairKey(current.Id, next.Id);
        if (_flowPlanFor != pair)
        {
            var infoA = FlowAnalyzer?.Cached(current);
            var infoB = FlowAnalyzer?.Cached(next);
            if (infoA is not null && infoB is not null)
            {
                _flowPlan = FlowPlanner.Plan(infoA, infoB, aEnd, choice, FlowHost.EffectsAvailable);
                _flowPlanFor = pair;
                Log.Info(_flowPlan is { } p
                    ? FormattableString.Invariant($"flow: {current.Title} → {next.Title}: {p.Style.RawValue()} at {p.OutStart:F2} s, {p.Beats} beats, tempo ×{p.Rate:F3}, in at {p.InStart:F2} s (A {FlowAnalyzer.Describe(infoA.Tail)}, B {FlowAnalyzer.Describe(infoB.Intro)})")
                    : $"flow: {current.Title} → {next.Title}: no beat to mix on, fading");
            }
            else if (aEnd - now > 8)
            {
                return; // still measuring
            }
            else
            {
                _flowPlanFor = pair;
                _flowPlan = null;
                Log.Info($"flow: {current.Title} → {next.Title}: not measured in time, fading");
            }
            // Nothing to time it by: a plain fade over the last seconds.
            if (_flowPlan is null)
            {
                var length = Math.Min(6, Math.Max(1, aEnd - now - 0.5));
                _flowPlan = new FlowPlan(TransitionStyle.Fade, Math.Max(now + 0.3, aEnd - length), aEnd, 0, 1, 0.5, Math.Max(1, (int)(length / 0.5)));
            }
        }
        if (_flowPlan is not { } plan) return;
        FlowMarker.Set(current.Id, plan.OutStart, plan.OutEnd);
        var lead = plan.OutStart - now;
        if (lead > 3 + MaxRunUp || lead <= -0.25) return;
        StartFlow(plan, standby, current);
    }

    /// <summary>Starts the next song (silently, <see cref="MaxRunUp"/> early where it can) so that it reaches
    /// <see cref="FlowPlan.InStart"/> when this one reaches <see cref="FlowPlan.OutStart"/>.</summary>
    private async void StartFlow(FlowPlan plan, Standby standby, Track from)
    {
        var a = Active;
        var b = Other;
        if (!ReferenceEquals(b.Source, standby.Item)) return;
        var run = new FlowRun(plan, a, b, _active, 1 - _active, standby, from);
        _flowRun = run;
        var token = run.Cancel.Token;
        try
        {
            b.Volume = 0;
            FlowHost.Control(run.SlotB).Set(plan.Fx(0).B);
            // As much of B as can play before its planned beat, up to MaxRunUp of A's time.
            var runUp = Math.Min(MaxRunUp, plan.InStart / plan.Rate);
            var bFrom = Math.Max(0, plan.InStart - runUp * plan.Rate);
            b.PlaybackSession.PlaybackRate = plan.Rate;
            await SeekAsync(b, bFrom, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_flowRun, run) || !_wantsToPlay) return;
            // When A reaches the moment B has to start (its own rate: it may still be easing back from a bend).
            var aRate = Math.Max(0.1, a.PlaybackSession.PlaybackRate);
            var target = (plan.OutStart - runUp - a.PlaybackSession.Position.TotalSeconds) / aRate - _startLatency;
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
            Log.Info(FormattableString.Invariant($"flow: next song started {runUp:F2} s early at {bFrom:F2} s (×{plan.Rate:F3}), start latency guess {_startLatency * 1000:F0} ms"));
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
        if (!run.Begun && t >= 0) BeginFlow(run, bPos);
        var (fa, fb) = plan.Fx(Math.Max(0, t));
        if (!run.Begun)
        {
            // Still before the beat: A as it is, B silent.
            fa = FlowFX.Neutral;
            fb.Gain = 0;
        }
        run.A.Volume = _volume * fa.Gain;
        run.B.Volume = _volume * fb.Gain;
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
        var expected = plan.InStart + t * plan.Rate;
        var error = (expected - bPos) / plan.Rate;
        if (run.FirstError is null)
        {
            run.FirstError = error;
            // A late start shows as B behind: the next one starts that much earlier.
            _startLatency = Math.Clamp(_startLatency + 0.7 * error, 0, 0.3);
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
        run.LastA = run.A.PlaybackSession.Position.TotalSeconds;
        run.AStillSince = run.Clock.Elapsed.TotalSeconds;
        Log.Info(FormattableString.Invariant($"flow: began {run.Plan.Style.RawValue()} from {finished?.Title} into {_track?.Title} at A {run.LastA:F3} s (planned {run.Plan.OutStart:F3}), B {bPos:F3} s (planned {run.Plan.InStart:F3}), off by {(run.Error ?? double.NaN) * 1000:+0;-0} ms"));
        // The controller moves on to the next song (and adopts it in LoadAsync).
        OnEvent?.Invoke(PlaybackEvent.Finished.Instance);
    }

    /// <summary>The transition is over (or cut short by a pause, a seek or a skip): the last song stops, the new one
    /// plays untouched, back at its own tempo.</summary>
    private void FinishFlow(string? why = null)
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
        run.A.PlaybackSession.PlaybackRate = 1;
        if (run.OutgoingSource is { } source) Dispose(source);
        FlowHost.Control(run.SlotA).Set(FlowFX.Neutral);
        FlowHost.Control(run.SlotB).Set(FlowFX.Neutral);
        run.B.Volume = _volume;
        var heard = run.HeardSamples > 0 ? run.HeardSum / run.HeardSamples : double.NaN;
        Log.Info(FormattableString.Invariant($"flow: transition done{(why is null ? "" : $" ({why})")}: volume {run.B.Volume:F2}, rate ×{run.B.PlaybackSession.PlaybackRate:F4}; beat offset at the start {(run.ErrorAtStart ?? double.NaN) * 1000:+0;-0} ms, while heard mean {heard * 1000:F1} ms, max {run.MaxHeardError * 1000:F1} ms"));
        WatchSoundAfterFlow(run.SlotB);
        // Back to its own tempo in one step (each change holds the song up for a moment, see the class).
        if (run.B.PlaybackSession.PlaybackRate != 1)
        {
            run.B.PlaybackSession.PlaybackRate = 1;
            Log.Info("flow: back to the song's own tempo");
        }
    }

    /// <summary>A pause or a seek: a running transition ends (the new song goes on alone, at its own tempo); one that
    /// hasn't begun is called off and waits again.</summary>
    private void StopFlowForTransport()
    {
        if (_flowRun is { Begun: true }) FinishFlow("paused or moved");
        else CancelFlowStart();
    }

    /// <summary>A load or a stop: everything Flow had going is dropped.</summary>
    private void AbortFlow()
    {
        if (_flowRun is { Begun: true }) FinishFlow("replaced");
        else CancelFlowStart();
        _soundWatch?.Cancel();
        _soundWatch = null;
        _flowPlanFor = null;
    }

    /// <summary>A planned start that hasn't begun is called off: the next song waits, silent, at its start again.</summary>
    private void CancelFlowStart()
    {
        if (_flowRun is not { Begun: false } run) return;
        run.Cancel.Cancel();
        _flowRun = null;
        _flowTimer.Stop();
        _flowPlanFor = null;
        run.B.Pause();
        run.B.Volume = 0;
        run.B.PlaybackSession.PlaybackRate = 1;
        if (ReferenceEquals(run.B.Source, run.Standby.Item)) run.B.PlaybackSession.Position = TimeSpan.Zero;
        FlowHost.Control(run.SlotB).Set(FlowFX.Neutral);
        FlowHost.Control(run.SlotA).Set(FlowFX.Neutral);
        run.A.Volume = _volume;
        Log.Info("flow: start called off");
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
                if (playing && _fade is null && player.Volume < _volume * 0.99)
                {
                    Log.Info(FormattableString.Invariant($"flow: the new song was left at volume {player.Volume:F2} after the transition, back to full"));
                    player.Volume = _volume;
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
