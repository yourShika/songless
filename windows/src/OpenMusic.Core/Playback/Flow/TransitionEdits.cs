namespace OpenMusic.Core;

/// <summary>
/// What the transition editor does to a choice, without a window. The rule behind all of it: a place someone chose stays
/// where it is, whatever length, style, part or version comes next, and the way the songs go together stays the one that was
/// shown when they were moved.
/// </summary>
public static class TransitionEdits
{
    /// <summary>Before any change: what was moved by beats, counted from a place Flow finds anew each time, is kept as the
    /// places it came to.</summary>
    /// <param name="shown">What the editor shows for it.</param>
    public static TransitionChoice Settled(this TransitionChoice choice, FlowPlan? shown) =>
        shown is null || choice is { OutShift: 0, InShift: 0 } ? choice : choice.Pinned(shown);

    /// <summary>One song moved to <paramref name="place"/> (ms), as far as it may go there; the other one stays where it is
    /// shown.</summary>
    /// <param name="leaving">The ending song.</param>
    /// <param name="sure">The plan shown knows the beats it goes by: its way and length are kept too. Not from one made
    /// while a beat is still being measured.</param>
    public static TransitionChoice Placed(this TransitionChoice choice, FlowPlan shown, FlowEdges edges, FlowVersion version, bool leaving, int place, bool sure)
    {
        var placed = choice.Fitted(edges).Pinned(shown) with { Version = version };
        if (sure) placed = shown.WithWay(placed);
        if (placed.Range(edges, leaving) is not { } range) return choice;
        place = Math.Clamp(place, range.First, range.Last);
        return leaving ? placed with { OutAt = place } : placed with { InAt = place };
    }

    /// <summary>A style or parts picked: Flow Classic's own way for the places is over.</summary>
    public static TransitionChoice Styled(this TransitionChoice choice, FlowPlan? shown, TransitionStyle style, TransitionMix? mix) =>
        choice.Settled(shown) with { Style = style, Mix = mix, Recipe = null };

    /// <summary>The number of beats, <see cref="TransitionChoice.AutomaticBeats"/> for Flow's.</summary>
    public static TransitionChoice Lengthened(this TransitionChoice choice, FlowPlan? shown, int beats) =>
        choice.Settled(shown) with { Beats = beats };

    /// <summary>Whether another length would be heard. A cut has none, and an echo with no beat to repeat by gives way to the plain
    /// fade over the ending song's last seconds, which is always as long. (Left at a chosen place it fades for the length
    /// picked.)</summary>
    /// <param name="held">With the places that hold now (<see cref="TransitionPlaces.Fitted"/>).</param>
    /// <param name="tail">The beat at the ending song's end.</param>
    /// <param name="effects">The songs can have an echo at all.</param>
    public static bool TakesLength(this TransitionChoice held, BeatGrid? tail, bool effects) =>
        held.Style != TransitionStyle.Cut && held is not { Style: TransitionStyle.Auto, Mix: null, Recipe: FlowRecipe.Cut }
        && (held.Style != TransitionStyle.Echo || !effects || held.OutAt is not null || tail is { IsTrusted: true });

    /// <summary>The next song's tempo in the transition.</summary>
    public static TransitionChoice Paced(this TransitionChoice choice, FlowPlan? shown, TempoPick pick) =>
        choice.Settled(shown) with { TempoMatch = pick.Match, TempoRate = pick.Rate };

    /// <summary>The other Flow with what was picked there (<paramref name="other"/>), at the same places and tempo and as long, unless
    /// the length was Flow's. Its way at a place stays the one it had.</summary>
    public static TransitionChoice InVersion(this TransitionChoice choice, FlowPlan? shown, TransitionChoice other, FlowVersion version)
    {
        var here = choice.Settled(shown);
        return other.WithoutPlaces() with
        {
            Version = version, OutShift = 0, InShift = 0, OutAt = here.OutAt, InAt = here.InAt, TempoMatch = here.TempoMatch, TempoRate = here.TempoRate,
            // Looked at and back again, it goes as it went.
            Recipe = here.HasPlace && version == FlowVersion.Classic ? other.Recipe : null,
            Blend = here.HasPlace && version == FlowVersion.Experimental ? other.Blend : null,
            Beats = here.IsAutomaticLength ? other.Beats : here.Beats,
        };
    }

    /// <summary>What Save writes for a choice with a place, complete: way and length as they were shown.</summary>
    /// <param name="shown">Null: nothing sure is shown.</param>
    public static TransitionChoice Completed(this TransitionChoice choice, FlowPlan? shown) => shown?.WithWay(choice) ?? choice;
}
