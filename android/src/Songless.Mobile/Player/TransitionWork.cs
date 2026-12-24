using OpenMusic.Core;
using OpenMusic.Core.Support;
using Songless.Mobile.Audio;

namespace Songless.Mobile.PlayerViews;

/// <summary>The parts of a transition, each a page of the editor.</summary>
internal enum TransitionPart { Volume, EQ, Filter, Effect, Timing }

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
    public FlowWaveforms? WavesA { get; private set; }
    public FlowWaveforms? WavesB { get; private set; }
    public TransitionChoice Choice { get; private set; } = new();
    public FlowPlan? Plan { get; private set; }
    public bool IsLoading { get; private set; } = true;
    public TransitionPart Part { get; set; }
    /// <summary>The part whose curves are drawn by hand.</summary>
    public TransitionPart? Editing { get; private set; }

    /// <summary>Something to draw changed; true: the transition itself did.</summary>
    public event Action<bool>? Changed;

    public bool IsChanged => _saved != Choice;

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
    public int Variant => Plan?.Score is { } score ? Math.Max(0, Variants.TakeWhile(p => p.Score?.Blend != score.Blend).Count()) : 0;

    /// <summary>What a pair without a transition of its own gets in this Flow.</summary>
    private TransitionChoice Fresh(FlowVersion version) => version == FlowVersion.Experimental ? new TransitionChoice()
        : (Flow.TransitionAfter(_ids.A) ?? Flow.FlowDefault) with { OutShift = 0, InShift = 0 };

    public void Use(FlowVersion version)
    {
        if (version == Version || IsLoading) return;
        var next = _other ?? Fresh(version) with { Version = version, Blend = null };
        (_other, Version, Editing) = (Choice, version, null);
        Choice = next;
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
    public void Save() => Flow.SetTransition(Kept, _ids.A, _ids.B);
    internal TransitionChoice Kept => TransitionPair.Kept(Choice, Plan, Version);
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
        Choice = _saved ?? (Flow.TransitionAfter(_ids.A) ?? FlowText.Default(Flow)) with { OutShift = 0, InShift = 0 };
        Version = Flow.TasteFor(Choice) is not null && Choice is { Style: TransitionStyle.Auto, Mix: null } ? FlowVersion.Experimental : FlowVersion.Classic;
        // It stays so with the songs put back too (moved before there were two Flows: Flow Classic's).
        if (Version == FlowVersion.Classic && Flow.Version == FlowVersion.Experimental)
        {
            Choice = Choice with { Version = FlowVersion.Classic };
            if (_saved is not null) _saved = Choice;
        }
        var (first, second) = (FlowLab.MeasureAsync(a, detailed: true), FlowLab.MeasureAsync(b, detailed: true));
        await Task.WhenAll(first, second);
        // As in playback: up to the first song's own end, from the next one's own start.
        var player = AppModel.Current.Player;
        // (The end playback plans with: moves are counted back from it.)
        var length = AppModel.Current.Beats?.LengthOf(FlowLab.AudioOf(a)) ?? first.Result?.Length ?? a.Duration;
        var ownEnd = player.TrimOf(a).FittedTo(length).End ?? LoopedUploads.Shared.Pass(FlowLab.AudioOf(a));
        // (Skip Silence: where its long quiet ending starts.)
        double EndAt(double? length) => ownEnd ?? (AppModel.Current.Mixer is { Style.SkipSilence: true, Silence: { } silence } && silence.Cached(FlowLab.AudioOf(a))?.EndTime(length) is { } quiet
            ? Math.Min(length ?? 0, quiet) : length ?? 0);
        var end = EndAt(length);
        double? movedFrom = AppModel.Current.Hub.SharesLibrary && TransitionPlaces.MovedLength(a.Duration, length) is { } moved ? EndAt(moved) : null;
        var lyrics = AppModel.Current.Lyrics;
        InfoA = first.Result is { } infoA ? (infoA with { Sung = SungLine.Of(lyrics.Cached(a), lyrics.Offset(a)) }).EndingAt(ownEnd) : null;
        InfoB = second.Result is { } infoB ? (infoB with { Sung = SungLine.Of(lyrics.Cached(b), lyrics.Offset(b)) }).StartingAt(player.TrimOf(b).FittedTo(infoB.Length ?? b.Duration).Start) : null;
        _pair = InfoA is null || InfoB is null || end <= 0 ? null
            : new TransitionPair(InfoA, InfoB, end, _rateA, _rateB, RepeatTransition.IsRepeat(a.Id, b.Id)) { Recent = ways, RecentBlends = blends, MovedFrom = movedFrom };
        IsLoading = false;
        Replan();
        Changed?.Invoke(false);
        var (top, bottom) = (FlowLab.WaveformsAsync(a), FlowLab.WaveformsAsync(b));
        await Task.WhenAll(top, bottom);
        (WavesA, WavesB) = (top.Result, bottom.Result);
        Changed?.Invoke(false);
    }

    /// <summary>Without a steady beat in the ending song there's nothing to line up: the songs crossfade, and lengths and
    /// moves count half seconds.</summary>
    public bool NoBeat => InfoA?.Tail is not { IsTrusted: true };
    /// <summary>One step of a song being moved, in seconds of the ending song.</summary>
    public double Step(bool first) => _pair?.Step(Plan, Version == FlowVersion.Experimental, first) ?? 0.5;

    public bool TemposTooFar => TransitionPair.TemposTooFar(FlowLab.Bpm(a), FlowLab.Bpm(b), _rateA, _rateB);

    /// <summary>The parts as the pages show them: picked, else what the style does.</summary>
    public TransitionMix Mix => Choice.Mix ?? Plan?.Parts ?? TransitionMix.Of(Choice.Style);
    /// <summary>A cut has no overlap to shape.</summary>
    public bool IsLocked => Choice.Style == TransitionStyle.Cut && Choice.Mix is null;

    /// <summary>What was picked for Flow Experimental; null: this one is Flow Classic's.</summary>
    private FlowTaste? Taste => Version == FlowVersion.Experimental ? Flow.Taste : null;

    private void Replan()
    {
        Plan = _pair?.Plan(Choice, Taste);
        Variants = Plan?.Score is not null && Taste is { } taste ? _pair!.Variants(Choice, taste) : [];
    }

    public void Set(TransitionChoice choice)
    {
        if (choice == Choice) return;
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
        Set(Choice with { Style = style, Mix = null, Beats = style == TransitionStyle.Auto ? TransitionChoice.AutomaticBeats : Choice.Beats });
    }

    /// <summary>A part changed: the transition is kept part by part from now on (Custom).</summary>
    public void SetMix(Func<TransitionMix, TransitionMix> change)
    {
        Editing = null;
        Set(Choice with { Style = Choice.Style == TransitionStyle.Auto ? TransitionStyle.Blend : Choice.Style, Mix = change(Mix) });
    }

    /// <summary>Moves a song by whole steps. What the plan allows is kept: a move past the song's end stops there.</summary>
    public void Move(bool first, int steps)
    {
        if (steps == 0 || _pair?.Moved(Choice, Plan, Taste, first, steps) is not { } wanted || wanted == Choice) Changed?.Invoke(false);
        else Set(wanted);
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
    public CurvePair? Drawn => Editing == Part && Choice.Mix is { } mix ? Curves(mix, Part) : null;

    /// <summary>Customize: the part's curves become points, starting from what the preset does.</summary>
    public void Customize(TransitionPart part)
    {
        if (Plan is not { } plan) return;
        var mix = Choice.Mix ?? plan.Parts;
        Func<FlowLayers, (double A, double B)> level = part switch
        {
            TransitionPart.EQ => l => (FlowLayers.Level(l.EqA), FlowLayers.Level(l.EqB)),
            TransitionPart.Filter => l => (FlowLayers.Level(l.FilterA), FlowLayers.Level(l.FilterB)),
            _ => l => (l.VolumeA, l.VolumeB),
        };
        mix = WithCurves(mix, part, Curves(mix, part) ?? new CurvePair(
            TransitionCurve.Sampled(x => level(plan.Layers(x * plan.Length)).A), TransitionCurve.Sampled(x => level(plan.Layers(x * plan.Length)).B)));
        Editing = part;
        var next = Choice with { Style = Choice.Style == TransitionStyle.Auto ? TransitionStyle.Blend : Choice.Style, Mix = mix };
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
        return automatic ? L.F("Automatic · %lld beats · %@ s", plan.Beats, seconds) : L.F("%lld beats · %@ s", Choice.Beats, seconds);
    }

    public string LengthTitle(int beats) => beats <= TransitionChoice.AutomaticBeats ? L.T("Automatic")
        : NoBeat && InfoA is not null ? L.F("%@ s", (beats * 0.5).ToString("0.0", L.Culture)) : L.F("%lld beats", beats);

    /// <summary>In the box: how many beats it takes. The seconds stand beside its way.</summary>
    public string Beats => Plan is { Style: not TransitionStyle.Cut } plan && !NoBeat ? L.F("%lld beats", plan.Beats) : "";

    public string TempoLine() => Plan is { } plan && _pair is not null && _pair.Bend(plan) is var bend && Math.Abs(bend - 1) > 0.0005 ? L.F("Matched, next song %@", ((bend - 1) * 100).ToString("+0.0;−0.0", L.Culture) + " %")
        : L.T(TemposTooFar ? "Too far apart to match" : "Same tempo");
}
