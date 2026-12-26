using System.Diagnostics;
using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using OpenMusic.Core.Support;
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

    /// <summary>What Flow Experimental goes by for a transition, null where Flow Classic plays it.</summary>
    public Func<TransitionChoice, FlowTaste?>? Taste { get; set; }

    /// <summary>Whether any song may get a Flow transition now (songs are then measured).</summary>
    public Func<bool>? FlowWanted { get; set; }

    /// <summary>Whether the song has a transition of its own (one picked for it plays even within an album).</summary>
    public Func<string, string?, bool>? HasOwnTransition { get; set; }

    /// <summary>Whether the transition was made for exactly these two songs: it is shown as the listener's own
    /// (<see cref="FlowMark.IsOwn"/>).</summary>
    public Func<string, string?, bool>? IsPairTransition { get; set; }

    private bool IsOwnPair(Track current, Track next) => IsPairTransition?.Invoke(FlowId(current), FlowId(next)) == true;

    /// <summary>Flow is on for the playlist (or album) that plays: its songs blend even where Gapless Albums would keep
    /// two songs of one album together.</summary>
    public Func<bool>? FlowOnForContext { get; set; }

    /// <summary>An album plays, not shuffled: its songs may belong together. <see cref="CrossfadeStyle.KeepsTogether"/> leaves out
    /// the step from its end to its front, which waits there when it was started further down.</summary>
    public Func<bool>? AlbumInOrder { get; set; }

    /// <summary>The id transitions are kept under: the song as listed (a stand-in plays under its original's id), as the
    /// iPhone's flowID.</summary>
    public static string FlowId(Track track) => track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;

    /// <summary>The transition planned for the current and the next song (made again on every tick until it starts, so
    /// it follows what is measured, a seek and the songs), the pair it is for, and whether the next song's beat is known
    /// (or known not to be measurable), so it may start.</summary>
    private FlowPlan? _flowPlan;
    private string? _flowPlanFor;
    private bool _flowPlanReady;
    /// <summary>The planned transition lays the two songs beat on beat.</summary>
    private bool _flowOnBeat;
    /// <summary>A planned start that was missed (a seek past it, a start that came too late): the transition starts no
    /// sooner than this, on a later bar or as a short fade.</summary>
    private double? _flowEarliest;
    /// <summary>Starts of this pair called off for timing (the next song started late, or not playing at the beat):
    /// after two, the transition is a plain fade.</summary>
    private int _flowRetries;
    /// <summary>The start of the plain fade that is left then, set once.</summary>
    private readonly FallbackStart _flowFallback = new();
    /// <summary>Repeat One's song goes into itself the same way each round.</summary>
    private readonly RepeatPlan _repeatPlan = new();
    /// <summary>The places someone chose for this pair, as far as they count now.</summary>
    private readonly PlaceWatch _places = new() { Passed = () => Log.Info("flow: the chosen place was passed, Flow's own ending instead") };
    /// <summary>What is known of the two songs around those places (their beat there), as last planned with.</summary>
    private (FlowPlace A, FlowPlace B)? _around;
    /// <summary>The beats around the places of this pair are being measured; the next pair cancels that.</summary>
    private CancellationTokenSource _measuresPlaces = new();
    /// <summary>The next song waits at the place chosen in it, not at its start.</summary>
    private double? _cuedAt;
    /// <summary>When the next song may be opened again after it failed to open.</summary>
    private DateTime _standbyRetryAt;
    private static readonly TimeSpan StandbyRetry = TimeSpan.FromSeconds(10);
    /// <summary>The pair whose transition failed to start (it isn't tried again), and whether it was Repeat One's song
    /// into itself: that is tried again on the song's next round (<see cref="ForgetRepeatFlowFailure"/>).</summary>
    private string? _flowFailedFor;
    private bool _flowFailedRepeats;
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

    /// <summary>How much sooner than needed the next song is started at least, so that its sound can be held back to the
    /// beat exactly (<see cref="FlowDelay"/>), and how long it runs before that at least: less isn't enough to see where
    /// it is.</summary>
    private const double StartEarly = 0.12, LeastRunUp = 1.1;

    /// <summary>How long before the mix the next song is started (s by the clock), when the mix is made in the effect: what
    /// is done to the sound has to be settled before the effect gets there, over a second ahead.</summary>
    private double RunUp => FlowHost.Control(_active).Ahead(Active.PlaybackSession.Position.TotalSeconds) + LeastRunUp;

    /// <summary>And how long before it at least the transition has to be planned: opening and seeking take their time.</summary>
    private double Notice => FlowHost.EffectsAvailable ? RunUp + 1 : 1.5;

    /// <summary>The song's sung lines when its lyrics were loaded already (set by AppServices).</summary>
    public Func<Track, IReadOnlyList<SungLine>?>? Sung { get; set; }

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
        /// <summary>It was made for these two songs.</summary>
        public bool IsOwn { get; init; }
        /// <summary>How fast A's player really went before it (<see cref="PaceMeter"/>), for the log.</summary>
        public double? PaceA { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        /// <summary>How much sooner than its place in the mix B is started (s by the clock), its sound held back by as
        /// much; made exact as soon as B has played for a moment.</summary>
        public double Early { get; init; }
        /// <summary>The mix is made in the effect, by the place in each song (<see cref="FlowFXControl.Mix"/>); else by the
        /// clock, from here.</summary>
        public bool ByPlace { get; init; }
        /// <summary>The next song plays and is on its beat: this one may go (read on the audio thread).</summary>
        public volatile bool Goes;
        public List<double> Ahead { get; } = [];
        public bool SetRight { get; set; }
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
        /// <summary>The distance as it was read last, not smoothed.</summary>
        public double Off { get; set; } = double.NaN;
        /// <summary>Looks after two songs that lie beat on beat; null: these two don't.</summary>
        public FlowMender? Mender { get; set; }
        /// <summary>B was started on time (its first reading may teach the start delay; a late one can't).</summary>
        public bool OnTime { get; set; }
    }

    /// <summary>Settings were saved (any of them: the volume, a sync, a transition). Plans are made again on every tick,
    /// so a changed transition needs nothing here; Flow turned off calls off a start still waiting for its moment. (It
    /// used to call off every start, so a volume change in the run-up cost the transition its beat.)</summary>
    public void InvalidateFlowPlan()
    {
        (_flowFailedFor, _flowFailedRepeats) = (null, false);
        if (_flowRun is { Started: false } && FlowWanted?.Invoke() != true) CancelFlowStart();
        ShowPlanInPause();
    }

    private bool _showsPlanSoon;

    /// <summary>In a pause no tick comes: what is shown of the next transition (the progress bar's mark, the queue's line)
    /// is planned here, as the next tick would. Once for all that changes together (a slider saves with every step).</summary>
    private void ShowPlanInPause()
    {
        if (_wantsToPlay || !_opened || _showsPlanSoon) return;
        _showsPlanSoon = _dispatcher.TryEnqueue(() =>
        {
            _showsPlanSoon = false;
            if (_wantsToPlay || !_opened || _flowRun is not null) return;
            if (PlanInPause() is { } mark) FlowMarker.Set(mark);
            else FlowMarker.Clear();
        });
    }

    private FlowMark? PlanInPause()
    {
        if (InTime || _track is not { } current || _next is not { } next || Duration is not { } length || _nextRepeats && !IntoItself(current)
            || FlowTransition(current, next, _nextRepeats) is not { } choice || _flowFailedFor == FlowSettings.PairKey(current.Id, next.Id)
            || _nextFailed is { Final: true }) return null;
        PlanFor(current, next);
        // A start this plan would have missed counts for nothing: what is picked next in the pause may begin later, and Play
        // plans from there anyway.
        var before = (_flowEarliest, _flowRetries);
        var edges = EdgesOf(current, next, EndOf(length));
        var held = _places.Held(FlowSettings.PairKey(current.Id, next.Id), choice, edges, CurrentTime, StartNeeds(current), pausing: true);
        if (held.OutAt is not null) (_flowEarliest, _flowRetries) = (null, 0);
        var made = PlanFromHere(current, next, held, edges, CurrentTime);
        (_flowEarliest, _flowRetries) = before;
        return made is { } chosen && IsShown(chosen, current, next) ? FlowMark.Of(chosen.Plan, current.Id, next.Id, PlayingRate(current), IsOwnPair(current, next)) : null;
    }

    private bool IsOpen(Track next) => _standby is { Ready: true } open && open.TrackId == next.Id;

    /// <summary>Only a transition that will come is shown (<see cref="FlowMark.Stands"/>).</summary>
    private bool IsShown((FlowPlan Plan, bool Ready, bool Fallback) made, Track current, Track next) =>
        FlowMark.Stands(IsOpen(next), _nextFailed is not null, made.Fallback, (made.Plan.OutStart - CurrentTime) / PlayingRate(current));

    /// <summary>Another pair than the last one planned: nothing of that one's plan counts for it.</summary>
    private void PlanFor(Track current, Track next)
    {
        var pair = FlowSettings.PairKey(current.Id, next.Id);
        if (_flowPlanFor == pair) return;
        (_flowPlanFor, _flowPlan, _flowPlanReady, _flowEarliest, _flowRetries) = (pair, null, false, null, 0);
        _flowFallback.Clear();
        _measuresPlaces.Cancel();
        _measuresPlaces = new CancellationTokenSource();
        if (current.Id != next.Id) _repeatPlan.Clear();
    }

    /// <summary>The transition from <paramref name="current"/> into <paramref name="next"/>, when Flow is wanted and
    /// one applies. Songs of one album run on gapless (when that setting is on) unless the song was given its own or
    /// Flow is on for the playlist (or album) itself. Repeat One's song into itself (<paramref name="repeating"/>) is never
    /// kept together.</summary>
    private TransitionChoice? FlowTransition(Track current, Track next, bool repeating = false)
    {
        var (a, b) = (FlowId(current), FlowId(next));
        if (FlowWanted?.Invoke() != true || Transition?.Invoke(a, b) is not { } choice) return null;
        if (Style.KeepsTogether(current, next, AlbumInOrder?.Invoke() == true, repeating)
            && HasOwnTransition?.Invoke(a, b) != true && FlowOnForContext?.Invoke() != true)
            return null;
        return choice;
    }

    /// <summary>Measures the song for Flow in the background (once; cached by the analyzer), when Flow is wanted.</summary>
    /// <param name="isOpen">A player has its audio open (<see cref="FlowAnalyzer.Wants"/>).</param>
    private void MeasureForFlow(Track track, string audioId, bool isOpen)
    {
        if (FlowAnalyzer is not { } analyzer || FlowWanted?.Invoke() != true || !analyzer.Wants(track, audioId, isOpen)) return;
        // The next tick plans with it (plans are made on every tick).
        _ = analyzer.InfoAsync(track, detailed: true, audioId: audioId);
    }

    /// <summary>Where the two songs start and end as they play now: which places chosen in them count goes by it.</summary>
    private FlowEdges EdgesOf(Track current, Track next, double aEnd)
    {
        var length = LengthOf(next);
        double? endB = length is null ? null
            : AdjustmentOf(next).Trim.FittedTo(length).End ?? Math.Min(length.Value, LoopedUploads.Shared.Pass(NextAudioOf(next)) ?? double.PositiveInfinity);
        return new FlowEdges(OwnStart(current, Duration) ?? 0, aEnd, OwnStart(next, length) ?? 0, endB, current.Id == next.Id,
            MovedLength(current, StreamOf(current), Duration) is { } moved ? EndOf(moved) : null);
    }

    /// <summary>Whether transitions moved by beats may come from an iPhone (<see cref="TransitionPlaces.MovedLength"/>): this PC
    /// shares its library. Without that they were made here, and stay where this PC played them.</summary>
    public Func<bool>? MovesAreShared { get; set; }

    private double? MovedLength(Track track, PlayableStream? stream, double? real) =>
        MovesAreShared?.Invoke() == true ? TransitionPlaces.MovedLength(stream?.Duration ?? track.Duration, real) : null;

    /// <summary>The next song's length: as it is open, else as it is listed.</summary>
    private double? LengthOf(Track next) => _standby is { Ready: true } open && open.TrackId == next.Id ? open.Duration : next.Duration;

    /// <summary>How much of this song the start of the next one takes, whichever style it becomes.</summary>
    private double StartNeeds(Track current) => (FlowHost.EffectsAvailable ? RunUp + 0.15 : 0.3) * PlayingRate(current);

    /// <summary>Measures the beat around the chosen places where it isn't known, from the streams the two players have open:
    /// nothing is looked up for it. What the song's own measuring brings in a moment isn't measured twice.</summary>
    private void MeasurePlaces(Track current, Track next, TransitionChoice held)
    {
        if (!held.HasPlace || FlowAnalyzer is not { } analyzer || _around is not { } around) return;
        if (held.OutAt is { } outAt && !(analyzer.IsMeasuring(AudioOf(current)) && Duration - outAt / 1000.0 < FlowAnalyzer.TailPiece - 10))
            Measure(around.A, AudioOf(current), StreamOf(current));
        if (held.InAt is { } inAt && !(analyzer.IsMeasuring(NextAudioOf(next)) && inAt <= 20_000)
            && _standby is { Ready: true } open && open.TrackId == next.Id && _streams[1 - _active] is { } other && other.TrackId == next.Id)
            Measure(around.B, NextAudioOf(next), other.Stream);

        async void Measure(FlowPlace place, string audioId, PlayableStream? stream)
        {
            if (place is not { IsSettled: false, Stretch: { } start } || stream is null || analyzer.IsMeasuringStretch(audioId, start)) return;
            try
            {
                // The next tick plans with it.
                await analyzer.StretchAsync(audioId, stream, start, _measuresPlaces.Token);
            }
            catch (OperationCanceledException)
            {
                // Another pair by now.
            }
        }
    }

    /// <summary>The next song waits where the transition will start it: a stream has the sound there by then. Back to its start
    /// when the place doesn't count any more.</summary>
    private void CueAtPlace(FlowPlan plan, TransitionChoice held, bool ready)
    {
        if (_standby is not { Ready: true } || _flowRun is not null) return;
        if (held.InAt is null)
        {
            if (_cuedAt is not null) CueStandby();
            return;
        }
        var at = Math.Max(0, plan.InStart - MaxRunUp * plan.Rate);
        if (!ready || _cuedAt is { } cued && Math.Abs(cued - at) < 0.05) return;
        _cuedAt = at;
        _players[1 - _active].PlaybackSession.Position = TimeSpan.FromSeconds(at);
    }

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
        PlanFor(current, next);
        // It can't be opened: nothing to go into, until another song is prepared.
        if (_nextFailed is { Final: true })
        {
            (_flowPlan, _flowPlanReady) = (null, false);
            FlowMarker.Clear();
            return;
        }
        MeasureForFlow(current, AudioOf(current), isOpen: true);
        MeasureForFlow(next, NextAudioOf(next), _standby is { Ready: true } open && open.TrackId == next.Id);
        var now = CurrentTime;
        var aEnd = duration;
        var rate = PlayingRate(current);
        var edges = EdgesOf(current, next, aEnd);
        choice = _places.Held(pair, choice, edges, now, StartNeeds(current));
        // What was missed or put off was for the places before.
        if (_places.Changed)
        {
            (_flowRetries, _flowEarliest) = (0, null);
            _flowFallback.Clear();
        }
        var made = PlanFromHere(current, next, choice, edges, now);
        MeasurePlaces(current, next, choice);
        // The next song opens on the other player in time for the transition (75 s ahead, more for an early one).
        var openLead = Math.Max(75, CrossfadeDuration + 10);
        if (made is { Plan: var early }) openLead = Math.Max(openLead, (aEnd - early.OutStart) / rate + 15);
        OpenStandbyIfDue(next, remaining, OpenLead(openLead));
        if (made is not { } chosen)
        {
            if (_flowPlan is not null) Log.Info($"flow: {PairTitles(current, next, _nextRepeats)}: no transition");
            (_flowPlan, _flowPlanReady) = (null, false);
            FlowMarker.Clear();
            return;
        }
        var (plan, ready, _) = chosen;
        var gridA = choice.OutAt is null ? FlowAnalyzer?.Cached(AudioOf(current))?.Tail : _around?.A.Info.Place;
        var gridB = choice.InAt is null ? FlowAnalyzer?.Cached(NextAudioOf(next))?.Intro : _around?.B.Info.Place;
        _flowOnBeat = FlowMender.OnBeat(plan, rate, gridA, gridB);
        if (_flowPlan is not { } before || before.Style != plan.Style || Math.Abs(before.OutStart - plan.OutStart) > 0.5
            || Math.Abs(before.InStart - plan.InStart) > 0.01 || ready != _flowPlanReady)
        {
            Log.Info(FormattableString.Invariant($"flow: {PairTitles(current, next, _nextRepeats)}: {WayOf(plan)} at {plan.OutStart:F2} s, {plan.Beats} beats, tempo ×{plan.Rate:F3}, in at {plan.InStart:F2} s (A {FlowAnalyzer.Describe(gridA)}, B {FlowAnalyzer.Describe(gridB)}){(choice.HasPlace ? ", at the chosen place" : "")}{(ready ? "" : ", next song still being measured")}{(plan.Why is { } why ? $"; why: {why}" : "")}"));
            Log.Info($"flow: planned {FlowPlanner.Trace(plan, edges.EndFor(choice), FlowAnalyzer?.Cached(AudioOf(current)), FlowAnalyzer?.Cached(NextAudioOf(next)), choice)}; A {FlowAnalyzer?.Origin(AudioOf(current))}, B {FlowAnalyzer?.Origin(NextAudioOf(next))}");
        }
        (_flowPlan, _flowPlanReady) = (plan, ready);
        if (IsShown(chosen, current, next)) FlowMarker.Set(FlowMark.Of(plan, current.Id, next.Id, rate, IsOwnPair(current, next)));
        else FlowMarker.Clear();
        CueAtPlace(plan, choice, ready);
        if (!ready || _standby is not { Ready: true } standby || standby.TrackId != next.Id) return;
        var lead = (plan.OutStart - now) / rate;
        // A filter may close over some bars before the next song comes in.
        if (lead > Math.Max(3 + Math.Max(MaxRunUp, RunUp), (plan.OutStart - plan.LeadStart) / rate + 0.5)) return;
        StartFlow(plan.LeadingFrom(now), standby, current, IsOwnPair(current, next));
    }

    /// <summary><see cref="MakeFlowPlan"/>, planned anew when its start can't be made any more from here.</summary>
    /// <param name="choice">With the places that hold now.</param>
    private (FlowPlan Plan, bool Ready, bool Fallback)? PlanFromHere(Track current, Track next, TransitionChoice choice, FlowEdges edges, double now)
    {
        var rate = PlayingRate(current);
        var aEnd = edges.EndA;
        var made = MakeFlowPlan(current, next, choice, edges, now);
        // At a chosen place or not at all (PlaceWatch says when it is too late for it), never on a later bar.
        if (choice.OutAt is not null) return made;
        // A plain fade can still be made by the clock at the last moment; everything else needs its run-up.
        var tooLate = made is { Plan.Style: not TransitionStyle.Fade } && FlowHost.EffectsAvailable ? (RunUp + 0.15) * rate : -0.25;
        if (made is not { Plan: var missed } || missed.OutStart - now > tooLate) return made;
        // Missed (a seek past it, the next song measured or opened too late, a start that came too late): a later
        // bar from here, or a short fade over what is left, never a mark the song has already passed. A miss because
        // the next song wasn't open and ready goes straight to the fade at the end (a later bar would likely be
        // missed the same way, and the mark would hop along the bar); missed again for that, there is no transition.
        if (_standby is { Ready: true } open && open.TrackId == next.Id)
        {
            _flowEarliest = now + Notice * rate;
        }
        else
        {
            _flowRetries = Math.Max(_flowRetries + 1, 2);
            _flowEarliest = _flowRetries > 2 ? aEnd : now + Notice * rate;
        }
        made = MakeFlowPlan(current, next, choice, edges, now);
        Log.Info(FormattableString.Invariant($"flow: {PairTitles(current, next, _nextRepeats)}: the start at {missed.OutStart:F2} s was missed (now {now:F2} s): ")
                 + (made is { Plan: var later } ? FormattableString.Invariant($"{WayOf(later)} at {later.OutStart:F2} s instead")
                    : _flowRetries == 2 && !IsOpen(next) ? "a fade once the next song is open" : "no time left, no transition"));
        return made;
    }

    /// <summary>The transition as far as it can be known now, and whether it may start (the next song's beat known, or
    /// known not to be measurable, or no time left to wait for it). Null: nothing to show yet, or no time left at all.</summary>
    private (FlowPlan Plan, bool Ready, bool Fallback)? MakeFlowPlan(Track current, Track next, TransitionChoice choice, FlowEdges edges, double now)
    {
        _around = null;
        if (FlowAnalyzer is not { } analyzer) return null;
        var aEnd = edges.EndA;
        FlowInfo infoA;
        var (audioA, audioB) = (AudioOf(current), NextAudioOf(next));
        if (analyzer.Cached(audioA) is { } measured) infoA = measured;
        else if (analyzer.HasFailed(current, audioA)) infoA = FlowPlanner.Unmeasured;
        // Still measuring this song: nothing to show yet; near its end, planned without its beat. A chosen place is known
        // already, and may be so early that the next song has to open now.
        else if (aEnd - now > 8 && choice.OutAt is null) return null;
        else infoA = FlowPlanner.Unmeasured;
        var effects = FlowHost.EffectsAvailable;
        var (rateA, rateB) = (PlayingRate(current), RateOf(next));
        // (before the songs are cut to where the listener set them to start and end: the beat at a place counts in them too)
        var placeA = analyzer.At(infoA, audioA, choice.OutAt / 1000.0, leaving: true, Duration, StreamOf(current));
        infoA = (placeA.Info with { Sung = Sung?.Invoke(current) }).EndingAt(OwnEnd(Duration));
        // The next song where it starts without a beat to come in on (the start set for it, Skip Silence: its first sound).
        var ownIn = OwnStart(next, _standby is { Ready: true } open && open.TrackId == next.Id ? open.Duration : next.Duration);
        var plainIn = ownIn ?? (Style.SkipSilence ? Silence?.Cached(audioB)?.IntroSkip ?? 0 : 0);
        var unmeasuredB = new FlowInfo { Lead = plainIn };
        var knownB = analyzer.Cached(audioB);
        var placeB = analyzer.At(knownB ?? unmeasuredB, audioB, choice.InAt / 1000.0, leaving: false, LengthOf(next),
            _streams[1 - _active] is { } other && other.TrackId == next.Id ? other.Stream : null);
        var infoB = knownB is not null ? (placeB.Info with { Sung = Sung?.Invoke(next) }).StartingAt(ownIn) : placeB.Info;
        // Needs no run-up, so also what is left when the song was moved to its last seconds.
        FlowPlan? Fallback() => _flowRetries > 2 ? null : _flowFallback.Plan(aEnd, now, choice.InAt / 1000.0 ?? plainIn, rateA, rateB, IsOpen(next), choice, infoA, infoB);
        // Its beat couldn't be met twice: a fade.
        if (_flowRetries >= 2) return Fallback() is { } fade ? (fade, true, true) : null;
        if (choice.HasPlace) _around = (placeA, placeB);
        // Automatic varies its ways by the ones it played last (UX-03); a transition someone moved or gave a length plays
        // as the editor showed it, and a song that repeats goes the same way each time round.
        var taste = Taste?.Invoke(choice);
        var repeats = current.Id == next.Id;
        FlowPlan? Make(double rate) => FlowTempo.Plan(infoA, infoB, aEnd, choice, effects, _flowEarliest, rate, rateB,
            FlowVariety.Shared.For(choice, repeats), taste, FlowVariety.Shared.BlendsFor(choice, repeats), edges);
        FlowPlan? plan;
        if (repeats)
        {
            // Planned at the song's own tempo: the one a round came in at is a hair off it, and only moves the next one's. A tempo
            // picked for the transition counts against the song's own, whatever this round still plays at.
            var own = RateOf(current);
            plan = _repeatPlan.Plan(new RepeatPlan.Basis(audioA == audioB ? audioA : $"{audioA}>{audioB}", choice, taste, effects, own, ownIn, OwnEnd(Duration),
                    placeA.Stretch, placeB.Stretch), infoA, aEnd,
                _flowEarliest is null && _flowRetries == 0, () => Make(own),
                choice.HasPlace ? (choice.OutAt is null ? infoA.Tail is not null : placeA.IsSettled) && (choice.InAt is null ? infoA.Intro is not null : placeB.IsSettled) : null);
            if (plan is { RunsFree: false } && own > 0 && rateA != own) plan = plan with { Rate = plan.Rate * (rateA / own) };
        }
        else plan = Make(rateA);
        var isFallback = plan is null;
        plan ??= Fallback();
        if (plan is null) return null;
        // Measured, or known not to be measurable: it may start. Still being measured: where the transition leaves this
        // song is known already (the next song only decides how it comes in), so it is marked; too close to wait for
        // its beat any longer, it goes ahead with what is known. At a chosen place the beat there counts, by time without it.
        var isMeasured = (knownB is not null || analyzer.HasFailed(next, audioB)) && placeA.IsReady && placeB.IsReady
            && (choice.OutAt is null || analyzer.Cached(audioA) is not null || analyzer.HasFailed(current, audioA));
        var ready = isMeasured || (plan.OutStart - now) / rateA <= 3.5 + Math.Max(MaxRunUp, RunUp);
        return (plan, ready, isFallback);
    }

    /// <summary>Two songs as a transition between them is planned here, for the editor.</summary>
    /// <param name="infoA">Null: it can't be measured.</param>
    internal FlowPair PairFor(Track a, Track b, FlowInfo? infoA, FlowInfo? infoB)
    {
        // The end the player plans with when it gets there: shifts are counted back from it.
        var length = (_track?.Id == a.Id ? Duration : null) ?? FlowAnalyzer?.LengthOf(FlowAnalyzer.Key(a)) ?? infoA?.Length ?? a.Duration;
        var ownEnd = AdjustmentOf(a).Trim.FittedTo(length).End ?? LoopedUploads.Shared.Pass(Expected(a));
        double EndAt(double? length) => ownEnd ?? (Style.SkipSilence && Silence?.Cached(a)?.EndTime(length) is { } quiet ? Math.Min(length ?? 0, quiet) : length ?? 0);
        var lengthB = infoB?.Length ?? b.Duration;
        var ownIn = OwnStart(b, lengthB);
        var plainIn = ownIn ?? (Style.SkipSilence ? Silence?.Cached(b)?.IntroSkip ?? 0 : 0);
        var (rawA, rawB) = (infoA ?? FlowPlanner.Unmeasured, infoB ?? new FlowInfo { Lead = plainIn });
        var streamA = StreamFor(a);
        var edges = new FlowEdges(OwnStart(a, length) ?? 0, EndAt(length), ownIn ?? 0,
            lengthB is { } whole ? AdjustmentOf(b).Trim.FittedTo(whole).End ?? Math.Min(whole, LoopedUploads.Shared.Pass(Expected(b)) ?? whole) : null, a.Id == b.Id,
            MovedLength(a, streamA, length) is { } moved ? EndAt(moved) : null);
        return new FlowPair(new((rawA with { Sung = Sung?.Invoke(a) }).EndingAt(ownEnd), rawA, Expected(a), length) { Stream = streamA },
            new(infoB is null ? rawB : (rawB with { Sung = Sung?.Invoke(b) }).StartingAt(ownIn), rawB, Expected(b), lengthB) { Stream = StreamFor(b) },
            edges, plainIn, AdjustmentOf(a).Tempo, AdjustmentOf(b).Tempo);
    }

    /// <summary>The stream there is of a song already: a player has it open, or it was measured from it. Null: none.</summary>
    internal PlayableStream? StreamFor(Track track) =>
        ((PlayableStream?[])[StreamOf(track), _streams[1 - _active] is { } other && other.TrackId == track.Id ? other.Stream : null, App.Services.FlowDecoder.StreamOf(track)])
            .FirstOrDefault(s => s is not null && IdOf(track, s) == Expected(track));

    /// <summary>How loud the editor's preview plays a song: as here.</summary>
    internal double PreviewLevel(Track track, PlayableStream stream) => Loudness.PlayerVolume(_volume, LoudnessOf(track, stream), _normalizationEnabled, 1);

    /// <summary>A plan's way for the log.</summary>
    internal static string WayOf(FlowPlan plan) => plan.Score?.Blend.RawValue() ?? plan.Recipe?.RawValue() ?? plan.Style.RawValue();

    /// <summary>Opens the next song on the other player once it is due (<paramref name="lead"/> seconds before the end).
    /// One try per song; after a failure another after <see cref="StandbyRetry"/>, unless it was final. Not while a crossfade or a transition
    /// still plays on the other player (a short song, Repeat One's song coming in again): it would be dropped there.</summary>
    private void OpenStandbyIfDue(Track next, double remaining, double lead)
    {
        if (OpenedBeforeSaved(next, remaining))
        {
            Log.Info($"engine: {next.Title} is saved now, opening it from its file");
            _reopenedFor = next.Id;
            DropStandby();
        }
        if (_standby is not null || _standbyFor == next.Id || remaining > lead || _tempoReturn is not null || DateTime.UtcNow < _standbyRetryAt
            || _fade?.Outgoing is not null || _flowRun is not null || _nextFailed is { Final: true }) return;
        _standbyFor = next.Id;
        _ = OpenStandby(next);
    }

    /// <summary>Whether the next song was opened over the network and is on this PC by now (Keep Played Songs fetches it
    /// while this one plays). Its connection has waited unused since, and may not come back in time for the transition.
    /// Not shortly before that, and once per song (a file that can't be used is streamed again).</summary>
    private bool OpenedBeforeSaved(Track next, double remaining) =>
        _standby is { Ready: true, FromFile: false } open && open.TrackId == next.Id && _reopenedFor != next.Id && _fade?.Outgoing is null && _flowRun is null
        && Math.Min(remaining, _flowPlan is { } plan ? plan.OutStart - CurrentTime : remaining) > 15 && IsSaved?.Invoke(next) == true;

    private string? _reopenedFor;

    /// <summary>Whether a song's audio is on this PC (downloaded, or kept after it played).</summary>
    public Func<Track, bool>? IsSaved { get; set; }

    /// <summary>Starts the next song (silently, <see cref="MaxRunUp"/> early where it can) so that it reaches
    /// <see cref="FlowPlan.InStart"/> when this one reaches <see cref="FlowPlan.OutStart"/>.</summary>
    private async void StartFlow(FlowPlan plan, Standby standby, Track from, bool isOwn)
    {
        var a = Active;
        var b = Other;
        if (!ReferenceEquals(b.Source, standby.Item)) return;
        plan = plan with { Rate = FlowTempo.Playable(plan.Rate) };
        // As much of B as can play before its planned beat, up to MaxRunUp of A's time; what is missing to a full run-up is
        // made up by holding its sound back.
        var rateA = PlayingRate(from);
        var runUp = Math.Min(MaxRunUp, plan.InStart / plan.Rate);
        var byPlace = FlowHost.EffectsAvailable && (plan.OutStart - Sounding(_active)) / rateA > RunUp + 0.1;
        var early = byPlace ? Math.Max(StartEarly, RunUp - runUp) : 0;
        // By the clock only the volumes can be moved.
        if (!byPlace && plan.Score is { } score) plan = plan with { Score = score.VolumeOnly };
        var run = new FlowRun(plan, a, b, _active, 1 - _active, standby, from) { RateA = rateA, IsOwn = isOwn, Early = early, SetRight = !byPlace, ByPlace = byPlace };
        _flowRun = run;
        var token = run.Cancel.Token;
        try
        {
            b.Volume = 0;
            var (controlA, controlB) = (FlowHost.Control(run.SlotA), FlowHost.Control(run.SlotB));
            controlB.HoldBack(early * plan.Rate);
            // This song may still be catching up after its own transition, 4 ms a second and more: not under the next one.
            controlA.StopDelayFall();
            if (byPlace)
            {
                // Until it is certain that the next song comes, this one goes on as it is.
                controlA.Mix = at => at < plan.OutStart || run.Goes ? plan.AtA(at) : FlowFX.Neutral;
                controlB.Mix = at => plan.AtB(at, rateA);
                // Both songs are listened to as they come out of their effects: where the two would leave a hole, the next
                // one is turned up a little (BUG-01).
                var listener = new FlowListener(plan, rateA, Balance(run.SlotA, run.SlotB, plan));
                var limits = plan.Score is not null;
                controlA.Hearing = new FlowHearing(listener, false, limits);
                controlB.Hearing = new FlowHearing(listener, true, limits);
                if (_flowOnBeat) run.Mender = new FlowMender(plan, rateA, controlA, controlB);
            }
            else
            {
                controlB.Set(plan.Fx(0).B);
                if (plan.LeadBeats > 0) _flowTimer.Start();
            }
            // (By as much further in as it will sound behind its place.)
            var bFrom = Math.Max(0, plan.InStart - runUp * plan.Rate) + FlowTempo.Behind(plan.Rate);
            run.StartedAt = bFrom;
            // This song as fast as its player really goes: told one rate, MediaPlayer has been seen to keep the one before.
            // The next one goes as much faster or slower, so that the two stay on one beat.
            var off = PaceOff(run.SlotA);
            var told = a.PlaybackSession.PlaybackRate;
            run.PaceA = _pace[run.SlotA].Rate;
            if (off != 1)
                Log.Info(FormattableString.Invariant($"flow: this song plays at ×{told * off:F4}, told ×{told:F4}: the next one ×{plan.Rate * off:F4} instead of ×{plan.Rate:F4}"));
            b.PlaybackSession.PlaybackRate = FlowTempo.Playable(plan.Rate * off);
            await SeekAsync(b, bFrom, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_flowRun, run) || !_wantsToPlay) return;
            // When A reaches the moment B has to start (its own rate: it may still be easing back from a bend).
            var aRate = Math.Max(0.1, a.PlaybackSession.PlaybackRate * off);
            var target = (plan.OutStart - (runUp + early) * run.RateA - Sounding(run.SlotA)) / aRate - _startLatency;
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
            Log.Info(FormattableString.Invariant($"flow: next song running silently {runUp + early:F2} s ahead of the mix, as planned, at {bFrom:F2} s (×{plan.Rate:F3}), start latency guess {_startLatency * 1000:F0} ms; this song ×{told:F4}, measured {(run.PaceA is { } pace ? pace.ToString("F4", System.Globalization.CultureInfo.InvariantCulture) : "not yet")}"));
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
            // Not again for these two songs: the song plays out and the next one follows as without Flow. Repeat One's
            // song tries again on its next round.
            (_flowFailedFor, _flowFailedRepeats) = (FlowSettings.PairKey(from.Id, standby.TrackId), _nextRepeats);
        }
    }

    /// <summary>The round of Repeat One's song whose transition into itself failed to start is over (it ended, or went
    /// into its start anyway): the next round tries again, and starts missed in this one don't count.</summary>
    private void ForgetRepeatFlowFailure()
    {
        (_flowRetries, _flowEarliest) = (0, null);
        _flowFallback.Clear();
        if (_flowFailedRepeats) (_flowFailedFor, _flowFailedRepeats) = (null, false);
    }

    internal static async Task SeekAsync(MediaPlayer player, double seconds, CancellationToken ct)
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
        if (_flowRun is not { } run || !run.Started && run.Plan.LeadBeats == 0)
        {
            _flowTimer.Stop();
            return;
        }
        var plan = run.Plan;
        var aPos = Sounding(run.SlotA);
        var t = aPos - plan.OutStart;
        if (!run.Started)
        {
            FlowHost.Control(run.SlotA).Set(plan.Before(t));
            return;
        }
        Measure(run, t);
        var bPos = Sounding(run.SlotB);
        if (run.ByPlace && !run.Goes)
        {
            // The effect is about to reach the place where this song begins to go: now or never. The next song has to play,
            // and to be on its beat.
            var left = -t / run.RateA - FlowHost.Control(run.SlotA).Ahead(run.A.PlaybackSession.Position.TotalSeconds) / run.RateA;
            var ready = run.SetRight && run.B.PlaybackSession.PlaybackState == MediaPlaybackState.Playing && Math.Abs(run.Error ?? 1) <= MaxOffBeat;
            if (ready) run.Goes = true;
            else if (left < 0.05)
            {
                AbandonFlowStart(run, $"the next song isn't on its beat in time ({run.B.PlaybackSession.PlaybackState}, {(run.Error ?? double.NaN) * 1000:F0} ms)");
                return;
            }
        }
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
            if (playing && (!fade || run.B.PlaybackSession.Position.TotalSeconds > run.StartedAt + 0.01))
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
        if (run.ByPlace)
        {
            // The effect does the rest. The next song is let through just before it comes in: what its player had ready
            // when it was opened knows nothing of the mix.
            KeepTogether(run, t);
            run.A.Volume = Level(run.SlotA, run.Mender?.VolumeA ?? 1);
            run.B.Volume = t < -0.15 ? 0 : Level(run.SlotB, run.Mender?.VolumeB ?? 1);
            if (run.Begun) WatchEnd(run, t, aPos);
            return;
        }
        // A fade that waited takes what is left of its time, from its start.
        var (fa, fb) = plan.Fx(Math.Max(0, run.Waited > 0 ? (t - run.Waited) * plan.Length / (plan.Length - run.Waited) : t));
        if (!run.Begun)
        {
            // Still before the beat: A as it is, or its filter closing already; B silent.
            fa = plan.Before(t);
            fb.Gain = 0;
        }
        run.A.Volume = Level(run.SlotA, fa.Gain);
        run.B.Volume = Level(run.SlotB, fb.Gain);
        FlowHost.Control(run.SlotA).Set(fa);
        FlowHost.Control(run.SlotB).Set(fb);
        if (run.Begun) WatchEnd(run, t, aPos);
    }

    /// <summary>A player that was held up for a moment while both songs are heard leaves their beats apart to the end: they are
    /// brought back together (<see cref="FlowMender"/>).</summary>
    private static void KeepTogether(FlowRun run, double t)
    {
        if (run.Mender is not { } mender || !run.Begun || t >= run.Plan.Length) return;
        var (a, b) = (run.A.PlaybackSession, run.B.PlaybackSession);
        if (a.PlaybackState != MediaPlaybackState.Playing || b.PlaybackState != MediaPlaybackState.Playing) return;
        if (mender.Step(run.Clock.Elapsed.TotalSeconds, a.Position.TotalSeconds, b.Position.TotalSeconds, run.Off) is { } what) Log.Info($"flow: {what}");
    }

    private void WatchEnd(FlowRun run, double t, double aPos)
    {
        // A has gone quiet (its end came first, or it stopped): the transition is over.
        var elapsed = run.Clock.Elapsed.TotalSeconds;
        if (Math.Abs(aPos - run.LastA) > 0.0005)
        {
            run.LastA = aPos;
            run.AStillSince = elapsed;
        }
        var aStopped = elapsed - run.AStillSince > 0.3;
        // The new song too: both were paused from outside (the audio device went away). As with a pause here, the new song
        // is taken out of the transition, at its own tempo.
        if (aStopped && run.B.PlaybackSession.PlaybackState == MediaPlaybackState.Paused)
        {
            FinishFlow("paused from outside", transport: true);
            return;
        }
        if (t >= run.Plan.Length || aStopped) FinishFlow(aStopped ? "the last song stopped" : null);
    }

    /// <summary>How far B is from where the plan wants it (logged twice a second; the first reading teaches the start
    /// delay). B started early: its sound is held back by exactly what its position is ahead. Nothing else is corrected: a
    /// rate change would hold B up (see the class).</summary>
    private static void Measure(FlowRun run, double t)
    {
        var plan = run.Plan;
        var elapsed = run.Clock.Elapsed.TotalSeconds;
        // Its position means nothing until it plays.
        if (elapsed < 0.15 || run.B.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) return;
        var control = FlowHost.Control(run.SlotB);
        var expected = plan.InStart + t / run.RateA * plan.Rate;
        var at = run.B.PlaybackSession.Position.TotalSeconds;
        var position = at - FlowTempo.Behind(run.B.PlaybackSession.PlaybackRate);
        var bPos = position - control.DelayAt(at);
        var error = (expected - bPos) / plan.Rate;
        run.Off = error;
        if (run.FirstError is null)
        {
            run.FirstError = error;
            // A late start shows as B behind: the next one starts that much earlier (only from a start that was made on
            // time: one made late says nothing about the delay).
            if (run.OnTime) _startLatency = Math.Clamp(_startLatency + 0.7 * error, 0, 0.3);
            run.Error = error;
        }
        else run.Error = run.Error!.Value * 0.7 + error * 0.3;
        if (!run.SetRight && !run.Begun)
        {
            // The positions tremble by a few milliseconds: the middle of some readings.
            run.Ahead.Add(position - expected);
            if (elapsed > 0.45 && run.Ahead.Count >= 12 || t > -0.2 && run.Ahead.Count >= 3)
            {
                run.Ahead.Sort();
                var ahead = run.Ahead[run.Ahead.Count / 2];
                run.SetRight = true;
                control.HoldBack(ahead);
                Log.Info(FormattableString.Invariant($"flow: the next song's sound is held back {ahead / plan.Rate * 1000:F0} ms to meet the beat ({(ahead / plan.Rate - run.Early) * 1000:+0;-0} ms from what was expected){(FlowTempo.Behind(run.B.PlaybackSession.PlaybackRate) is > 0 and var behind ? $", {behind / plan.Rate * 1000:F0} ms less because it plays bent" : "")}"));
                (bPos, error) = (position - control.Delay, (expected - position + control.Delay) / plan.Rate);
                run.Error = error;
            }
        }
        if (run.Begun)
        {
            run.HeardSamples++;
            run.HeardSum += Math.Abs(error);
            run.MaxHeardError = Math.Max(run.MaxHeardError, Math.Abs(error));
        }
        if (elapsed - run.LastLog < 0.5) return;
        run.LastLog = elapsed;
        Log.Info(FormattableString.Invariant($"flow: t {t:+0.00;-0.00} s, A {plan.OutStart + t:F3}, B {bPos:F3} (wanted {expected:F3}), off by {error * 1000:+0;-0} ms"));
    }

    /// <summary>The planned beat: B is the current song now, A plays out under it, and the controller moves on.</summary>
    private void BeginFlow(FlowRun run, double bPos)
    {
        run.Begun = true;
        run.ErrorAtStart = run.Error;
        run.OutgoingSource = _source;
        _active = run.SlotB;
        (_standby, _standbyFor, _cuedAt) = (null, null, null);
        _source = run.Standby.Source;
        _item = run.Standby.Item;
        var (finished, repeats) = (_track, _nextRepeats);
        _track = _next;
        _next = null;
        _nextRepeats = false;
        ForgetRepeatFlowFailure();
        _handedOffTrackId = run.Standby.TrackId;
        _handedOffItself = repeats;
        Duration = run.Standby.Duration;
        CurrentTime = bPos;
        // From where it was started, not from where it is: it may have jumped to its end a moment ago.
        Ran(run.StartedAt);
        _ended = false;
        // It is playing (checked by the caller). Skip Silence: where the new song's quiet ending starts, not the last
        // one's (which would end the new song at the old one's end).
        _heardPlaying = true;
        _silence = Style.SkipSilence && _track is { } incoming ? Silence?.Cached(AudioOf(incoming)) : null;
        _pastOwnEnd = false;
        run.LastA = Sounding(run.SlotA);
        run.AStillSince = run.Clock.Elapsed.TotalSeconds;
        // The new song is the current one: the mark is where it comes in now.
        if (_track is { } came) FlowMarker.Set(FlowMark.Of(run.Plan, run.From.Id, came.Id, run.RateA, run.IsOwn) with { Begun = true });
        // What Automatic played, for it to vary the next ones (UX-03); a song that repeats always goes the same way.
        if (run.From.Id != _track?.Id) FlowVariety.Shared.Played(run.Plan);
        Log.Info(FormattableString.Invariant($"flow: began {WayOf(run.Plan)}, {PairTitles(finished, _track, repeats)}, at A {run.LastA:F3} s (planned {run.Plan.OutStart:F3}), B {bPos:F3} s (planned {run.Plan.InStart:F3}), off by {(run.Error ?? double.NaN) * 1000:+0;-0} ms"));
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
        FlowHost.Control(run.SlotA).Clear();
        var controlB = FlowHost.Control(run.SlotB);
        controlB.CallOffJump();
        var lift = controlB.Hearing?.Listener;
        controlB.Set(FlowFX.Neutral);
        if (why is null)
        {
            controlB.Mix = null;
            // (Flow Experimental listens on for the two seconds after: `FlowListener.Carries`.)
            if (run.Plan.Score is null) controlB.Hearing = null;
        }
        if (transport)
        {
            // Cut short: the effect has mixed the next second already. Taken back with a seek in place, and the song goes
            // from how it sounded there to as it is.
            var here = Heard(run.SlotB);
            var now = run.Plan.AtB(here, run.RateA);
            if (run.ByPlace) controlB.Glide(now with { Gain = now.Gain * (lift?.LiftB(here) ?? 1) });
            else controlB.Clear();
            if (run.ByPlace) run.B.PlaybackSession.Position = TimeSpan.FromSeconds(here);
        }
        if (transport && !run.ByPlace) GlideVolume(run.SlotB, run.Plan.AtB(Heard(run.SlotB), run.RateA).Gain);
        else run.B.Volume = Level(run.SlotB);
        var heard = run.HeardSamples > 0 ? run.HeardSum / run.HeardSamples : double.NaN;
        Log.Info(FormattableString.Invariant($"flow: transition done{(why is null ? "" : $" ({why})")}: volume {run.B.Volume:F2}, rate ×{run.B.PlaybackSession.PlaybackRate:F4}; beat offset at the start {(run.ErrorAtStart ?? double.NaN) * 1000:+0;-0} ms, while heard mean {heard * 1000:F1} ms, max {run.MaxHeardError * 1000:F1} ms{(run.Mender is { Mended: > 0 and var mended } ? $", brought together {mended} time(s)" : "")}"));
        // Back to its own tempo (and pitch: the listener may have changed either while both songs played). Changed on the
        // player that sounds it would be silent for a moment (see the class); a pause, a seek or a new song hides that.
        var own = RateOf(run.Standby.Track);
        var bent = run.B.PlaybackSession.PlaybackRate;
        if ((bent != own || controlB.Delay > 0.3) && !transport && _wantsToPlay)
        {
            if (controlB.Delay <= 0.3 && Math.Abs(bent / own - 1) < KeptBend)
            {
                // Under 1 % off: it keeps the tempo it came in at (see _keptBend), its pitch its own.
                _keptBend = (run.SlotB, run.Standby.Track.Id, bent);
                PitchHost.Set(run.SlotB, AdjustmentOf(run.Standby.Track).Tempo);
                Log.Info(FormattableString.Invariant($"flow: keeps the tempo it came in at, ×{bent:F4} (its own ×{own:F4}), until it ends"));
                controlB.LetDelayFall();
                WatchSoundAfterFlow(run.SlotB);
                CheckPace(run.SlotB, run.Standby.Track);
                return;
            }
            ReturnToOwnTempo(run.Standby.Track);
            return;
        }
        ApplyTempo(run.SlotB, run.Standby.Track);
        controlB.LetDelayFall();
        WatchSoundAfterFlow(run.SlotB);
        CheckPace(run.SlotB, run.Standby.Track);
    }

    /// <summary>Cut short while the volumes were moved by the clock: up to its own over about 80 ms.</summary>
    private async void GlideVolume(int slot, double from)
    {
        var item = _item;
        for (var i = 1; i <= 5; i++)
        {
            _players[slot].Volume = Level(slot, (float)(from + (1 - from) * i / 5));
            if (i == 5) return;
            await Task.Delay(16);
            if (_active != slot || !ReferenceEquals(_item, item) || _fade is not null || _flowRun is not null) return;
        }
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
        // The song stops here: its way back to itself (FlowFXControl.Glide) would be the next one's first moment on this player.
        FlowHost.Control(_active).Clear();
        CancelTempoReturn(apply: false);
        _soundWatch?.Cancel();
        _soundWatch = null;
        _flowPlanFor = null;
        _measuresPlaces.Cancel();
        FlowMarker.Clear();
    }

    /// <summary>A start that can't go ahead on its beat: called off, and a later bar planned (after two, a fade).</summary>
    private void AbandonFlowStart(FlowRun run, string why)
    {
        if (!ReferenceEquals(_flowRun, run) || run.Begun) return;
        if (_places.Pass(CurrentTime))
        {
            CancelFlowStart(why);
            return;
        }
        CancelFlowStart(why + ", planning a later bar");
        _flowEarliest = CurrentTime + Notice * run.RateA;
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
        _cuedAt = null;
        if (ReferenceEquals(run.B.Source, run.Standby.Item))
            run.B.PlaybackSession.Position = TimeSpan.FromSeconds(OwnStart(run.Standby.Track, run.Standby.Duration) ?? 0);
        FlowHost.Control(run.SlotB).Clear();
        // This song may lie behind its position itself (it came in with a transition not long ago): only its mix goes.
        FlowHost.Control(run.SlotA).Mix = null;
        FlowHost.Control(run.SlotA).Hearing = null;
        FlowHost.Control(run.SlotA).Set(FlowFX.Neutral);
        FlowHost.Control(run.SlotA).LetDelayFall();
        var heard = Heard(run.SlotA);
        if (run.ByPlace && (run.Goes || run.Plan.LeadBeats > 0 && heard > run.Plan.LeadStart - 2))
        {
            // The effect has mixed the next second already: taken back with a seek in place.
            FlowHost.Control(run.SlotA).Clear();
            run.A.PlaybackSession.Position = TimeSpan.FromSeconds(heard);
        }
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
                if (playing && _fade is null && _tempoReturn is null && player.Volume < Level(slot) * 0.99)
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
                    var here = Heard(slot);
                    control.Clear();
                    player.PlaybackSession.Position = TimeSpan.FromSeconds(here);
                    last = control.RenderedBlocks;
                }
                else
                {
                    Log.Info("flow: still no sound after the transition: opening the song again");
                    var at = TimeSpan.FromSeconds(Heard(slot));
                    control.Clear();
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
