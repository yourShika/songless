using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Songless.Mobile.Design;

/// <summary>One animated number: iOS's springs (response, damping) and eases, driven by the screen's frames. Changing the
/// goal on the way keeps the speed, as SwiftUI does. Stands still (and costs nothing) once it has arrived.</summary>
public sealed class Motion(Visual owner, Action<double> apply)
{
    /// <summary>The phone's "remove animations": everything jumps.</summary>
    public static bool Reduced { get; set; }
    /// <summary>For what fades instead of moving then: the app's own switch, or the phone's.</summary>
    public static bool Calm => Reduced || Platform.Current.RemovesAnimations;
    /// <summary>The checks' own time, for every step taken while it is set.</summary>
    internal static TimeSpan? Now { get; set; }

    /// <summary>A fade, which stays one when everything else jumps.</summary>
    public bool Fades { get; init; }

    private double _value, _goal, _speed, _response, _damping;
    private int _asked;
    private double _from, _seconds;
    private bool _spring, _running, _even, _waits;
    private TimeSpan? _last, _start;
    private Action? _done;

    /// <summary>Told of every step too.</summary>
    public Action? Also { get; set; }

    private void Apply(double value)
    {
        apply(value);
        Also?.Invoke();
    }

    public double Value => _value;
    public double Goal => _goal;
    public bool IsRunning => _running;

    public void Set(double value)
    {
        _asked++;
        _running = false;
        _done = null;
        (_value, _goal, _speed) = (value, value, 0);
        Apply(value);
    }

    /// <param name="response">Seconds of one swing.</param>
    /// <param name="damping">1 settles without overshoot.</param>
    /// <param name="speed">The finger's speed when it let go, in units a second.</param>
    public void Spring(double goal, double response = 0.4, double damping = 0.86, double? speed = null, Action? done = null)
    {
        _asked++;
        _goal = goal;
        if (speed is { } s) _speed = s;
        (_response, _damping, _spring, _done) = (response, damping, true, done);
        Run();
    }

    /// <summary>A spring that begins once its owner is laid out: how what just came on screen opens. Not if something else was asked of
    /// it by then: closed before it began to open, it would open after all and never be gone.</summary>
    public void SpringWhenShown(double goal, double response, double damping)
    {
        var asked = _asked;
        Dispatcher.UIThread.Post(() => { if (asked == _asked) Spring(goal, response, damping); }, DispatcherPriority.Loaded);
    }

    /// <summary>Ease in and out.</summary>
    public void Ease(double goal, double seconds, Action? done = null)
    {
        _asked++;
        _waits = false;
        (_from, _goal, _seconds, _spring, _even, _done, _start) = (_value, goal, seconds, false, false, done, null);
        _speed = 0;
        Run();
    }

    /// <summary>At an even pace: a clock for things that move one after another.</summary>
    public void Even(double goal, double seconds, Action? done = null)
    {
        Ease(goal, seconds, done);
        _even = _running;
    }

    /// <summary>The longest step of a <see cref="Clock"/> from one frame to the next (s; the iPhone's FlowMarkClock).</summary>
    internal static double LongestStep { get; set; } = 0.05;

    /// <summary>From 0 to 1 at an even pace, also from the start again on the way: a clock for what has curves of its own.
    /// It waits for a frame that comes late instead of leaping: the app is at its busiest just as the next song begins.</summary>
    public void Clock(double seconds, Action? done = null)
    {
        _value = 0;
        Even(1, seconds, done);
        _waits = _running;
    }

    private void Run()
    {
        var top = TopLevel.GetTopLevel(owner);
        if ((Reduced && !Fades) || top is null)
        {
            var done = _done;
            Set(_goal);
            done?.Invoke();
            return;
        }
        if (_running) return;
        _running = true;
        _last = null;
        top.RequestAnimationFrame(Step);
    }

    private void Step(TimeSpan now)
    {
        if (!_running) return;
        now = Now ?? now;
        bool arrived;
        if (_spring)
        {
            var dt = Math.Clamp((now - (_last ?? now)).TotalSeconds, 0, 0.05);
            if (_last is null) dt = 1 / 120.0;
            var stiffness = Math.Pow(2 * Math.PI / _response, 2);
            var friction = 4 * Math.PI * _damping / _response;
            // Small steps: stable for stiff springs on slow frames.
            for (var left = dt; left > 0; left -= 1 / 240.0)
            {
                var step = Math.Min(left, 1 / 240.0);
                _speed += (-stiffness * (_value - _goal) - friction * _speed) * step;
                _value += _speed * step;
            }
            var scale = Math.Max(1, Math.Abs(_goal - _from));
            arrived = Math.Abs(_value - _goal) < 0.0008 * scale && Math.Abs(_speed) < 0.01 * scale;
        }
        else
        {
            // (Later than a second: the app was put away, and it is over by now.)
            var late = _waits && _start is not null ? (now - (_last ?? now)).TotalSeconds - LongestStep : 0;
            if (late > 0 && late + LongestStep < 1) _start += TimeSpan.FromSeconds(late);
            _start ??= now;
            var t = _seconds <= 0 ? 1 : Math.Clamp((now - _start.Value).TotalSeconds / _seconds, 0, 1);
            _value = _from + (_goal - _from) * (_even ? t : t * t * (3 - 2 * t));
            arrived = t >= 1;
        }
        _last = now;
        if (arrived)
        {
            _running = false;
            _value = _goal;
            _speed = 0;
            Apply(_value);
            var done = _done;
            _done = null;
            done?.Invoke();
            return;
        }
        Apply(_value);
        if (TopLevel.GetTopLevel(owner) is { } top) top.RequestAnimationFrame(Step);
        else Set(_goal);
    }
}
