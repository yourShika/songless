using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Songless.Mobile.Audio;

namespace Songless.Mobile.PlayerViews;

/// <summary>The parts a transition's sound is made of.</summary>
internal enum TransitionPart { Volume, EQ, Filter, Effect }

/// <summary>The transition being edited, without its looks: the choice, the plan it makes of these two songs, and what
/// moving a song, a length or a curve's point does to it.</summary>
internal sealed class TransitionWork(Track a, Track b)
{
    private static FlowSettings Flow => AppModel.Current.Flow;
    private readonly (string A, string B) _ids = (AppModel.FlowId(a), AppModel.FlowId(b));
    private TransitionChoice? _saved;
    private TransitionPair? _pair;

    public Track A => a;
    public Track B => b;
    public FlowInfo? InfoA { get; private set; }
    public FlowInfo? InfoB { get; private set; }
    /// <summary>As they were measured, before they are cut to where the listener set them to start and end.</summary>
    private FlowInfo _rawA = FlowPlanner.Unmeasured, _rawB = FlowPlanner.Unmeasured;
    public TransitionChoice Choice { get; private set; } = new();
    public FlowPlan? Plan { get; private set; }
    public bool IsLoading { get; private set; } = true;
    public TransitionPart Part { get; set; }
    /// <summary>The part whose curves are drawn by hand.</summary>
    public TransitionPart? Editing { get; private set; }

    /// <summary>Something to draw changed; true: the transition itself did.</summary>
    public event Action<bool>? Changed;
    /// <summary>Only the songs' places or what is known of their sound: just the pictures are drawn anew.</summary>
    public event Action? Redrawn;

    public bool IsChanged => _saved != Choice;

    /// <summary>What was picked when the editor opened, and what the other Flow began with when it was first looked at.</summary>
    private (FlowVersion Version, TransitionChoice Choice)? _opened;
    private TransitionChoice? _looked;
    /// <summary>Something was changed since the editor opened: asked before it goes.</summary>
    public bool IsEdited => _opened is { } opened && (Version != opened.Version || !Same(Choice, opened.Choice) || _other is { } other && !Same(other, _looked!));

    /// <summary>(which Flow it is made with isn't a pick of its own)</summary>
    private static bool Same(TransitionChoice one, TransitionChoice other) => one with { Version = null } == other with { Version = null };

    // MARK: Which Flow

    /// <summary>The Flow this transition is made with. The two keep what was picked in them apart.</summary>
    public FlowVersion Version { get; private set; }
    private TransitionChoice? _other;
    /// <summary>The songs' own tempos, as playback has them.</summary>
    private double _rateA = 1, _rateB = 1;
    public double RateA => _rateA;

    /// <summary>Flow Experimental's ways for these songs, the best first; empty for Flow Classic.</summary>
    public IReadOnlyList<FlowPlan> Variants { get; private set; } = [];
    /// <summary>What spoke for the way it goes now. One only looked at here isn't kept yet.</summary>
    public IReadOnlyList<FlowReason> Reasons => Plan is not { } plan ? [] : IsChanged ? [.. plan.Reasons.Where(r => r != FlowReason.Kept)] : plan.Reasons;
    /// <summary>Which of them is shown; -1 for one that isn't among them.</summary>
    public int Variant => Plan?.Score is { } score ? Variants.ToList().FindIndex(p => p.Score?.Blend == score.Blend) : -1;

    /// <summary>What a pair without a transition of its own gets in this Flow.</summary>
    private TransitionChoice Fresh(FlowVersion version) => version == FlowVersion.Experimental ? new TransitionChoice()
        : (Flow.TransitionAfter(_ids.A) ?? Flow.FlowDefault).WithoutPlaces() with { OutShift = 0, InShift = 0 };

    public void Use(FlowVersion version)
    {
        if (version == Version || IsLoading) return;
        // (the two share the places, and a length that was picked)
        var now = Unshifted(Choice);
        var next = TransitionPair.Across(_other ?? Fresh(version) with { Version = version, Blend = null }, now);
        _looked ??= next;
        (_other, Version, Editing) = (now, version, null);
        (Choice, _plannedFor) = (next, null);
        Replan();
        Changed?.Invoke(true);
    }

    /// <summary>The next way these songs could go together; after the last one the first again.</summary>
    public void NextVariant()
    {
        if (Variants.Count < 2) return;
        Set(Choice with { Version = FlowVersion.Experimental, Blend = Variants[(Variant + 1) % Variants.Count].Score?.Blend });
    }

