using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// Two songs as playback plans the transition between them: their beats, where the first one ends and the next one
/// starts, and each song's own tempo. The transition editor plans and previews with it, so that what it shows and plays
/// is what will be heard (MediaPlaybackEngine.MakeFlowPlan).
/// </summary>
public sealed record FlowPair(FlowPair.Side A, FlowPair.Side B, FlowEdges Edges, double PlainIn, SongTempo TempoA, SongTempo TempoB)
{
    /// <summary>One of the two songs.</summary>
    /// <param name="Info">As it is planned with: from the start to the end set for it, with its lyrics.</param>
    /// <param name="Raw">As it was measured.</param>
    /// <param name="Audio">The id of its audio.</param>
    /// <param name="Length">Null: not known.</param>
    public sealed record Side(FlowInfo Info, FlowInfo Raw, string Audio, double? Length)
    {
        /// <summary>The stream there is for it: only from this one is anything around a chosen place measured.</summary>
        public PlayableStream? Stream { get; set; }
    }

    public double End => Edges.EndA;
    public bool Repeats => Edges.Repeats;

    /// <summary>What is known of the songs around the places of a choice that count (<see cref="TransitionPlaces.Fitted"/>).</summary>
    public (FlowPlace A, FlowPlace B) Around(TransitionChoice choice)
    {
        var (held, analyzer) = (choice.Fitted(Edges), App.Services.FlowAnalyzer);
        return (analyzer.At(A.Raw, A.Audio, held.OutAt / 1000.0, true, A.Length, A.Stream), analyzer.At(B.Raw, B.Audio, held.InAt / 1000.0, false, B.Length, B.Stream));
    }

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
        var (held, taste) = (choice.Fitted(Edges), App.Services.Flow.TasteFor(choice));
        var (a, b) = Infos(choice);
        return FlowTempo.Plan(a, b, End, held, FlowHost.EffectsAvailable, null, RateA, RateB, varied ? Recent.Ways : null, taste, varied ? Recent.Blends : null, Edges)
            ?? FlowTempo.FallbackFade(End, 0, held.InAt / 1000.0 ?? PlainIn, RateA, RateB, held, a, b);
    }

    /// <summary>Every way Flow Experimental knows for these songs, the best first.</summary>
    public IReadOnlyList<FlowPlan> Variants(TransitionChoice choice)
    {
        if (App.Services.Flow.TasteFor(choice) is not { } taste) return [];
        var (a, b) = Infos(choice);
        return FlowTempo.Variants(a, b, End, choice.Fitted(Edges), FlowHost.EffectsAvailable, RateA, RateB, taste, Edges);
    }

    /// <summary>The editor's row Tempo for a choice, planned as <paramref name="shown"/>. While the beat at a new place is measured it
    /// counts by the one known of the song: the number stays, and what is picked by it still meets the beat.</summary>
    public TempoRow Tempo(TransitionChoice choice, FlowPlan? shown)
    {
        var (a, b) = Around(choice);
        return TempoRow.Of(choice.Fitted(Edges), shown, A.Info with { Place = a.Info.Place ?? (a.IsSettled ? null : A.Info.Tail) },
            B.Info with { Place = b.Info.Place ?? (b.IsSettled ? null : B.Info.Intro) }, RateA, RateB);
    }

    /// <summary>Both songs with the beat at the places of a choice.</summary>
    private (FlowInfo A, FlowInfo B) Infos(TransitionChoice choice)
    {
        if (!choice.HasPlace) return (A.Info, B.Info);
        var (a, b) = Around(choice);
        return (A.Info with { Place = a.Info.Place }, B.Info with { Place = b.Info.Place });
    }
}
