using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Track = OpenMusic.Core.Track;

namespace Songless.Droid.Playback;

/// <summary>
/// Flow: the next song blends into this one like a mix (the Windows app's MediaPlaybackEngine.Flow). Both songs are
/// measured, the planner says where they meet, and the next song is started about 2.5 s early behind silence, which is
/// then cut to the length that brings it in on the beat: exact to a few milliseconds, whatever the phone takes to start.
/// What the transition does to both songs is worked out by the place in each song (<see cref="SongSound.Mix"/>), so it
/// keeps to the beat even while the app itself is busy.
/// </summary>
public sealed partial class ExoEngine
{
    public FlowAnalyzer? Beats { get; set; }
    public Func<string, string?, TransitionChoice?>? Transition { get; set; }
    public Func<TransitionChoice, FlowTaste?>? Taste { get; set; }
    public Func<bool>? FlowWanted { get; set; }
    public Func<string, string?, bool>? HasOwnTransition { get; set; }
    public Func<string, string?, bool>? IsPairTransition { get; set; }
    public Func<bool>? FlowOnForContext { get; set; }
    public Func<bool>? AlbumInOrder { get; set; }
    public Func<Track, IReadOnlyList<SungLine>?>? Sung { get; set; }

    /// <summary>How long before the beat the next song is started, silently (s by the clock).</summary>
    private const double RunUp = 2.5;

    private FlowPlan? _flowPlan;
    private string? _flowPlanFor;
    private bool _flowPlanReady;
    /// <summary>After a missed start: the transition begins no sooner than this.</summary>
    private double? _flowEarliest;
    private int _flowRetries;
    /// <summary>Where the plain fade begins that takes the place of a transition that can't be met, and the end it was made for:
    /// set once, else it would move along ahead of the song and never begin.</summary>
    private (double Start, double End)? _fadeSet;
    private FlowRun? _flowRun;
    /// <summary>The places someone chose in the two songs, as far as they count now. One that was passed (a seek past it, a
    /// next song that wasn't there in time) leaves the transition to Flow, at the song's end.</summary>
    private readonly PlaceWatch _places = new() { Passed = () => Log.Info("flow: the chosen place was passed, Flow's own ending instead") };
    /// <summary>The pieces being measured around them, until another pair or place is wanted.</summary>
    private readonly Dictionary<(string Audio, double Start), CancellationTokenSource> _stretches = [];
    /// <summary>A song goes into itself the same way each time round.</summary>
    private readonly RepeatPlan _repeatPlan = new();
    /// <summary>The next song is the one that plays, whyever: Repeat One, Repeat All with one song, or twice in the queue. Its
    /// transition is always the same one and varies nothing (on every app). What else Repeat One does is
    /// <see cref="_nextRepeats"/>'s.</summary>
    private bool NextIsItself => _track is { } current && _next is { } next && RepeatTransition.IsRepeat(current.Id, next.Id);

    private sealed class FlowRun(FlowPlan plan, Deck a, Deck b, Track from, Track to, double rateA, bool atPlace, bool isOwn)
    {
        public FlowPlan Plan => plan;
        /// <summary>It starts at a place someone chose: there is no later bar for it.</summary>
        public bool AtPlace => atPlace;
        /// <summary>It was made for these two songs.</summary>
        public bool IsOwn => isOwn;
        public Deck A => a;
        public Deck B => b;
        public Track From => from;
        public Track To => to;
        /// <summary>The leaving song's own tempo.</summary>
        public double RateA => rateA;
        /// <summary>The next song plays, silently or not.</summary>
        public bool Started { get; set; }
        /// <summary>The transition is heard: the next song is the one that plays.</summary>
        public bool Begun { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        public DateTime StillSince { get; set; } = DateTime.UtcNow;
        public double LastA { get; set; } = -1;
    }

    /// <summary>The id transitions are kept under: the song as listed (a stand-in plays under its original's id).</summary>
    public static string FlowId(Track track) => track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;

    private bool IsOwnPair(Track current, Track next) => IsPairTransition?.Invoke(FlowId(current), FlowId(next)) == true;