    public bool HasOwn => Flow.TransitionBetween(_ids.A, _ids.B) is not null;
    /// <summary>Kept as it is heard here, whichever Flow is on later.</summary>
    public void Save()
    {
        Flow.SetTransition(Kept, _ids.A, _ids.B);
        if (IsMeasuring) FinishAsync();
    }

    /// <summary>Saved before the beat at a new place was known: once it is, what was saved goes on to the bar it was let go
    /// at, and gets its way and length, as if it had been waited for. Off the bar the beats would clash each time.</summary>
    private async void FinishAsync()
    {
        if (_pair is not { } pair || Flow.TransitionBetween(_ids.A, _ids.B) is not { } saved) return;
        var (choice, version, taste, bars) = (Choice, Version, Taste, _bar.ToArray());
        var asked = new HashSet<(bool, double)>();
        // (on its bar a place may belong to the next piece)
        while (true)
        {
            var waits = new[] { true, false }.Select(one => (First: one, Place: pair.At(choice, one))).Where(p => p.Place is { IsReady: false, Stretch: not null }).ToList();
            // Can't be had: it stays as it was saved, and playback tries again.
            if (waits.Any(p => !asked.Add((p.First, p.Place.Stretch!.Value)))) return;
            await Task.WhenAll(waits.Select(p => FlowLab.StretchAsync(p.First ? a : b, p.Place.Stretch!.Value, CancellationToken.None)));
            var before = choice;
            foreach (var first in new[] { true, false })
            {
                if (bars[first ? 0 : 1] is not { } place || (first ? choice.OutAt : choice.InAt) != place || !pair.At(choice, first).IsReady) continue;
                bars[first ? 0 : 1] = null;
                var bar = pair.AtBar(choice, place, first);
                choice = first ? choice with { OutAt = bar } : choice with { InAt = bar };
            }
            if (waits.Count == 0 && choice == before) break;
        }
        // No beat, or the link to it ran out: as saved. Changed again meanwhile: that counts.
        if (pair.At(choice, true).Info.Place is not null && pair.At(choice, false).Info.Place is not null && Flow.TransitionBetween(_ids.A, _ids.B) == saved) Flow.SetTransition(TransitionPair.Kept(choice, pair.Plan(choice, taste), version), _ids.A, _ids.B);
    }

    internal TransitionChoice Kept => TransitionPair.Kept(Choice, Plan, Version, !IsMeasuring);
    public void Forget() => Flow.SetTransition(null, _ids.A, _ids.B);

