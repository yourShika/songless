namespace OpenMusic.Core.Support;

/// <summary>The two values Windows keeps for a program that starts at sign-in: its command (HKCU …\CurrentVersion\Run)
/// and the listener's own choice in Task Manager or Settings › Startup (…\Explorer\StartupApproved\Run).</summary>
public interface IAutostartStore
{
    string? Command { get; set; }
    byte[]? Approval { get; set; }
}

/// <summary>
/// "Start with Windows": the entry Songless makes, and whether Windows will follow it. What the listener turned off in
/// Task Manager stays off; Songless says so instead of undoing it.
/// </summary>
public sealed class Autostart(IAutostartStore store, string exe)
{
    /// <summary>Tells a start at sign-in from one by hand: the window stays in the tray.</summary>
    public const string Flag = "--autostart";
    /// <summary>The uninstaller calls this: takes this copy's entry out and ends.</summary>
    public const string RemoveFlag = "--remove-autostart";
    /// <summary>The name of both values.</summary>
    public const string ValueName = ProductInfo.Name;

    public enum Status { Off, On, /// <summary>The entry is there, but turned off in Windows.</summary>
        BlockedByWindows, /// <summary>The entry starts a Songless in another folder.</summary>
        OtherCopy }

    private string OwnCommand => $"\"{exe}\" {Flag}";

    public Status State
    {
        get
        {
            if (string.IsNullOrWhiteSpace(store.Command)) return Status.Off;
            var blocked = IsBlocked(store.Approval);
            if (IsOwn(store.Command)) return blocked ? Status.BlockedByWindows : Status.On;
            return blocked ? Status.Off : Status.OtherCopy;
        }
    }

    private bool IsOwn(string command) => string.Equals(ProgramOf(command), exe, StringComparison.OrdinalIgnoreCase);

    /// <summary>Windows marks an entry turned off with an odd first byte (3, 7), one that runs with an even one (2, 6).</summary>
    public static bool IsBlocked(byte[]? approval) => approval is { Length: > 0 } && (approval[0] & 1) == 1;

    /// <summary>Another copy's entry becomes this one's: there is only one.</summary>
    public void TurnOn()
    {
        store.Command = OwnCommand;
    }

    /// <summary>Takes both values out, so turning it on again later starts afresh.</summary>
    public void TurnOff()
    {
        store.Command = null;
        store.Approval = null;
    }

    /// <summary>At launch: an entry whose program is gone (Songless was moved) points at this copy. Returns whether it changed.</summary>
    public bool Repair(Func<string, bool> exists)
    {
        if (store.Command is not { } command || ProgramOf(command) is not { } program || exists(program)) return false;
        store.Command = OwnCommand;
        return true;
    }

    /// <summary>For the uninstaller: another copy's entry stays.</summary>
    public bool RemoveOwn()
    {
        if (store.Command is not { } command || !IsOwn(command)) return false;
        TurnOff();
        return true;
    }

    /// <summary>The program of a command line: what's in quotes, else up to ".exe", else the first word.</summary>
    public static string? ProgramOf(string command)
    {
        command = command.Trim();
        if (command.Length == 0) return null;
        if (command[0] == '"')
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }
        var dot = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return dot > 0 ? command[..(dot + 4)] : command.Split(' ', 2)[0];
    }

    /// <summary>Whether a command line (a second start's, as one text) is the start at sign-in.</summary>
    public static bool IsAutostart(string? arguments) =>
        arguments is not null && arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(Flag, StringComparer.Ordinal);
}