    /// <summary>Plans are made again on every tick (Flow's version and settings count from the next one on, a transition that
    /// runs keeps the plan it has); Flow turned off calls off a start that waits. In a pause no tick comes: what is shown
    /// is planned here.</summary>
    public void FlowChanged()
    {
        if (FlowWanted?.Invoke() != true) CancelFlowStart();
        ShowPlanInPause();
    }

    /// <summary>What is shown of the next transition while the song is paused, for all it rests on: Flow, the next song, the
    /// place in this one, its tempo, start and end. Planned as the next tick would.</summary>
    private void ShowPlanInPause()
    {
        if (_wants || !_opened || _flowRun is not null) return;
        FlowMark? mark = null;
        double? opens = null;
        if (!InTime && _track is { } current && _next is { } next && Duration is { } length && FlowTransition(current, next, _nextRepeats) is { } choice)
        {
            PlanFor(current, next);
            choice = Held(current, next, choice, EndOf(length), pausing: true);
            // A start this plan would have missed counts for nothing: what is picked next in the pause may begin later, and
            // Play plans from there anyway.
            var before = (_flowEarliest, _flowRetries, _fadeSet);
            if (choice.OutAt is not null) (_flowEarliest, _flowRetries) = (null, 0);
            var end = EndOf(length);
            if (PlanFromHere(current, next, choice, end, CurrentTime) is { } made)
            {
                if (Stands(next, made, CurrentTime, PaceOf(Active, current))) mark = FlowMark.Of(made.Plan, current.Id, next.Id, PaceOf(Active, current), IsOwnPair(current, next));
                opens = OpenLead(FlowLead(made.Plan, end, PaceOf(Active, current)));
            }
            (_flowEarliest, _flowRetries, _fadeSet) = before;
            // Near enough to its transition the next song is opened in the pause too, else nothing would be shown of it.
            if (opens is { } lead) OpenStandbyIfDue(next, (end - CurrentTime) / PaceOf(Active, current), lead);
        }
        FlowMarker.Mark = mark;
    }

    /// <summary>Another pair than the last one planned: nothing of that one's plan counts for it.</summary>
    private void PlanFor(Track current, Track next)
    {
        var pair = FlowSettings.PairKey(current.Id, next.Id);
        if (_flowPlanFor == pair) return;
        (_flowPlanFor, _flowPlan, _flowPlanReady, _flowEarliest, _flowRetries, _fadeSet) = (pair, null, false, null, 0, null);
        MeasurePlaces([]);
    }

    /// <summary><paramref name="choice"/> with the places that count from here.</summary>
    private TransitionChoice Held(Track current, Track next, TransitionChoice choice, double end, bool pausing = false) =>
        _places.Held(FlowSettings.PairKey(current.Id, next.Id), choice, EdgesOf(current, next, end), CurrentTime, StartNeeds * PaceOf(Active, current), pausing);

    /// <summary>What a start takes at least (s by the clock).</summary>
    private const double StartNeeds = 0.4;

    /// <summary>Where the two songs start and end as they play now.</summary>
    private FlowEdges EdgesOf(Track current, Track next, double end)
    {
        // As it is open, else as it is listed.
        var length = StandbyIs(next) ? Other.Length : next.Duration;
        double? endB = length is not { } whole ? null
            : AdjustmentOf(next).Trim.FittedTo(whole).End ?? Math.Min(whole, OpenMusic.Core.Support.LoopedUploads.Shared.Pass(NextAudioOf(next)) ?? whole);
        return new FlowEdges(OwnStart(current, Duration) ?? 0, end, OwnStart(next, length) ?? 0, endB, RepeatTransition.IsRepeat(current.Id, next.Id),
            MovesAreShared?.Invoke() == true && TransitionPlaces.MovedLength(Active.Stream?.Duration ?? current.Duration, Duration) is { } moved ? EndOf(moved) : null);
    }

    /// <summary>Whether transitions moved by beats may come from an iPhone (<see cref="TransitionPlaces.MovedLength"/>): this
    /// phone shares its library. Without that they were made here, and stay where they were played.</summary>
    public Func<bool>? MovesAreShared { get; set; }

