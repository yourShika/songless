using OpenMusic.Core.Support;

namespace OpenMusic.App;

/// <summary>What a link, the jump list or the local interface wants to open before the window was ever shown.</summary>
public sealed partial class ShellPage
{
    private List<Action>? _waiting = [];

    /// <summary>Runs <paramref name="open"/> once the window has its first page: one started with Windows opens it only
    /// when it first shows (<see cref="MainWindow.Seen"/>), which would cover what a link or the jump list asked for.</summary>
    public void OnceOpened(Action open)
    {
        if (_waiting is { } waiting) waiting.Add(open);
        else open();
    }

    /// <summary>A command that stays in the background runs at once, whether the window was ever shown or not.</summary>
    public void HandleLinkOnceOpened(Uri link)
    {
        if (SonglessCommand.Parse(link) is { StaysInBackground: true }) HandleLink(link);
        else OnceOpened(() => HandleLink(link));
    }

    private void RunWaiting()
    {
        var waiting = _waiting;
        _waiting = null;
        foreach (var open in waiting ?? []) open();
    }
}
