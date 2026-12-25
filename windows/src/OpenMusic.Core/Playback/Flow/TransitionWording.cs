namespace OpenMusic.Core;

/// <summary>Which words a transition is told in ("Your Transition · Blend · 16 beats"), without the words themselves: the apps
/// put them in, in this order, with " · " between them. Port of TransitionWording.swift; the cases are shared
/// (Fixtures/transition-wording.json).</summary>
/// <param name="IsOwn">"Your Transition": made for these two songs.</param>
public sealed record TransitionWording(bool IsOwn)
{
    /// <summary>The way of Flow Experimental kept in it.</summary>
    public FlowBlend? Blend { get; private init; }
    /// <summary>The style picked, or "Flow (Automatic)" where nothing is the listener's own.</summary>
    public TransitionStyle? Style { get; private init; }
    /// <summary>"Custom": picked part by part, and not for two songs.</summary>
    public bool IsCustom { get; private init; }
    /// <summary>A length someone fixed.</summary>
    public int? Beats { get; private init; }
    /// <summary>"Automatic Length" behind a style.</summary>
    public bool SaysAutomaticLength { get; private init; }

    /// <summary>All of it, then shorter for where that doesn't fit: of one made for two songs the length goes first, then the way.
    /// That it is the listener's own stays, and is what ends in "…" where not even that fits. Anything else has no shorter
    /// form.</summary>
    public IEnumerable<TransitionWording> Forms() => IsOwn ? new[] { this, this with { Beats = null }, new(true) }.Distinct() : [this];

    /// <param name="isOwn">It was made for the two songs (<see cref="FlowSettings.TransitionBetween"/>), not picked for one song
    /// or for all. Such a one never reads as Flow's: with only a place moved or a curve drawn its style may still be the
    /// automatic one.</param>
    public static TransitionWording Of(TransitionChoice choice, bool isOwn)
    {
        // (with a mix its own parts play, whatever style they were made from)
        var blend = choice is { Mix: null, Version: FlowVersion.Experimental } ? choice.Blend : null;
        var custom = choice.Mix is not null && !isOwn;
        // A cut has no length, and a way of Flow Experimental alone says enough.
        var timed = choice.Style != TransitionStyle.Cut && (isOwn || blend is null);
        return new(isOwn)
        {
            Blend = blend,
            Style = choice.Mix is null && blend is null && (choice.Style != TransitionStyle.Auto || !isOwn) ? choice.Style : null,
            IsCustom = custom,
            Beats = timed && !choice.IsAutomaticLength ? choice.Beats : null,
            SaysAutomaticLength = timed && choice.IsAutomaticLength && !isOwn && !custom && choice.Style != TransitionStyle.Auto,
        };
    }
}