    /// <summary>The song that is left, with the beat at the place chosen in it.</summary>
    private FlowPlace LeftAt(FlowAnalyzer beats, Track current, TransitionChoice choice)
    {
        var audio = AudioOf(current);
        var info = beats.Cached(audio) ?? FlowPlanner.Unmeasured;
        return beats.At(info, audio, choice.OutAt / 1000.0, true, info.Length ?? Duration, Active.Stream);
    }

    /// <summary>And the one that comes in.</summary>
    private FlowPlace EnteredAt(FlowAnalyzer beats, Track next, TransitionChoice choice)
    {
        var audio = NextAudioOf(next);
        var info = beats.Cached(audio) ?? FlowPlanner.Unmeasured;
        return beats.At(info, audio, choice.InAt / 1000.0, false, info.Length ?? next.Duration, StandbyIs(next) ? Other.Stream : null);
    }

    /// <summary>Has the beat at the chosen places measured, each from the link its player has open: nothing is looked up for
    /// it. (The next song's as soon as it is open.)</summary>
    private void MeasurePlaces(Track current, Track next, TransitionChoice choice)
    {
        if (Beats is not { } beats) return;
        List<(string, double, PlayableStream)> wanted = [];
        // Near the ending song's end and the next one's start its beat may be known in a moment, without a piece of its own.
        bool Waits(Track track, string audio, bool near) => near && beats.Cached(audio) is null && !beats.HasFailed(track, audio);
        if (choice.OutAt / 1000.0 is { } outAt && LeftAt(beats, current, choice) is { IsReady: false, Stretch: { } a } && Active.Stream is { } from
            && !Waits(current, AudioOf(current), outAt > Duration - FlowAnalyzer.TailPiece))
            wanted.Add((AudioOf(current), a, from));
        if (choice.InAt / 1000.0 is { } inAt && StandbyIs(next) && EnteredAt(beats, next, choice) is { IsReady: false, Stretch: { } b } && Other.Stream is { } to
            && !Waits(next, NextAudioOf(next), inAt <= 20))
            wanted.Add((NextAudioOf(next), b, to));
        MeasurePlaces(wanted);
    }

    private void MeasurePlaces(List<(string Audio, double Start, PlayableStream Stream)> wanted)
    {
        foreach (var (key, cancel) in _stretches.ToArray())
            if (!wanted.Exists(w => (w.Audio, w.Start) == key))
            {
                _stretches.Remove(key);
                cancel.Cancel();
            }
        foreach (var (audio, start, stream) in wanted)
            if (!_stretches.ContainsKey((audio, start))) Measure(audio, start, stream);

        async void Measure(string audio, double start, PlayableStream stream)
        {
            var cancel = _stretches[(audio, start)] = new CancellationTokenSource();
            // Known or not to be had: the next tick plans with it.
            try { await Beats!.StretchAsync(audio, stream, start, cancel.Token); }
            catch (OperationCanceledException) { }
            if (_stretches.GetValueOrDefault((audio, start)) == cancel) _stretches.Remove((audio, start));
        }
    }

    /// <summary>The transition from <paramref name="current"/> into <paramref name="next"/>, when Flow is wanted and one
    /// applies. Repeat One's song into itself (<paramref name="repeating"/>) is never kept together.</summary>
    private TransitionChoice? FlowTransition(Track current, Track next, bool repeating = false)
    {
        var (a, b) = (FlowId(current), FlowId(next));
        if (FlowWanted?.Invoke() != true || Transition?.Invoke(a, b) is not { } choice) return null;
        if (Style.KeepsTogether(current, next, AlbumInOrder?.Invoke() == true, repeating)
            && HasOwnTransition?.Invoke(a, b) != true && FlowOnForContext?.Invoke() != true)
            return null;
        return choice;
    }

    /// <param name="isOpen">A player has its audio open (<see cref="FlowAnalyzer.Wants"/>).</param>
    private void MeasureForFlow(Track track, string audioId, bool isOpen)
    {
        if (Beats is not { } beats || FlowWanted?.Invoke() != true || !beats.Wants(track, audioId, isOpen)) return;
        _ = beats.InfoAsync(track, detailed: true, audioId: audioId);
    }

