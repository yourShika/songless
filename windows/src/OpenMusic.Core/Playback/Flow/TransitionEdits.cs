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

    /// <summary>What Save writes for a choice with a place, complete: way and length as they were shown.</summary>
    /// <param name="shown">Null: nothing sure is shown.</param>
    public static TransitionChoice Completed(this TransitionChoice choice, FlowPlan? shown) => shown?.WithWay(choice) ?? choice;
}

/// <summary>
/// The two Flows of an open editor: each keeps what was picked with it, but the places and the tempo are both's, and so is a length
/// someone picked. Only looked at, the other one is no change, and back again all is as it was. (Swift's <c>TransitionDraft</c>; the
/// cases are shared: transition-turns.json.)
/// </summary>
/// <param name="opened">What the editor opened with, and the Flow it is made with.</param>
public sealed class TransitionTurns(TransitionChoice opened, FlowVersion version)
{
    /// <summary>What the shown Flow had when it was turned to: anything else was picked since.</summary>
    private TransitionChoice _arrived = opened;
    /// <summary>The Flow that isn't shown, once both were, and what the second one began with.</summary>
    private TransitionChoice? _other, _looked;
    /// <summary>The shown Flow's length was picked since it was turned to. (A song moved writes down the one that is shown.)</summary>
    private bool _isLengthPicked;

    /// <summary>A length is picked, for the shown Flow: said with each one, also where automatic comes with a style.</summary>
    /// <param name="beats"><see cref="TransitionChoice.AutomaticBeats"/>: Flow's.</param>
    public void PicksLength(int beats) => _isLengthPicked = beats != TransitionChoice.AutomaticBeats;

    /// <summary>Turns from <paramref name="now"/> to the other Flow, and says what that one goes on with.</summary>
    /// <param name="shown">What the editor shows for it.</param>
    /// <param name="fresh">What the other Flow begins with, turned to for the first time.</param>
    public TransitionChoice Turn(TransitionChoice now, FlowPlan? shown, FlowVersion to, TransitionChoice fresh)
    {
        var next = _other is { } other && Same(now, _arrived) ? other : Across(now, shown, to, _other ?? fresh);
        _looked ??= next;
        (_other, _arrived, _isLengthPicked) = (now, next, false);
        return next;
    }

    /// <summary>Something was changed since the editor opened, also in the Flow that isn't shown.</summary>
    public bool IsEdited(TransitionChoice now, FlowVersion shown) => shown != version || !Same(now, opened) || _other is { } other && !Same(other, _looked!);

    /// <summary>The other Flow's own way stays, a variant without a place too. Its length gives way to one that was picked here, not
    /// to the one this Flow began with, nor to Flow's, nor to one that only a move wrote down.</summary>
    private TransitionChoice Across(TransitionChoice now, FlowPlan? shown, FlowVersion to, TransitionChoice other)
    {
        var here = now.Settled(shown);
        return other with
        {
            Version = to, OutShift = 0, InShift = 0, OutAt = here.OutAt, InAt = here.InAt, TempoMatch = here.TempoMatch, TempoRate = here.TempoRate,
            Recipe = here.HasPlace && to == FlowVersion.Classic ? other.Recipe : null,
            Blend = to == FlowVersion.Experimental ? other.Blend : null,
            Beats = _isLengthPicked && here.Beats != _arrived.Beats ? here.Beats : other.Beats,
        };
    }

    /// <summary>(which Flow it is made with isn't a pick of its own)</summary>
    private static bool Same(TransitionChoice one, TransitionChoice other) => one with { Version = null } == other with { Version = null };
}