    public async Task LoadAsync()
    {
        _saved = Flow.TransitionBetween(_ids.A, _ids.B);
        (_rateA, _rateB) = (Rate(a), Rate(b));
        static double Rate(Track track) => AppModel.Current.Mixer?.Adjustment?.Invoke(track).Tempo.Rate ?? 1;
        // The ways that played last, as playback has them now: the way it announced is the one to be seen here. These two play
        // into each other right now: the ones it was picked from, not itself.
        var (ways, blends) = (FlowVariety.Shared.Recent, FlowVariety.Shared.RecentBlends);
        if (FlowMarker.Mark is { Begun: true } running && running.TrackId == a.Id && running.NextId == b.Id)
            (ways, blends) = ([.. ways.SkipLast(running.Recipe is null ? 0 : 1)], [.. blends.SkipLast(running.Blend is null ? 0 : 1)]);
        // What would play now: a style picked for the song is Flow Classic's, whichever Flow is on.
        Choice = _saved ?? (Flow.TransitionAfter(_ids.A) ?? FlowText.Default(Flow)).WithoutPlaces() with { OutShift = 0, InShift = 0 };
        Version = Flow.TasteFor(Choice) is not null && Choice is { Style: TransitionStyle.Auto, Mix: null } ? FlowVersion.Experimental : FlowVersion.Classic;
        // It stays so with the songs put back too (moved before there were two Flows: Flow Classic's).
        if (Version == FlowVersion.Classic && Flow.Version == FlowVersion.Experimental)
        {
            Choice = Choice with { Version = FlowVersion.Classic };
            if (_saved is not null) _saved = Choice;
        }
        _opened = (Version, Choice);
        var (first, second) = (FlowLab.MeasureAsync(a, detailed: true), FlowLab.MeasureAsync(b, detailed: true));
        await Task.WhenAll(first, second);
        // As in playback: up to the first song's own end, from the next one's own start.
        var player = AppModel.Current.Player;
        (_rawA, _rawB) = (first.Result ?? FlowPlanner.Unmeasured, second.Result ?? FlowPlanner.Unmeasured);
        // (The lengths playback plans with: what a player or a decoder found counts before what was stated.)
        double? Lasts(Track track, FlowInfo? info) => AppModel.Current.Beats?.LengthOf(FlowLab.AudioOf(track)) ?? info?.Length ?? track.Duration;
        var (length, lengthB) = (Lasts(a, first.Result), Lasts(b, second.Result));
        (LengthA, LengthB) = (length ?? 0, lengthB ?? 0);
        var ownEnd = player.TrimOf(a).FittedTo(length).End ?? LoopedUploads.Shared.Pass(FlowLab.AudioOf(a));
        // (Skip Silence: where its long quiet ending starts.)
        double EndAt(double? length) => ownEnd ?? (AppModel.Current.Mixer is { Style.SkipSilence: true, Silence: { } silence } && silence.Cached(FlowLab.AudioOf(a))?.EndTime(length) is { } quiet
            ? Math.Min(length ?? 0, quiet) : length ?? 0);
        var end = EndAt(length);
        double? movedFrom = AppModel.Current.Hub.SharesLibrary && TransitionPlaces.MovedLength(FlowLab.StatedLength(a), length) is { } moved ? EndAt(moved) : null;
        var lyrics = AppModel.Current.Lyrics;
        InfoA = first.Result is { } infoA ? (infoA with { Sung = SungLine.Of(lyrics.Cached(a), lyrics.Offset(a)) }).EndingAt(ownEnd) : null;
        var trimB = player.TrimOf(b).FittedTo(lengthB);
        InfoB = second.Result is { } infoB ? (infoB with { Sung = SungLine.Of(lyrics.Cached(b), lyrics.Offset(b)) }).StartingAt(trimB.Start) : null;
        Edges = new FlowEdges(player.TrimOf(a).FittedTo(length).Start ?? 0, end, trimB.Start ?? 0,
            lengthB is { } whole ? trimB.End ?? Math.Min(whole, LoopedUploads.Shared.Pass(FlowLab.AudioOf(b)) ?? whole) : null, RepeatTransition.IsRepeat(a.Id, b.Id), movedFrom);
        // Not to be measured now, the songs go by time; without their lengths there is nothing to lay out.
        _pair = end <= 0 || lengthB is not > 0 ? null
            : new TransitionPair(InfoA ?? _rawA, InfoB ?? new FlowInfo { Lead = trimB.Start ?? 0 }, end, _rateA, _rateB, Edges.Repeats)
            {
                Recent = ways, RecentBlends = blends, Edges = Edges, Around = (place, one) => FlowLab.At(one ? a : b, one ? _rawA : _rawB, place, one),
            };
        // Places were chosen before: with the beat there, else with what there is.
        var reading = Task.WhenAll(FlowLab.ReadAsync(a), FlowLab.ReadAsync(b));
        if (_pair is not null && Choice.HasPlace)
        {
            await reading;
            if (Waits(true) || Waits(false)) await Task.WhenAny(Task.WhenAll(new[] { true, false }.Where(Waits).Select(one => MeasureAsync(one))), Task.Delay(TimeSpan.FromSeconds(12)));
        }
        if (_isClosed) return;
        IsLoading = false;
        Replan();
        Changed?.Invoke(false);
        await reading;
        if (_isClosed) return;
        Replan();
        Changed?.Invoke(false);
        FillWaves();
    }

    /// <summary>Without a steady beat where the ending song is left there's nothing to line up: the songs crossfade, and
    /// lengths and moves count half seconds.</summary>
    public bool NoBeat => Grid(true) is not { IsTrusted: true };
    /// <summary>One beat of a song, in seconds of the ending song.</summary>
    public double Step(bool first) => _pair?.Step(Choice, Plan, first) ?? 0.5;

    /// <summary>The parts as the editor shows them: picked, else what the style does.</summary>
    public TransitionMix Mix => Choice.Mix ?? Plan?.Parts ?? TransitionMix.Of(Choice.Style);
    /// <summary>A cut has no overlap to shape.</summary>
    public bool IsLocked => Choice.Style == TransitionStyle.Cut && Choice.Mix is null;

    /// <summary>What was picked for Flow Experimental; null: this one is Flow Classic's.</summary>
    private FlowTaste? Taste => Version == FlowVersion.Experimental ? Flow.Taste : null;