    /// <summary>Every tick while a transition applies: both songs measured, the plan made again, the next song opened in
    /// time, and the start set off when the beat is near. A missed start moves to a later bar, or becomes a short
    /// fade.</summary>
    private void FlowTick(Track current, Track next, TransitionChoice choice, double end, double left)
    {
        if (_flowRun is not null) return;
        PlanFor(current, next);
        MeasureForFlow(current, AudioOf(current), isOpen: true);
        MeasureForFlow(next, NextAudioOf(next), StandbyIs(next));
        var now = CurrentTime;
        var rate = PaceOf(Active, current);
        choice = Held(current, next, choice, end);
        // What was missed at a place says nothing of Flow's own ending, and the other way round.
        if (_places.Changed) (_flowEarliest, _flowRetries, _fadeSet) = (null, 0, null);
        MeasurePlaces(current, next, choice);
        // A song that can't play has no transition (its beat "can't be measured" either: that must not make a plan ready).
        var made = _cannotPlay ? null : PlanFromHere(current, next, choice, end, now);
        OpenStandbyIfDue(next, left, OpenLead(FlowLead(made?.Plan, end, rate)));
        if (made is not { } chosen)
        {
            (_flowPlan, _flowPlanReady) = (null, false);
            StopLead();
            FlowMarker.Mark = null;
            return;
        }
        var (plan, ready, isFade) = chosen;
        // (The fade for a song that isn't open yet moves along with the song: said once it stands.)
        if ((_flowPlan?.SameTiming(plan) != true || ready != _flowPlanReady) && (!isFade || StandbyIs(next)))
        {
            Log.Info(FormattableString.Invariant($"flow: {PairTitles(current, next, _nextRepeats)}: {plan.Recipe?.RawValue() ?? plan.Score?.Blend.RawValue() ?? plan.Style.RawValue()} at {plan.OutStart:F2} s for {plan.Length:F2} s, tempo ×{plan.Rate:F3}, in at {plan.InStart:F2} s{(ready ? "" : ", next song still being measured")}{(plan.Why is { } why ? $"; why: {why}" : "")}"));
            Log.Info($"flow: planned {FlowPlanner.Trace(plan, EdgesOf(current, next, end).EndFor(choice), Beats?.Cached(AudioOf(current)), Beats?.Cached(NextAudioOf(next)), choice)}");
        }
        (_flowPlan, _flowPlanReady) = (plan, ready);
        FlowMarker.Mark = Stands(next, chosen, now, rate) ? FlowMark.Of(plan, current.Id, next.Id, rate, IsOwnPair(current, next)) : null;
        if (ready && StandbyIs(next) && (plan.OutStart - now) / rate <= RunUp + 0.3) StartFlow(plan.LeadingFrom(_flowLeads == plan.OutStart ? plan.LeadStart : now), current, next, rate, choice);
        else
        {
            Lead(plan, now);
            CueEntry(plan, ready && StandbyIs(next));
        }
    }

    /// <summary>Only a transition that will come is shown (<see cref="FlowMark.Stands"/>), in a pause too.</summary>
    private bool Stands(Track next, (FlowPlan Plan, bool Ready, bool IsFade) made, double now, double rate) =>
        FlowMark.Stands(StandbyIs(next), _openFailed, made.IsFade, (made.Plan.OutStart - now) / rate);

    /// <summary>How long before the song's end the next one is opened for a transition (s by the clock).</summary>
    private double FlowLead(FlowPlan? plan, double end, double rate) =>
        Math.Max(Math.Max(75, CrossfadeDuration + 10), plan is null ? 0 : (end - plan.OutStart) / rate + 15);

    /// <summary><see cref="PlanFlow"/>, planned anew when its start can't be made any more from here.</summary>
    private (FlowPlan Plan, bool Ready, bool IsFade)? PlanFromHere(Track current, Track next, TransitionChoice choice, double end, double now)
    {
        var rate = PaceOf(Active, current);
        // The run-up belongs to the transition: what begins sooner than that can't be met any more.
        var made = PlanFlow(current, next, choice, end, now);
        // (One at a chosen place is met, or it was passed: <see cref="Held"/>.)
        if (made is not { } missed || choice.OutAt is not null || (missed.Plan.OutStart - now) / rate >= StartNeeds) return made;
        // Not open yet: whenever it does open, there is time for a fade only.
        if (!StandbyIs(next)) _flowRetries = 2;
        else _flowRetries++;
        _flowEarliest = _flowRetries > 3 ? end : now + (RunUp + 0.5) * rate;
        return PlanFlow(current, next, choice, end, now);
    }

