namespace OpenMusic.Core.Support;

/// <summary>
/// How a list of lyrics comes to the line that is sung. The list makes only the rows around what shows and guesses the
/// height of all others, so where a far line lies is a guess that moves while rows are made. Whoever aims at the guess
/// ends on other lines, or swings between two guesses. So every step is told where the line lies now, keeps its distance
/// to that place, and the place is looked at again once the line is there.
///
/// A line near by is glided to. For a far one the lines fade out, change places unseen, and glide the last bit while they
/// fade in: nothing races past, whatever the distance.
/// </summary>
public sealed class LineFollow
{
    /// <summary>The list in one frame, in px.</summary>
    /// <param name="Offset">How far it is scrolled.</param>
    /// <param name="Place">How far it has to be scrolled for the line; null while the line has no row.</param>
    /// <param name="Height">What can be seen of it.</param>
    /// <param name="End">How far it can be scrolled.</param>
    public readonly record struct View(double Offset, double? Place, double Height, double End);

    /// <summary>What to do in this frame.</summary>
    /// <param name="Offset">Scroll there; null: stay.</param>
    /// <param name="Opacity">How strongly the lines show.</param>
    /// <param name="NeedsRow">The list has to make the line's row first.</param>
    public readonly record struct Frame(double? Offset, double Opacity, bool NeedsRow);

    /// <summary>A way that is glided: <paramref name="Far"/> px in <paramref name="Seconds"/>, slow, fast, slow (a cubic in
    /// and out). A new one for every glide.</summary>
    public sealed record Glide(double Far, double Seconds)
    {
        /// <summary>How much of it is left, px, so long after it set off.</summary>
        public double Left(double elapsed)
        {
            var t = Math.Clamp(elapsed / Seconds, 0, 1);
            return Far * (1 - (t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2));
        }
    }

    private enum Way { None, Gliding, Leaving, Arriving, Settling }

    /// <summary>Seconds: to a line near by, out and in again for a far one, and its last bit.</summary>
    public const double GlideTime = 0.6, LeaveTime = 0.12, ShowTime = 0.3, ArriveTime = 0.45;
    /// <summary>How much of a far way is seen, as a fraction of the visible height.</summary>
    private const double LastBit = 0.14;
    /// <summary>Seconds the place is watched for after a far way: the list goes on making rows above the line when it has
    /// time, and their true height moves it (seen a fifth of a second later).</summary>
    public const double WatchTime = 0.6;
    /// <summary>Frames in which the place has to stay the same: unseen, and at the end; the most that are spent on it.</summary>
    private const int StillUnseen = 1, StillFrames = 3, MostFrames = 60;

    private Way _way;
    private bool _forward;
    private double _elapsed, _watch;
    private int _frames, _still;
    private double _lastPlace = double.NaN;

    /// <summary>The song's time went from <paramref name="before"/> to <paramref name="now"/> by a jump, not by playing on:
    /// the line comes back into its place even if it is the same one (the listener had scrolled away).</summary>
    public static bool Jumped(double before, double now) => Math.Abs(now - before) > 1.5;

    /// <summary>Steps are due, one a frame.</summary>
    public bool Moves => _way != Way.None;

    public double Opacity { get; private set; } = 1;

    /// <summary>The glide the lines are on, or came to rest with; null on any other way.</summary>
    public Glide? Gliding { get; private set; }

    /// <summary>Where the lines are on their way, <paramref name="seconds"/> after the last step: further than the list was
    /// last scrolled.</summary>
    public double Now(View view, double seconds) =>
        _way == Way.Gliding && view.Place is { } place ? place - Gliding!.Left(_elapsed + seconds) : view.Offset;

    /// <summary>There is another line to go to, <paramref name="forward"/> further down than the last.</summary>
    /// <param name="softly">Not at once (Reduce Motion, a list that has just come up).</param>
    public void Go(View view, bool forward, bool softly)
    {
        if (!softly)
        {
            Opacity = 1;
            _watch = WatchTime;
            Gliding = null;
            Start(Way.Settling);
        }
        // Out of sight already on the way to another far line: to this one instead.
        else if (_way is Way.Leaving or Way.Arriving) (_forward, _frames, _still) = (forward, 0, 0);
        else if (view.Place is { } place && Math.Abs(place - view.Offset) <= view.Height)
        {
            if (_way == Way.None && Math.Abs(place - view.Offset) < 1) return;
            // Moving on from a far line that has just come up: that one is still watched.
            if (_way == Way.None) _watch = 0;
            SetOff(place - view.Offset, GlideTime);
        }
        else
        {
            _forward = forward;
            _watch = WatchTime;
            Gliding = null;
            Start(Way.Leaving);
        }
    }

    /// <summary>The listener scrolls, or the list is gone.</summary>
    public void Stop()
    {
        Opacity = 1;
        Gliding = null;
        _way = Way.None;
    }

    /// <summary>The next frame, <paramref name="seconds"/> after the last.</summary>
    public Frame Step(View view, double seconds)
    {
        // After a frame that took long the lines still fade instead of blinking.
        var fade = Math.Min(seconds, 0.05);
        Opacity = _way is Way.Leaving or Way.Arriving ? Math.Max(0, Opacity - fade / LeaveTime) : Math.Min(1, Opacity + fade / ShowTime);
        if (_way == Way.Leaving)
        {
            if (Opacity > 0) return new(null, Opacity, false);
            Start(Way.Arriving);
        }
        if (_way == Way.None) return new(null, Opacity, false);
        if (view.Place is not { } place)
        {
            _still = 0;
            if (++_frames > MostFrames) Stop();
            return new(null, Opacity, Moves);
        }
        switch (_way)
        {
            case Way.Gliding:
                _elapsed += seconds;
                var left = Gliding!.Left(_elapsed);
                if (_elapsed >= Gliding.Seconds) Start(Way.Settling);
                return new(place - left, Opacity, false);
            case Way.Arriving:
                var start = Math.Clamp(place - (_forward ? 1 : -1) * view.Height * LastBit, 0, Math.Max(0, view.End));
                if (!Rests(view, place, start, StillUnseen)) return new(start, Opacity, false);
                SetOff(place - start, ArriveTime);
                return new(null, Opacity, false);
            default:
                _elapsed += seconds;
                var there = Rests(view, place, place, StillFrames);
                if (there && Opacity >= 1 && _elapsed >= _watch) _way = Way.None;
                return new(Math.Abs(view.Offset - place) < 1 ? null : place, Opacity, false);
        }
    }

    private void SetOff(double far, double time)
    {
        Gliding = new(far, time);
        Start(Way.Gliding);
    }

    private void Start(Way way)
    {
        _way = way;
        _elapsed = 0;
        _frames = _still = 0;
        _lastPlace = double.NaN;
    }

    /// <summary>The list is scrolled to <paramref name="target"/>, and the line's place has stopped moving.</summary>
    private bool Rests(View view, double place, double target, int still)
    {
        _still = Math.Abs(view.Offset - target) < 1 && Math.Abs(place - _lastPlace) < 1 ? _still + 1 : 0;
        _lastPlace = place;
        return _still >= still || ++_frames > MostFrames;
    }
}
