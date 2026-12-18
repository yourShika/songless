namespace OpenMusic.Core.Support;

/// <summary>What a taskbar jump list entry asks the running app to do.</summary>
public enum JumpCommandKind
{
    PlayPause,
    Next,
    Previous,
    Search,
    /// <summary>Open (and play) one of the listener's Songless playlists.</summary>
    OpenMix,
    /// <summary>Play Your Mix, without the window.</summary>
    YourMix,
}

/// <summary>
/// The jump list's command lines: each entry starts Songless with <c>--jump &lt;command&gt;</c> (<c>play-pause</c>,
/// <c>next</c>, <c>previous</c>, <c>search</c>, <c>mix:&lt;id&gt;</c>). A second launch hands its arguments to the running
/// instance, which reads them back here.
/// </summary>
public readonly record struct JumpCommand(JumpCommandKind Kind, Guid? Mix = null)
{
    public const string Switch = "--jump";

    /// <summary>The value after <see cref="Switch"/>.</summary>
    public string Value => Kind switch
    {
        JumpCommandKind.PlayPause => "play-pause",
        JumpCommandKind.Next => "next",
        JumpCommandKind.Previous => "previous",
        JumpCommandKind.Search => "search",
        JumpCommandKind.YourMix => "your-mix",
        _ => "mix:" + (Mix ?? Guid.Empty).ToString().ToUpperInvariant(),
    };

    /// <summary>The arguments a shortcut carries: <c>--jump next</c>.</summary>
    public string Arguments => $"{Switch} {Value}";

    public static JumpCommand? ParseValue(string? value)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "play-pause" or "playpause" or "play": return new(JumpCommandKind.PlayPause);
            case "next": return new(JumpCommandKind.Next);
            case "previous" or "prev": return new(JumpCommandKind.Previous);
            case "search": return new(JumpCommandKind.Search);
            case "your-mix" or "yourmix": return new(JumpCommandKind.YourMix);
            case { } v when v.StartsWith("mix:", StringComparison.Ordinal) && Guid.TryParse(v[4..], out var id): return new(JumpCommandKind.OpenMix, id);
            default: return null;
        }
    }

    /// <summary>The command in an argument list (<c>Environment.GetCommandLineArgs</c>), or null.</summary>
    public static JumpCommand? Find(IReadOnlyList<string> args)
    {
        for (var i = 0; i + 1 < args.Count; i++)
            if (args[i] == Switch) return ParseValue(args[i + 1]);
        return null;
    }

    /// <summary>The command in one command-line string (a redirected launch's <c>Arguments</c>), quotes allowed.</summary>
    public static JumpCommand? FindIn(string? commandLine) => commandLine is null ? null : Find(SplitCommandLine(commandLine));

    /// <summary>Splits a Windows command line into arguments: spaces separate, double quotes group.</summary>
    public static IReadOnlyList<string> SplitCommandLine(string commandLine)
    {
        var args = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        var any = false;
        foreach (var c in commandLine)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) args.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
                any = true;
            }
        }
        if (any) args.Add(current.ToString());
        return args;
    }
}