    /// <summary>The place the next song comes in at (<see cref="FlowPlan.InStart"/>) the next song was sent to ahead.</summary>
    private double? _cuedEntry;

    /// <summary>The next song waits at the place it comes in at, early (as the iPhone's cue): when its start is set off,
    /// that bit of it is loaded already, and it runs up in time.</summary>
    private void CueEntry(FlowPlan plan, bool ready)
    {
        if (!ready || _cuedEntry is { } cued && Math.Abs(cued - plan.InStart) < 0.01 || Other.IsPlaying) return;
        _cuedEntry = plan.InStart;
        if (Math.Abs(Other.Seconds - plan.InStart) > 0.05) Other.SeekTo(plan.InStart);
    }

    /// <summary>The most the next song may be off its beat when the transition begins (s, as Windows).</summary>
    private const double MaxOffBeat = 0.15;

    /// <summary>The start (<see cref="FlowPlan.OutStart"/>) this song's filter is closing towards already.</summary>
    private double? _flowLeads;

    /// <summary>A filter that closes over some bars before the next song comes in begins before the run-up does.</summary>
    private void Lead(FlowPlan plan, double now)
    {
        // The song is moving over to its second player (its tempo back): its sound is that one's for now.
        if (_tempoReturn is not null) return;
        if (plan.LeadBeats > 0 && now >= plan.LeadStart - 1 && now <= plan.LeadStart + 0.5 * plan.Beat)
        {
            (_flowLeads, _flowLeadFrom) = (plan.OutStart, plan.LeadStart);
            Active.Sound.Mix = at => plan.Before(at - plan.OutStart);
        }
        else if (_flowLeads is { } before && before != plan.OutStart) StopLead();
    }

    /// <summary>Where that filter begins.</summary>
    private double _flowLeadFrom;

    private void StopLead()
    {
        if (_flowLeads is null) return;
        _flowLeads = null;
        Active.Sound.Mix = null;
        // Worked out ahead with the filter in it already: taken back with a jump in place (see CancelFlowStart).
        if (Active.Sound.Position > _flowLeadFrom && _opened) Active.SeekTo(Active.Seconds);
    }

