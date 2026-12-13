using OpenMusic.App.Interop;
using Microsoft.UI.Xaml;

namespace OpenMusic.App.Services;

/// <summary>
/// Whether anybody can see the window: not while it's minimized, in the tray or wholly behind other windows. Then the
/// Canvas, the karaoke fill and the drifting colors stand still, and go on where they belong once it's seen again. Other
/// windows can't tell us they moved, so while something moves the windows above ours are looked at now and then; with
/// nothing moving, nothing runs.
/// </summary>
internal static class WindowSight
{
    private static readonly TimeSpan Seen = TimeSpan.FromSeconds(1.5), Unseen = TimeSpan.FromMilliseconds(250);
    private static readonly HashSet<object> Moving = [];
    private static readonly DispatcherTimer Timer = new() { Interval = Seen };
    private static IntPtr _window;
    private static Func<bool> _hidden = () => false;
    private static bool _covered;
    private static bool? _forced;

    /// <summary>Songless' own window.</summary>
    internal static IntPtr Handle => _window;

    /// <summary>Minimized or in the tray. Being back says so itself, unlike being uncovered.</summary>
    public static bool Away { get; private set; }

    public static bool OutOfSight => Away || _covered;

    /// <summary>Pictures that move for their own sake stand still: nobody sees them, or a game needs the computer.</summary>
    public static bool Rests => OutOfSight || GameMode.Active;

    /// <summary><see cref="Away"/>, <see cref="OutOfSight"/> or <see cref="Rests"/> changed.</summary>
    public static event Action? Changed;

    /// <param name="hidden">Minimized or in the tray.</param>
    public static void Start(Window window, IntPtr hwnd, Func<bool> hidden)
    {
        _window = hwnd;
        _hidden = hidden;
        Timer.Tick += (_, _) => Look();
        GameMode.Changed += () => Changed?.Invoke();
        // Clicked or left for another window: the moment it is most likely covered or uncovered.
        window.Activated += (_, _) => Look();
        window.Closed += (_, _) =>
        {
            Timer.Stop();
            _window = IntPtr.Zero;
        };
    }

    /// <summary>Something in the window moves (or would, if it could be seen), or no longer does.</summary>
    public static void Moves(object what, bool moving)
    {
        if (moving ? !Moving.Add(what) : !Moving.Remove(what)) return;
        // The last one to stop: nobody looks any more, and what was seen last stands until somebody asks again.
        if (Moving.Count == 0) Timer.Stop();
        else if (moving && Moving.Count == 1) Look();
    }

    /// <summary>For what moves only now and then: whether it can be seen, asked of Windows when nothing else keeps the
    /// answer fresh.</summary>
    public static bool IsSeenNow()
    {
        if (Moving.Count == 0) Look();
        return !OutOfSight;
    }

    /// <summary>Asks Windows now: minimized, restored, moved.</summary>
    public static void Look()
    {
        if (_window == IntPtr.Zero) return;
        var away = _hidden();
        var covered = _covered;
        if (!away)
        {
            var (own, above) = Desktop.Over(_window);
            // Cloaked: on another virtual desktop.
            covered = _forced ?? (Desktop.IsCloaked(_window) || OpenMusic.Core.Support.ScreenRect.IsCovered(own, above));
        }
        // A minimized window says so itself when it's back.
        if (Moving.Count > 0 && !away)
        {
            var pause = covered ? Unseen : Seen;
            if (Timer.Interval != pause) Timer.Interval = pause;
            Timer.Start();
        }
        else Timer.Stop();
        if (away == Away && covered == _covered) return;
        (Away, _covered) = (away, covered);
        Changed?.Invoke();
    }

#if DEBUG
    /// <summary>Debug self-test: as if other windows lay over it; null: as it is.</summary>
    internal static void Force(bool? covered)
    {
        _forced = covered;
        Look();
    }

    internal static string DebugState => $"{(Away ? "away" : OutOfSight ? "out of sight" : "in sight")}, {Moving.Count} moving ({string.Join(", ", Moving.Select(m => m.GetType().Name))}), looking {(Timer.IsEnabled ? $"every {Timer.Interval.TotalMilliseconds:0} ms" : "never")}";
#endif
}
