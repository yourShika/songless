using Avalonia;
using Avalonia.Controls;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>Moves the lines to the sung one. The next lines glide. A jump of more than a screen (the listener went elsewhere
/// in the song) doesn't race past all the lines between: they fade, and come back gliding over the last stretch.</summary>
internal sealed class LyricsScroll
{
    /// <summary>Seconds, and a spring that is quick at first: the screen is empty for a frame or two, not longer.</summary>
    private const double Out = 0.1, In = 0.45;
    /// <summary>How much of the screen the last stretch is.</summary>
    private const double Stretch = 0.2;

    private readonly ScrollViewer _scroll;
    private readonly Motion _glide, _fade;
    /// <summary>Where the lines come back once they have faded.</summary>
    private double? _landing;
    private bool _moves;

    public LyricsScroll(Visual owner, ScrollViewer scroll)
    {
        _scroll = scroll;
        _glide = new Motion(owner, v =>
        {
            _moves = true;
            scroll.Offset = new Vector(0, v);
            _moves = false;
        });
        scroll.PropertyChanged += (_, e) =>
        {
            // Lines that got shorter push the list back to its end: nobody's finger.
            if (_moves || e.Property != ScrollViewer.OffsetProperty || e.OldValue is Vector old && old.Y > Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height) + 0.5) return;
            Moved?.Invoke();
        };
        _fade = new Motion(owner, v => scroll.Opacity = v);
        _fade.Set(1);
        // The frames stop with the view: it is there when it comes back.
        owner.DetachedFromVisualTree += (_, _) => Set(_landing ?? (_glide.IsRunning ? _glide.Goal : _scroll.Offset.Y));
    }

    /// <summary>Something else moved the lines: the listener's finger, also in the middle of a glide.</summary>
    public event Action? Moved;

    /// <summary>Whether <paramref name="goal"/> is too far off to glide to.</summary>
    /// <param name="next">It is the line beside the last one: that always glides, however tall the two are on a low screen.</param>
    public bool IsFar(double goal, bool next) => (!next || _landing is not null) && Math.Abs(goal - _scroll.Offset.Y) > _scroll.Bounds.Height;

    /// <summary>Whether the line is on screen now.</summary>
    public bool Shows(double top, double bottom) => bottom > _scroll.Offset.Y && top < _scroll.Offset.Y + _scroll.Bounds.Height;

    public void Set(double goal)
    {
        _landing = null;
        _fade.Set(1);
        _glide.Set(goal);
    }

    public void Go(double goal, bool next)
    {
        if (Motion.Reduced) { Set(goal); return; }
        if (!IsFar(goal, next))
        {
            // Back near where they stand, before they had faded.
            if (_landing is not null) _fade.Spring(1, In, 1);
            _landing = null;
            _glide.Set(_scroll.Offset.Y);
            _glide.Spring(goal, 0.6, 1);
            return;
        }
        var fades = _landing is not null;
        _landing = goal;
        // Several jumps in a row: the last one counts, and the fade goes on.
        if (fades) return;
        _glide.Set(_scroll.Offset.Y);
        // Lines that are hardly back yet are gone sooner.
        _fade.Even(0, Out * _fade.Value, Land);
    }

    /// <summary>The listener takes over: the lines stay where they are, also in the middle of a glide.</summary>
    public void Leave()
    {
        _glide.Set(_scroll.Offset.Y);
        if (_landing is null) return;
        _landing = null;
        _fade.Spring(1, In, 1);
    }

    private void Land()
    {
        if (_landing is not { } goal) return;
        _landing = null;
        _glide.Set(goal + Math.Sign(_scroll.Offset.Y - goal) * _scroll.Bounds.Height * Stretch);
        _glide.Spring(goal, 0.6, 1);
        _fade.Spring(1, In, 1);
    }
}

/// <summary>The song's place for its lines. Between the engine's reports the player's clock runs ahead, and the next report,
/// or a player that still loads after a jump, takes it back a little: a line that is lit already isn't taken back for that.</summary>
/// <param name="most">How far back (s) still counts as that, not as a jump.</param>
internal sealed class SteadyTime(double most)
{
    private double _last;

    /// <summary>The listener chose a place: whatever comes counts.</summary>
    public void Forget() => _last = 0;

    public double Of(double seconds, bool plays) => _last = plays && seconds < _last && _last - seconds < most ? _last : seconds;
}