    /// <summary>The transition as far as it can be known now, whether it may start, and whether it is the plain
    /// fade that is left of a missed one.</summary>
    private (FlowPlan Plan, bool Ready, bool IsFade)? PlanFlow(Track current, Track next, TransitionChoice choice, double end, double now)
    {
        if (Beats is not { } beats) return null;
        var (audioA, audioB) = (AudioOf(current), NextAudioOf(next));
        // Still being measured: nothing to show yet; near its end, planned without its beat. A chosen place needs none to be
        // known.
        if (beats.Cached(audioA) is null && choice.OutAt is null && !beats.HasFailed(current, audioA) && end - now > 8) return null;
        var (left, entered) = (LeftAt(beats, current, choice), EnteredAt(beats, next, choice));
        var a = (left.Info with { Sung = Sung?.Invoke(current) }).EndingAt(OwnEnd(Duration));
        var (rateA, rateB) = (PaceOf(Active, current), RateOf(next));
        var ownIn = OwnStart(next, StandbyIs(next) ? Other.Length : next.Duration);
        var plainIn = ownIn ?? (Style.SkipSilence ? Silence?.Cached(audioB)?.IntroSkip ?? 0 : 0);
        var isKnownB = beats.Cached(audioB) is not null;
        var b = isKnownB ? (entered.Info with { Sung = Sung?.Invoke(next) }).StartingAt(ownIn) : new FlowInfo { Lead = plainIn, Place = entered.Info.Place };
        // Its beat couldn't be met twice, or can't be: a fade.
        if (_flowRetries >= 2 || !choice.HasPlace && (Active.LandedRoughly || StandbyIs(next) && Other.LandsRoughly)) return PlainFade();
        var taste = Taste?.Invoke(choice);
        // Automatic varies its ways by the ones it played last (UX-03); a song into itself doesn't.
        var repeats = RepeatTransition.IsRepeat(current.Id, next.Id);
        FlowPlan? Make() => FlowTempo.Plan(a, b, end, choice, true, _flowEarliest, rateA, rateB,
            FlowVariety.Shared.For(choice, repeats), taste, FlowVariety.Shared.BlendsFor(choice, repeats), EdgesOf(current, next, end));
        // The beats it needs: at the places, else at this song's end and the next one's start.
        bool? isKnown = !choice.HasPlace ? null
            : (choice.OutAt is not null ? left.IsReady : left.Info.Tail is not null) && (choice.InAt is not null ? entered.IsReady : entered.Info.Intro is not null);
        // Planned once at the song's own tempo, and the same every round.
        var plan = (!repeats ? Make() : _repeatPlan.Plan(new RepeatPlan.Basis(audioA == audioB ? audioA : $"{audioA}>{audioB}", choice, taste, true, rateA, ownIn, OwnEnd(Duration), left.Stretch, entered.Stretch),
            beats.Cached(audioA) ?? new FlowInfo(), end, _flowEarliest is null && _flowRetries == 0, Make, isKnown));
        if (plan is null) return PlainFade();
        _fadeSet = null;
        plan = ByClock(plan, Active, StandbyIs(next) ? Other : null);
        var isMeasured = (isKnownB || beats.HasFailed(next, audioB)) && left.IsReady && entered.IsReady
            && (choice.OutAt is null || beats.Cached(audioA) is not null || beats.HasFailed(current, audioA));
        return (plan, isMeasured || (plan.OutStart - now) / rateA <= RunUp + 1, false);

        // The plain fade instead. Its start is set once the next song is open, and doesn't move then: worked out anew at every
        // look it ran ahead of the song and never came. Passed without having begun, the songs just follow each other.
        (FlowPlan, bool, bool)? PlainFade()
        {
            if (_fadeSet is not { } set || Math.Abs(set.End - end) > 0.05)
            {
                if (Made(Math.Max(_flowEarliest ?? 0, now + 0.5)) is not { } first) return null;
                set = (first.OutStart, end);
                if (StandbyIs(next)) _fadeSet = set;
            }
            if (now > set.Start + 0.25 * rateA || Made(set.Start) is not { } fade) return null;
            return (ByClock(fade, Active, StandbyIs(next) ? Other : null), true, true);
        }
        FlowPlan? Made(double earliest) => FlowTempo.FallbackFade(end, earliest, choice.InAt / 1000.0 ?? plainIn, rateA, rateB, choice, a, b);
    }

    /// <summary>The plan by the two players' own clocks (<see cref="Deck.Off"/>): what is heard at each place is what was
    /// measured there.</summary>
    /// <param name="b">Null: the next song isn't open yet.</param>
    private static FlowPlan ByClock(FlowPlan plan, Deck a, Deck? b)
    {
        var (offA, offB) = (a.Off, b?.OffAt(plan.InStart) ?? 0);
        return offA == 0 && offB == 0 ? plan : plan with { OutStart = plan.OutStart - offA, OutEnd = plan.OutEnd - offA, InStart = Math.Max(0, plan.InStart - offB) };
    }