    private void Replan()
    {
        IsMeasuring = _pair is not null && (Waits(true) || Waits(false));
        // While the beat at a new place is measured, or the finger is still down, the way and the length stay as they are.
        if ((IsMeasuring || IsSliding) && Plan is { } shown && IsOnlyMoved(shown)) Plan = _pair!.Slid(shown, Choice);
        else
        {
            Plan = _pair?.Plan(Choice, Taste);
            _plannedFor = Choice;
            Variants = Plan?.Score is not null && Taste is { } taste ? _pair!.Variants(Choice, taste) : [];
        }
        Ask();
    }

    /// <summary>What <see cref="Plan"/> was made for, but for the places since.</summary>
    private TransitionChoice? _plannedFor;

    private bool IsOnlyMoved(FlowPlan shown) =>
        _plannedFor is { } before && Choice.HasPlace && before.Style == Choice.Style && before.Mix == Choice.Mix
        && (before.TempoMatch, before.TempoRate) == (Choice.TempoMatch, Choice.TempoRate)
        && (Choice.IsAutomaticLength ? before.IsAutomaticLength : Choice.Beats == shown.Beats)
        && (Choice.Blend == before.Blend || Choice.Blend == shown.Score?.Blend) && (Choice.Recipe == before.Recipe || Choice.Recipe == shown.Recipe);

    /// <summary>A choice from before places could be chosen: moved by beats against what Flow picked, which any change would
    /// move along. It stays where the listener sees it.</summary>
    private TransitionChoice Unshifted(TransitionChoice choice) => choice is { OutShift: 0, InShift: 0 } || Plan is not { } shown ? choice : choice.Pinned(shown);

    public void Set(TransitionChoice choice)
    {
        if (choice == Choice) return;
        choice = Unshifted(choice);
        // Changed in one Flow it stays with it, whichever one is on.
        if (Version == FlowVersion.Experimental || Flow.TasteFor(choice) is not null) choice = choice with { Version = Version };
        if (choice == Choice) return;
        Choice = choice;
        Replan();
        Changed?.Invoke(true);
    }

    public void Pick(TransitionStyle style)
    {
        Editing = null;
        // Flow (Automatic) picks the length too; another preset keeps the length as it is.
        Set(Choice with { Style = style, Mix = null, Recipe = null, Beats = style == TransitionStyle.Auto ? TransitionChoice.AutomaticBeats : Choice.Beats });
    }

    /// <summary>A part changed: the transition is kept part by part from now on (Custom).</summary>
    public void SetMix(Func<TransitionMix, TransitionMix> change)
    {
        Editing = null;
        Set(Choice with { Style = Choice.Style == TransitionStyle.Auto ? TransitionStyle.Blend : Choice.Style, Mix = change(Mix), Recipe = null });
    }

    // MARK: Places

    /// <summary>Where the songs start and end as they play.</summary>
    public FlowEdges Edges { get; private set; }
    /// <summary>How long the songs are (s); 0: not known.</summary>
    public double LengthA { get; private set; }
    public double LengthB { get; private set; }
    public double Length(bool first) => first ? LengthA : LengthB;
    /// <summary>The beat at a chosen place is being measured.</summary>
    public bool IsMeasuring { get; private set; }
    /// <summary>That in this song.</summary>
    public bool IsMeasuringAt(bool first) => IsMeasuring && Waits(first);
    private bool _isClosed;

    /// <summary>A finger is on a song or on the box: what it does isn't done yet.</summary>
    public bool IsHeld { get; set; }
    /// <summary>And it moves a place along a whole song.</summary>
    public bool IsSliding { get; private set; }

    /// <summary>Where the transition begins in a song, in its own time (s).</summary>
    public double Place(bool first) => (first ? Plan?.OutStart : Plan?.InStart) ?? 0;
    /// <summary>How long the transition takes of a song, in its own time (s).</summary>
    public double Takes(bool first) => Plan is not { } plan ? 0 : first ? plan.Length : plan.Length / _rateA * plan.Rate;
    /// <summary>A stretch (s) of the ending song in seconds of one of the two, as they play together.</summary>
    public double InSong(bool first, double seconds) => first ? seconds : seconds / _rateA * (Plan?.Rate ?? 1);
    /// <summary>One beat of a song, in its own time (s).</summary>
    public double OwnBeat(bool first) => Grid(first) is { IsTrusted: true } grid ? grid.Period : 0.5 * (first ? _rateA : _rateB);

