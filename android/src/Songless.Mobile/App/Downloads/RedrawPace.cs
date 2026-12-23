namespace Songless.Mobile.App;

/// <summary>When changes are shown: the first at once, many in a row twice a second, and the last one always. Songs from
/// another device may come faster than a phone can draw its lists (RedrawPace.swift).</summary>
public sealed class RedrawPace
{
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(0.5);

    private TimeSpan? _shown;
    private bool _due;

    /// <summary>Something changed: how long until it is shown. Null when what is already on its way shows it too.</summary>
    public TimeSpan? Changed(TimeSpan now)
    {
        if (_due) return null;
        _due = true;
        return _shown is { } shown && shown + Gap - now is var wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
    }

    /// <summary>Everything until now is on screen.</summary>
    public void Shown(TimeSpan now) => (_shown, _due) = (now, false);
}