    /// <summary>The next song starts behind silence, and the silence is set so that it comes in when this one reaches
    /// the planned beat.</summary>
    /// <param name="choice">With the places someone chose, if any.</param>
    private async void StartFlow(FlowPlan plan, Track from, Track to, double rateA, TransitionChoice choice)
    {
        var atPlace = choice.OutAt is not null;
        var run = _flowRun = new FlowRun(plan, Active, Other, from, to, rateA, atPlace, IsOwnPair(from, to));
        var (a, b) = (run.A, run.B);
        double Left() => (plan.OutStart - a.Seconds) / rateA;
        try
        {
            a.Sound.Mix = at => at < plan.OutStart ? plan.Before(at - plan.OutStart) : plan.Fx(at - plan.OutStart).A;
            _flowLeads = null;
            b.Sound.Mix = at => plan.Fx(Math.Max(0, at - plan.InStart) / plan.Rate * rateA).B;
            // Both songs are listened to as they come out of their effects: where the two would leave a hole, the next one
            // is turned up a little (BUG-01).
            var listener = new FlowListener(plan, rateA, Balance(a, b, plan));
            a.Sound.Hearing = new FlowHearing(listener, false);
            b.Sound.Hearing = new FlowHearing(listener, true);
            a.Sound.HoldsUnderFull = b.Sound.HoldsUnderFull = plan.Score is not null;
            b.Player.Volume = LevelOf(b);
            b.SetTempo(plan.Rate, AdjustmentOf(to).Tempo.KeepPitch);
            b.CueBehindSilence(plan.InStart, Math.Max(0, Left() - _startLatency) * plan.Rate);
            b.Player.PlayWhenReady = true;
            run.Started = true;
            _flowTimer.Start();
            var off = await MeasureAsync(b, plan.InStart, Left, plan.Rate, run.Cancel.Token);
            if (off is { } late) Log.Info(FormattableString.Invariant($"flow: next song is running up, its start {late * 1000:+0;-0} ms late before it was set right"));
            else if (plan.Style != TransitionStyle.Fade && _flowRun == run && !run.Begun)
            {
                // Not set right, it would come in off the beat by as much as it was late: this song goes on, a later bar.
                AbandonFlowStart(run, "the next song started too late to set it right");
                return;
            }
            else Log.Info("flow: next song started, too late to set it right (a plain fade: no beat to meet)");
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Error("flow", e);
            if (_flowRun == run) CancelFlowStart();
            if (atPlace) _places.Pass(CurrentTime);
            else _flowRetries++;
        }
    }

    private void FlowStep()
    {
        if (_flowRun is not { Started: true } run) { _flowTimer.Stop(); return; }
        var now = run.A.Seconds;
        var t = now - run.Plan.OutStart;
        if (!run.Begun)
        {
            if (t < 0) return;
            if (!run.B.IsPlaying)
            {
                // Not there at its beat: this song goes on, and a later bar is planned.
                if (t < 0.25) return;
                AbandonFlowStart(run, "the next song isn't playing at the beat");
                return;
            }
            // There, but off its beat (it ran up late): as Windows, not begun but planned again on a later bar.
            var planned = run.Plan.InStart + t / run.RateA * run.Plan.Rate;
            if (run.Plan.Style != TransitionStyle.Fade && Math.Abs(run.B.Seconds - planned) / run.Plan.Rate > MaxOffBeat)
            {
                AbandonFlowStart(run, FormattableString.Invariant($"the next song is {(run.B.Seconds - planned) / run.Plan.Rate * 1000:+0;-0} ms off its beat"));
                return;
            }
            run.Begun = true;
            var repeats = _nextRepeats;
            // What Automatic played, for it to vary the next ones (UX-03). A song into itself varies nothing.
            if (!NextIsItself) FlowVariety.Shared.Played(run.Plan);
            // First: whoever hears of the new song sees the transition at its start, not at the end of the last one (or, with
            // Repeat One, at the end of the same one).
            FlowMarker.Mark = FlowMark.Of(run.Plan, run.From.Id, run.To.Id, run.RateA, run.IsOwn) with { Begun = true };
            TakeStandby();
            Log.Info(FormattableString.Invariant($"flow: began, {PairTitles(run.From, run.To, repeats)}, next song at {run.B.Seconds:F3} s (planned {run.Plan.InStart + t / run.RateA * run.Plan.Rate:F3})"));
            Raise(PlaybackEvent.Finished.Instance);
            return;
        }
        // The leaving song has gone quiet: its end came first, or it stopped.
        if (Math.Abs(now - run.LastA) > 0.0005) (run.LastA, run.StillSince) = (now, DateTime.UtcNow);
        if (t >= run.Plan.Length) FinishFlow(null);
        else if ((DateTime.UtcNow - run.StillSince).TotalSeconds > 0.4) FinishFlow("the last song stopped");
    }

