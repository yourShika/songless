namespace OpenMusic.Core;

/// <summary>
/// The ways Automatic played last (UX-03): its planner takes points off a way heard lately, so that one way doesn't
/// have more than about a third of the transitions and never comes three times in a row. One list for the app, kept
/// while it runs; a transition someone picked or saved doesn't count.
/// </summary>
public sealed class FlowVariety
{
    /// <summary>How many it remembers.</summary>
    public const int Remembered = 20;

    public static FlowVariety Shared { get; } = new();

    private readonly object _lock = new();
    private readonly List<FlowRecipe> _ways = [];

    /// <summary>The latest last.</summary>
    public IReadOnlyList<FlowRecipe> Recent
    {
        get { lock (_lock) return [.. _ways]; }
    }

    /// <summary>What a transition with <paramref name="choice"/> is planned with: the ways played last for Automatic as it
    /// is, nothing for one someone moved, gave a length or picked (it plays as the editor showed it).</summary>
    public IReadOnlyList<FlowRecipe>? For(TransitionChoice choice) =>
        choice is { Style: TransitionStyle.Auto, Mix: null, OutShift: 0, InShift: 0, IsAutomaticLength: true } ? Recent : null;

    /// <summary>A transition of Automatic began.</summary>
    public void Played(FlowRecipe recipe)
    {
        lock (_lock)
        {
            _ways.Add(recipe);
            if (_ways.Count > Remembered) _ways.RemoveAt(0);
        }
    }

    public void Clear()
    {
        lock (_lock) _ways.Clear();
    }
}
