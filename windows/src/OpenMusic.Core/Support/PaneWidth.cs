namespace OpenMusic.Core.Support;

/// <summary>How wide the right pane (lyrics, Playing Next) is: as it always was until the listener drags its edge, then as
/// wide as dragged, as far as the window leaves room.</summary>
public static class PaneWidth
{
    public const double Min = 280;
    public const double Max = 720;
    /// <summary>One press of an arrow key on the edge.</summary>
    public const double Step = 20;

    /// <param name="chosen">What the listener dragged it to; null: never.</param>
    /// <param name="standard">The width without a choice.</param>
    /// <param name="room">What the window has for the pane, with the page beside it still usable.</param>
    public static double For(double? chosen, double standard, double room)
    {
        if (chosen is not { } wanted || !double.IsFinite(wanted)) return standard;
        // A window that has little room never makes it narrower than it would be without a choice.
        return Math.Min(Keep(wanted), Math.Max(standard, double.IsFinite(room) ? room : standard));
    }

    /// <summary>What is remembered once a drag (or a key) ends. Nothing moved: what was chosen before stays, also a width
    /// this window has no room for.</summary>
    /// <param name="before">How wide the pane was when the drag began.</param>
    /// <param name="after">How wide it is now.</param>
    public static double? Chosen(double? chosen, double before, double after) => Math.Abs(after - before) < 1 ? chosen : Keep(after);

    /// <summary>A dragged width as it's remembered: whole pixels within the limits.</summary>
    public static double Keep(double width) => Math.Round(Math.Clamp(width, Min, Max));
}