    /// <summary>The beat a song is drawn and moved by.</summary>
    public BeatGrid? Grid(bool first) => _pair?.Grid(Choice, first);
    public SongWaveform Wave(bool first) => FlowLab.WaveOf(first ? a : b);
    /// <summary>No steady beat where a song is left or comes in, as far as it can be known.</summary>
    public bool GoesByTime => Plan is not null && !IsMeasuring && (Grid(true) is not { IsTrusted: true } || Grid(false) is not { IsTrusted: true });

    /// <summary>The first and the last place there is for a song (s); null: it is too short for one.</summary>
    public (double First, double Last)? Range(bool first) => Plan is { } plan && Choice.Fitted(Edges).Pinned(plan).Range(Edges, first) is { } range ? (range.First / 1000.0, range.Last / 1000.0) : null;

    /// <summary>The most beats that fit where the songs are.</summary>
    public int Longest
    {
        get
        {
            // (weighed again only when more than the length changed)
            var of = (Choice with { Beats = 0 }, Version, IsMeasuring || IsSliding);
            if (_longest is not { } known || known.Of != of) _longest = known = (of, Math.Max(1, _pair?.Longest(Choice, Taste) ?? TransitionChoice.MostBeats));
            return known.Beats;
        }
    }
    private ((TransitionChoice, FlowVersion, bool) Of, int Beats)? _longest;

    /// <summary>Another length would be heard. (Without a plan one can still be picked.)</summary>
    public bool TakesLength => Plan is null ? Choice.Style != TransitionStyle.Cut : _pair!.TakesLength(Choice);

    /// <summary>For as many beats, or for as many as fit; <see cref="TransitionChoice.AutomaticBeats"/>: as Flow picks.</summary>
    public void Take(int beats) => Set(Choice with { Beats = beats <= 0 ? TransitionChoice.AutomaticBeats : Math.Clamp(beats, 1, TransitionChoice.MostBeats) });

    /// <summary>Moves a song by steps of its own beat; the other one stays.</summary>
    /// <param name="count">Later in the song; negative: earlier.</param>
    public void Move(bool first, int count, PlaceStep step = PlaceStep.Beat)
    {
        if (count == 0 || Plan is not { } shown || _pair?.Moved(Choice, shown, !IsMeasuring, first, step, count) is not { } wanted || wanted == Choice) Changed?.Invoke(false);
        else Set(wanted);
    }

    /// <summary>Along the whole song under a finger (s of the song): everything follows at once.</summary>
    public void Slide(bool first, double seconds)
    {
        if (Plan is not { } shown || _pair?.Placed(Choice, shown, !IsMeasuring, first, _ => TransitionPlaces.Ms(Math.Max(0, seconds))) is not { } wanted) return;
        (IsHeld, IsSliding) = (true, true);
        if (wanted == Choice) return;
        if (Version == FlowVersion.Experimental || Flow.TasteFor(wanted) is not null) wanted = wanted with { Version = Version };
        Choice = wanted;
        Replan();
        Redrawn?.Invoke();
    }

    /// <summary>The finger let go: on to the nearest bar, now or once it is known.</summary>
    public void Drop(bool first)
    {
        (IsHeld, IsSliding) = (false, false);
        _bar[first ? 0 : 1] = first ? Choice.OutAt : Choice.InAt;
        ToBar(first);
        Replan();
        Changed?.Invoke(true);
    }

    /// <summary>The places let go at that still go to a bar.</summary>
    private readonly int?[] _bar = new int?[2];
    /// <summary>A song went to its bar by itself: by so many seconds of its own.</summary>
    public event Action<bool, double>? Snapped;

    private void ToBar(bool first)
    {
        ref var let = ref _bar[first ? 0 : 1];
        if (let is not { } place || _pair is null) return;
        // Moved by a step since: it stays there.
        if ((first ? Choice.OutAt : Choice.InAt) != place) { let = null; return; }
        if (Waits(first)) return;
        let = null;
        var bar = _pair.AtBar(Choice, place, first);
        if (bar == place) return;
        Choice = first ? Choice with { OutAt = bar } : Choice with { InAt = bar };
        Snapped?.Invoke(first, (bar - place) / 1000.0);
    }

    public bool CanReset => Choice.HasPlace || Choice.HasTempo || Choice.Recipe is not null || Choice is not { OutShift: 0, InShift: 0 };
    /// <summary>Both songs back to where Flow puts them, and the next one to the tempo Flow gives it; style and length
    /// stay.</summary>
    public void Reset() => Set(Choice.Unpinned());

