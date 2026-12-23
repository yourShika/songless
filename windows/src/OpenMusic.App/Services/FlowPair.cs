using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// Two songs as playback plans the transition between them: their beats, where the first one ends and the next one
/// starts, and each song's own tempo. The transition editor plans and previews with it, so that what it shows and plays
/// is what will be heard (MediaPlaybackEngine.MakeFlowPlan).
/// </summary>
public sealed record FlowPair(FlowInfo A, FlowInfo B, double End, double PlainIn, SongTempo TempoA, SongTempo TempoB, bool Repeats)
{
    /// <summary>The ways that played last when the editor opened (<see cref="LastPlayed"/>): a transition that begins
    /// meanwhile doesn't change what it shows.</summary>
    public (IReadOnlyList<FlowRecipe> Ways, IReadOnlyList<FlowBlend> Blends) Recent { get; init; } = LastPlayed(null, null);

    /// <summary>The ways that played last, as playback has them for what comes next. These two play into each other right now:
    /// the ones that way was picked from, not itself (as on the iPhone and on Android).</summary>
    public static (IReadOnlyList<FlowRecipe> Ways, IReadOnlyList<FlowBlend> Blends) LastPlayed(Track? a, Track? b)
    {
        var (ways, blends) = (FlowVariety.Shared.Recent, FlowVariety.Shared.RecentBlends);
        if (FlowMarker.Mark is not { Begun: true } running || running.TrackId != a?.Id || running.NextId != b?.Id) return (ways, blends);
        return ([.. ways.SkipLast(running.Recipe is null ? 0 : 1)], [.. blends.SkipLast(running.Blend is null ? 0 : 1)]);
    }

    public double RateA => TempoA.Rate;
    public double RateB => TempoB.Rate;

    /// <summary>Null only for a song too short for any transition.</summary>
    /// <param name="varied">As the next one to play: with the ways that played last. Off to compare two plans.</param>
    public FlowPlan? Plan(TransitionChoice choice, bool varied = true)
    {
        // (which choices vary is FlowVariety's to say, as in playback: none that was kept, picked or moved)
        varied = varied && FlowVariety.Shared.For(choice, Repeats) is not null;
        return FlowTempo.Plan(A, B, End, choice, FlowHost.EffectsAvailable, null, RateA, RateB, varied ? Recent.Ways : null,
                App.Services.Flow.TasteFor(choice), varied ? Recent.Blends : null)
            ?? FlowTempo.FallbackFade(End, 0, PlainIn, RateA, RateB);
    }

    /// <summary>Every way Flow Experimental knows for these songs, the best first.</summary>
    public IReadOnlyList<FlowPlan> Variants(TransitionChoice choice) =>
        App.Services.Flow.TasteFor(choice) is { } taste ? FlowTempo.Variants(A, B, End, choice, FlowHost.EffectsAvailable, RateA, RateB, taste) : [];
}
