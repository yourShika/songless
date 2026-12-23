using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// Two songs as playback plans the transition between them: their beats, where the first one ends and the next one
/// starts, and each song's own tempo. The transition editor plans and previews with it, so that what it shows and plays
/// is what will be heard (MediaPlaybackEngine.MakeFlowPlan).
/// </summary>
public sealed record FlowPair(FlowInfo A, FlowInfo B, double End, double PlainIn, SongTempo TempoA, SongTempo TempoB, bool Repeats)
{
    public double RateA => TempoA.Rate;
    public double RateB => TempoB.Rate;

    /// <summary>Null only for a song too short for any transition.</summary>
    /// <param name="varied">As the next one to play: with the ways that played last. Off to compare two plans.</param>
    public FlowPlan? Plan(TransitionChoice choice, bool varied = true) =>
        FlowTempo.Plan(A, B, End, choice, FlowHost.EffectsAvailable, null, RateA, RateB, varied ? FlowVariety.Shared.For(choice, Repeats) : null,
            App.Services.Flow.TasteFor(choice), varied ? FlowVariety.Shared.BlendsFor(choice, Repeats) : null)
        ?? FlowTempo.FallbackFade(End, 0, PlainIn, RateA, RateB);

    /// <summary>Every way Flow Experimental knows for these songs, the best first.</summary>
    public IReadOnlyList<FlowPlan> Variants(TransitionChoice choice) =>
        App.Services.Flow.TasteFor(choice) is { } taste ? FlowTempo.Variants(A, B, End, choice, FlowHost.EffectsAvailable, RateA, RateB, taste) : [];
}
