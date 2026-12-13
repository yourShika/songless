namespace OpenMusic.Core.Support;

/// <summary>Whether a full-screen game is running, asked every few seconds. A game noticed once counts for as long as its
/// window fills its screen, also while the listener is in another window beside it.</summary>
public sealed class GameWatch
{
    private IntPtr _game;

    public bool Active { get; private set; }
    /// <summary>The game's window, zero without one.</summary>
    public IntPtr Window => _game;
    /// <summary>The game's program, for Settings.</summary>
    public string Program { get; private set; } = "";

    /// <param name="state">SHQueryUserNotificationState.</param>
    /// <param name="stillFills">Whether a window noticed earlier is still shown and fills its screen.</param>
    /// <returns>Whether <see cref="Active"/> changed.</returns>
    public bool Step(int state, (IntPtr Handle, FrontWindow Info)? front, Func<IntPtr, bool> stillFills)
    {
        var before = Active;
        if (front is { } f && FullscreenApps.IsGame(state, f.Info)) (_game, Program) = (f.Handle, f.Info.Program);
        else if (_game != IntPtr.Zero && !stillFills(_game)) _game = IntPtr.Zero;
        Active = _game != IntPtr.Zero;
        if (!Active) Program = "";
        return Active != before;
    }

    /// <summary>The game doesn't need the screen the app is on: both screens are known and differ.</summary>
    public static bool IsElsewhere(string gameScreen, string ownScreen) => gameScreen.Length > 0 && ownScreen.Length > 0 && gameScreen != ownScreen;

    /// <summary>Not looking any more.</summary>
    public bool Stop()
    {
        var before = Active;
        (_game, Active, Program) = (IntPtr.Zero, false, "");
        return before;
    }
}