    // MARK: The next song's tempo

    /// <summary>The Tempo row: the next song's tempo in the transition, and what - and + make of it.</summary>
    public TempoRow Tempo => _pair?.Tempo(Choice, Plan) ?? new TempoRow(1, null, null, TempoMode.Automatic, false);

    public void Take(TempoPick pick) => Set(Choice.Paced(Plan, pick));

    /// <summary>- (<paramref name="up"/> false) or +.</summary>
    /// <returns>It came to a tempo to stop at, the one that meets the beat or the song's own: a button that is held goes no
    /// further.</returns>
    public bool StepTempo(bool up)
    {
        var pick = Tempo.Step(up);
        Take(pick);
        return pick.Match || pick.Rate == 1;
    }

    /// <summary>The menu on its value, the one in use checked. A tempo set by - and + is none of them.</summary>
    public IReadOnlyList<(string Title, TempoPick Pick, bool IsChecked, bool IsOff)> TempoChoices
    {
        get
        {
            var row = Tempo;
            return
            [
                (L.T("Automatic"), TempoPick.Automatic, row.Mode == TempoMode.Automatic, false),
                (L.T("Match the Beat"), TempoPick.OnBeat, row.Mode == TempoMode.Match, row.Match is null),
                (L.T("Own Tempo"), TempoPick.Own, row.Mode == TempoMode.Own, false),
            ];
        }
    }

    /// <summary>"124 BPM"; "+3 %" where the next song has no beat to count.</summary>
    public string TempoText => Tempo is { IsPercent: true } row ? row.Value.ToString("+0.#;−0.#;0", L.Culture) + " %" : Bpm(Tempo.Value);

    /// <summary>Beside the next song's title, "90 → 126 BPM". Null: it isn't bent, or has no beat.</summary>
    public string? TempoChange => Tempo is { From: { } own } row ? L.F("%@ BPM", $"{Number(own)} → {Number(row.Value)}") : null;

    /// <summary>Beside a song's title: its beat as it is heard in the transition, "90 → 126 BPM" where that is another than its own. The
    /// ending song's is the one where it is left. Null: none is known.</summary>
    public string? BpmOf(bool first)
    {
        if (!first && !Tempo.IsPercent) return TempoChange ?? TempoText;
        // (none there: by the one known of the song)
        if ((first && Grid(true) is { IsTrusted: true } there ? there.Bpm : FlowLab.Bpm(first ? a : b)) is not { } own) return null;
        own *= first ? _rateA : _rateB;
        var (was, now) = (Number(own), Number(first ? own : own * Tempo.Rate));
        return L.F("%@ BPM", was == now ? now : $"{was} → {now}");
    }

    /// <summary>For TalkBack: the value, and which line of the menu it is.</summary>
    public string TempoSpoken => TempoChoices.FirstOrDefault(c => c.IsChecked).Title is { } title ? $"{TempoText}, {title}" : TempoText;

    private static string Number(double bpm) => bpm.ToString("0.#", L.Culture);
    private static string Bpm(double bpm) => L.F("%@ BPM", Number(bpm));

    // What is measured around them

    private sealed record Piece(double Start, CancellationTokenSource Cancel);
    private readonly Piece?[] _pieces = new Piece?[2];
    /// <summary>Pieces that brought nothing: not asked for again and again.</summary>
    private readonly HashSet<(bool, double)> _none = [];
    private DispatcherTimer? _settle;

    /// <summary>The beat at a song's place isn't known and can be.</summary>
    private bool Waits(bool first) => _pair?.At(Choice, first) is { IsReady: false, Stretch: { } start } && !_none.Contains((first, start));

