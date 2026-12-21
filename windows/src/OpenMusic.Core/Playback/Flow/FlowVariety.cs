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
