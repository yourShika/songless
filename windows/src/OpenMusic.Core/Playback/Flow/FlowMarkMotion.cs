namespace OpenMusic.Core;

/// <summary>How the mark of a transition (<see cref="FlowMark"/>) moves on the progress bar, and the words between the
/// times: the numbers and curves every app draws it with. The same in Swift (FlowMarkMotion.swift).</summary>
public static class FlowMarkMotion
{
    /// <summary>It grows out of the bar's line, from this share of its width (<see cref="ComeWidth"/>) to all of it.</summary>
    public const double ComeSeconds = 0.60;
    public const double ComeWidth = 0.35;
    /// <summary>Planned anew: both ends glide to their new places.</summary>
    public const double MoveSeconds = 0.50;
    /// <summary>The colors flow over, evenly.</summary>
    public const double ColorSeconds = 0.50;
    /// <summary>Both songs play: once it is there, one glint runs over it, from left to right.</summary>
    public const double GlintSeconds = 0.90;
    /// <summary>Back into the line.</summary>
    public const double GoSeconds = 0.40;
    /// <summary>Back into the line when the listener went to another song: the bar jumps, too.</summary>
    public const double SkipSeconds = 0.15;
    /// <summary>The words come up into their place from this far below (<see cref="WordsRise"/>), and go back the same way.</summary>
    public const double WordsSeconds = 0.35;
    public const double WordsRise = 6;
    /// <summary>Reduce Motion: only a fade, for all of it.</summary>
    public const double CalmSeconds = 0.20;

    /// <summary>The power of the curves: cubic.</summary>
    public const double Power = 3;

    /// <summary>Quick at first, then settling: what comes.</summary>
    public static double EaseOut(double progress) => 1 - Math.Pow(1 - Math.Clamp(progress, 0, 1), Power);

    /// <summary>Slow at first: what goes.</summary>
    public static double EaseIn(double progress) => Math.Pow(Math.Clamp(progress, 0, 1), Power);

    /// <summary>Slow at both ends: what glides from one place to another.</summary>
    public static double EaseInOut(double progress)
    {
        progress = Math.Clamp(progress, 0, 1);
        return progress < 0.5 ? Math.Pow(2 * progress, Power) / 2 : 1 - Math.Pow(2 - 2 * progress, Power) / 2;
    }

    /// <summary>The capsule at a moment.</summary>
    /// <param name="Start">Its left end on the bar.</param>
    /// <param name="End">Its right end.</param>
    /// <param name="Open">0: the bar's line, as high as that and clear. 1: the capsule, at its full height and strength; the
    /// line has given way to it.</param>
    public readonly record struct Place(double Start, double End, double Open = 1)
    {
        public double Width => End - Start;

        public double Height(double line, double full) => line + (full - line) * Open;
    }

    /// <summary>Folded into the line: where it comes from and goes to.</summary>
    /// <param name="fromStart">From its left end (the transition has begun) and not about its middle.</param>
    public static Place Folded(Place place, bool fromStart = false)
    {
        var width = place.Width * ComeWidth;
        var start = fromStart ? place.Start : place.Start + (place.Width - width) / 2;
        return new Place(start, start + width, 0);
    }

    /// <summary>A share of the way from one place to another (<paramref name="progress"/> has its curve already).</summary>
    public static Place Between(Place from, Place to, double progress) => new(
        from.Start + (to.Start - from.Start) * progress, from.End + (to.End - from.End) * progress, from.Open + (to.Open - from.Open) * progress);

    /// <summary>It comes to <paramref name="to"/>, from the line (<see cref="Folded"/>) or from where it was cut off
    /// going. Progress: of <see cref="ComeSeconds"/>, 0…1.</summary>
    public static Place Come(Place from, Place to, double progress) => Between(from, to, EaseOut(progress));

    /// <summary>It glides to another place; how open it is changes on its own.</summary>
    public static Place Move(Place from, Place to, double progress) => Between(from, to, EaseInOut(progress));

    /// <summary>It goes, from where it is to <paramref name="to"/> (<see cref="Folded"/>).</summary>
    public static Place Go(Place from, Place to, double progress) => Between(from, to, EaseIn(progress));

    /// <summary>Where the glint's middle is while it runs, in widths of the capsule: from before its left end to past its
    /// right one, so that it neither appears nor stops on it.</summary>
    /// <param name="reach">How far it shines to each side, in widths of the capsule.</param>
    public static double Glint(double progress, double reach) => -reach + (1 + 2 * reach) * EaseOut(progress);
}