    /// <summary>Has the beat at the places measured, a moment after the last move; one that is no longer needed stops.</summary>
    private void Ask()
    {
        foreach (var first in new[] { true, false })
        {
            ref var piece = ref _pieces[first ? 0 : 1];
            if (piece is null || Waits(first) && _pair!.At(Choice, first).Stretch == piece.Start) continue;
            piece.Cancel.Cancel();
            piece = null;
        }
        _settle?.Stop();
        if (!IsMeasuring || _isClosed || IsLoading) return;
        _settle ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            _settle!.Stop();
            foreach (var first in new[] { true, false }) if (Waits(first) && _pieces[first ? 0 : 1] is null) _ = MeasureAsync(first);
        });
        _settle.Stop();
        _settle.Start();
    }

    private async Task MeasureAsync(bool first)
    {
        if (_pair?.At(Choice, first).Stretch is not { } start) return;
        var piece = _pieces[first ? 0 : 1] = new Piece(start, new CancellationTokenSource());
        try { await FlowLab.StretchAsync(first ? a : b, start, piece.Cancel.Token); }
        catch (OperationCanceledException) { }
        if (_pieces[first ? 0 : 1] != piece) return;
        _pieces[first ? 0 : 1] = null;
        if (_isClosed) return;
        if (Waits(first) && _pair.At(Choice, first).Stretch == start) _none.Add((first, start));
        if (IsLoading) return;
        ToBar(first);
        Replan();
        Changed?.Invoke(false);
    }

    /// <summary>The preview opened the songs: their links may be new, and what couldn't be had may be there now.</summary>
    public void LinksAreNew()
    {
        _none.Clear();
        if (IsMeasuring || !Waits(true) && !Waits(false)) return;
        Replan();
        Changed?.Invoke(false);
    }

    private CancellationTokenSource? _filling;

    /// <summary>The rest of both songs for their pictures, from files only, near the places first and one piece after the
    /// other.</summary>
    private async void FillWaves()
    {
        if (_filling is not null || _isClosed) return;
        using var cancel = _filling = new CancellationTokenSource();
        try
        {
            for (var more = true; more;)
            {
                more = false;
                foreach (var first in new[] { true, false })
                {
                    // The beat at a place first.
                    while (IsMeasuring) await Task.Delay(200, cancel.Token);
                    if (!await FlowLab.MoreWaveAsync(first ? a : b, Length(first), Place(first), cancel.Token)) continue;
                    if (cancel.IsCancellationRequested) return;
                    more = true;
                    Redrawn?.Invoke();
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { if (_filling == cancel) _filling = null; }
    }

    /// <summary>The editor left the screen: nothing is measured any more.</summary>
    public void Close()
    {
        _isClosed = true;
        _settle?.Stop();
        _filling?.Cancel();
        foreach (var piece in _pieces) piece?.Cancel.Cancel();
        Array.Clear(_pieces);
    }

    /// <summary>It is back on the screen.</summary>
    public void Open()
    {
        if (!_isClosed) return;
        _isClosed = false;
        if (IsLoading) return;
        Replan();
        FillWaves();
    }

    // MARK: Curves drawn by hand

    public static CurvePair? Curves(TransitionMix mix, TransitionPart part) => part switch
    {
        TransitionPart.Volume => mix.CustomVolume,
        TransitionPart.EQ => mix.CustomEQ,
        TransitionPart.Filter => mix.CustomFilter,
        _ => null,
    };

    public static TransitionMix WithCurves(TransitionMix mix, TransitionPart part, CurvePair? pair) => part switch
    {
        TransitionPart.EQ => mix with { CustomEQ = pair },
        TransitionPart.Filter => mix with { CustomFilter = pair },
        _ => mix with { CustomVolume = pair },
    };

    /// <summary>The curves whose points can be dragged now.</summary>
    public CurvePair? Drawn => Editing == Part && Choice.Mix is { } mix ? Curves(mix, Part) ?? _preset : null;

    /// <summary>The part's preset as points, while its curves are drawn.</summary>
    private CurvePair? _preset;
    public bool CanRestore => Editing is { } part && Choice.Mix is { } mix && Curves(mix, part) is { } drawn && drawn != _preset;
    /// <summary>Back to the part's preset; its points can still be dragged.</summary>
    public void Restore()
    {
        if (!CanRestore) return;
        var next = Choice with { Mix = WithCurves(Choice.Mix!, Part, null) };
        // (Automatic may close its filters only partly; picked part by part they close all the way, as the line does now)
        if (_pair?.Plan(next, Taste) is { } plan) _preset = Points(plan, Part);
        Set(next);
    }

    private static CurvePair Points(FlowPlan plan, TransitionPart part)
    {
        Func<FlowLayers, (double A, double B)> level = part switch
        {
            TransitionPart.EQ => l => (FlowLayers.Level(l.EqA), FlowLayers.Level(l.EqB)),
            TransitionPart.Filter => l => (FlowLayers.Level(l.FilterA), FlowLayers.Level(l.FilterB)),
            _ => l => (l.VolumeA, l.VolumeB),
        };
        return new CurvePair(TransitionCurve.Sampled(x => level(plan.Layers(x * plan.Length)).A), TransitionCurve.Sampled(x => level(plan.Layers(x * plan.Length)).B));
    }

    /// <summary>Customize: the part's curves become points, starting from what the preset does.</summary>
    public void Customize(TransitionPart part)
    {
        if (Plan is not { } plan) return;
        var mix = Choice.Mix ?? plan.Parts;
        // (drawn before: the preset is what plays without that)
        _preset = Points(Curves(mix, part) is null ? plan : _pair?.Plan(Choice with { Mix = WithCurves(mix, part, null) }, Taste) ?? plan, part);
        mix = WithCurves(mix, part, Curves(mix, part) ?? _preset);
        (Part, Editing) = (part, part);
        var next = Choice with { Style = Choice.Style == TransitionStyle.Auto ? TransitionStyle.Blend : Choice.Style, Mix = mix, Recipe = null };
        if (next == Choice) Changed?.Invoke(false);
        else Set(next);
    }

    public void StopDrawing()
    {
        Editing = null;
        Changed?.Invoke(false);
    }

    private void Put(int song, TransitionCurve curve)
    {
        if (Drawn is not { } pair || Choice.Mix is not { } mix) return;
        Set(Choice with { Mix = WithCurves(mix, Part, song == 0 ? pair with { A = curve } : pair with { B = curve }) });
    }

    /// <summary>A point to a place in the box (0…1 each way). The ends stay at the ends.</summary>
    public void MovePoint(int song, int index, double x, double y)
    {
        if (Drawn is not { } pair) return;
        var points = (song == 0 ? pair.A : pair.B).Points.ToList();
        if (index < 0 || index >= points.Count) return;
        x = index == 0 || index == points.Count - 1 ? points[index].X : Math.Max(points[index - 1].X + 0.03, Math.Min(points[index + 1].X - 0.03, x));
        points[index] = new TransitionCurve.Point(x, Math.Clamp(y, 0, 1));
        Put(song, new TransitionCurve { Points = points });
    }

    public void AddPoint(int song, double x, double y)
    {
        if (Drawn is not { } pair || x is <= 0.03 or >= 0.97) return;
        var points = (song == 0 ? pair.A : pair.B).Points;
        if (points.Any(p => Math.Abs(p.X - x) < 0.03)) return;
        Put(song, new TransitionCurve([.. points, new TransitionCurve.Point(x, Math.Clamp(y, 0, 1))]));
    }

    public void RemovePoint(int song, int index)
    {
        if (Drawn is not { } pair) return;
        var points = (song == 0 ? pair.A : pair.B).Points.ToList();
        if (index <= 0 || index >= points.Count - 1) return;
        points.RemoveAt(index);
        Put(song, new TransitionCurve { Points = points });
    }

    // MARK: In words

    /// <summary>How long both are heard together (s), at this song's own tempo.</summary>
    public double Heard => (Plan?.Length ?? 0) / _rateA;

    /// <summary>"16 beats · 7.5 s", with an automatic length the one Flow picked ("Automatic · 8 beats · 3.8 s"). Without a
    /// beat to count, only the seconds.</summary>
    public string LengthLine()
    {
        var automatic = Choice.IsAutomaticLength;
        if (Plan is not { } plan || Choice.Style == TransitionStyle.Cut) return automatic ? L.T("Automatic") : L.F("%lld beats", Choice.Beats);
        var seconds = Heard.ToString("0.0", L.Culture);
        if (NoBeat) return automatic ? L.F("Automatic · %@ s", seconds) : L.F("%@ s", seconds);
        // (where fewer fit than were picked: what plays)
        return L.F(automatic ? "Automatic · %lld beats · %@ s" : "%lld beats · %@ s", plan.Beats, seconds);
    }

    public string LengthTitle(int beats) => beats <= TransitionChoice.AutomaticBeats ? L.T("Automatic")
        : NoBeat && !IsLoading ? L.F("%@ s", (beats * 0.5).ToString("0.0", L.Culture)) : L.F("%lld beats", beats);

    /// <summary>In the box: how long it is, "16 beats · 7.5 s".</summary>
    public string BoxLine => Plan is not { Style: not TransitionStyle.Cut } plan ? "" : Heard.ToString("0.0", L.Culture) is var seconds && NoBeat ? L.F("%@ s", seconds) : L.F("%lld beats · %@ s", plan.Beats, seconds);
}