    /// <summary>A start that can't go ahead on its beat: called off, and a later bar planned (after two, a fade). At a chosen
    /// place there is no later bar: Flow's own transition at the song's end follows.</summary>
    private void AbandonFlowStart(FlowRun run, string why)
    {
        if (_flowRun != run || run.Begun) return;
        CancelFlowStart(why + (run.AtPlace ? "" : ", planning a later bar"));
        if (run.AtPlace)
        {
            _places.Pass(CurrentTime);
            return;
        }
        _flowEarliest = CurrentTime + (RunUp + 0.5) * run.RateA;
        _flowRetries++;
    }

    /// <summary>The transition is over, or cut short by a pause or a skip (<paramref name="transport"/>): the last song
    /// stops, the new one plays on alone, at its own tempo.</summary>
    private void FinishFlow(string? why, bool transport = false)
    {
        _flowTimer.Stop();
        if (_flowRun is not { } run) return;
        (_flowRun, _flowPlan, _flowPlanFor) = (null, null, null);
        run.Cancel.Cancel();
        FlowMarker.Mark = null;
        Log.Info(FormattableString.Invariant($"flow: done{(why is null ? "" : $" ({why})")}, {(run.A.Seconds - run.Plan.OutStart) / run.RateA * 1000:F0} ms of the last song and {(run.B.Seconds - run.Plan.InStart) / run.Plan.Rate * 1000:F0} ms of the next"));
        run.A.Clear();
        ApplyTempo(run.A, null);
        // (Flow Experimental listens on for the two seconds after: `FlowListener.Carries`.)
        if (why is not null || run.Plan.Score is null) run.B.Sound.Hearing = null;
        // Cut short, the next song has been worked out ahead with the transition still in it (up to 0.75 s, thinner or
        // quieter): taken back with a jump in place, which the pause or the move hides, and from there it glides back to
        // itself. Cut short without one, it glides from where it is worked out to.
        if (transport)
        {
            var heard = run.B.Seconds;
            run.B.Sound.LetGo(heard);
            run.B.SeekTo(heard);
        }
        else run.B.Sound.Mix = null;
        run.B.Sound.HoldsUnderFull = false;
        Level();
        // Back to its own tempo: on the other player, which meets it without a gap (a pause or a move hides a step).
        if (transport || !_wants) ApplyTempo(run.B, run.To);
        else ReturnToOwnTempo(run.B, run.To);
    }

    /// <param name="fades">The song fades out first: it takes its own tempo once it stands, not while it is heard.</param>
    private void StopFlowForTransport(bool fades = false)
    {
        if (_flowRun is { Begun: true }) FinishFlow("paused or moved", transport: true);
        else CancelFlowStart();
        CancelTempoReturn(apply: !fades);
        if (fades) Active.KeepsBend = true;
    }

    /// <summary>A load or a stop: everything Flow had going is dropped.</summary>
    private void AbortFlow()
    {
        if (_flowRun is { Begun: true }) FinishFlow("replaced", transport: true);
        else CancelFlowStart();
        CancelTempoReturn(apply: false);
        _flowPlanFor = null;
        MeasurePlaces([]);
        FlowMarker.Mark = null;
    }

    /// <summary>A start that hasn't been heard yet is called off: the next song waits at its start again.</summary>
    private void CancelFlowStart(string why = "called off")
    {
        StopLead();
        if (_flowRun is not { Begun: false } run) return;
        run.Cancel.Cancel();
        _flowRun = null;
        _flowTimer.Stop();
        run.B.Player.PlayWhenReady = false;
        foreach (var sound in new[] { run.B.Sound, run.A.Sound }) (sound.Mix, sound.Hearing, sound.HoldsUnderFull) = (null, null, false);
        // This song has been worked out ahead (up to 0.75 s) with the transition's start in it, quieter or filtered: only
        // when that much has been, it is taken back with a jump in place (which clears the echo too). Else it is left alone:
        // the jump would be heard for nothing.
        var heard = run.A.Seconds;
        var begins = run.Plan.LeadBeats > 0 ? run.Plan.LeadStart : run.Plan.OutStart;
        if (run.A.Sound.Position > begins && heard < run.Plan.OutEnd) run.A.SeekTo(heard);
        run.B.SeekTo(OwnStart(run.To, run.B.Length) ?? 0);
        ApplyTempo(run.B, run.To);
        _cuedEntry = null;
        CueStandby();
        Log.Info($"flow: start {why}");
    }
}
