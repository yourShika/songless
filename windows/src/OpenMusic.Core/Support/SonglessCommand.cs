namespace OpenMusic.Core.Support;

/// <summary>
/// The controls a <c>songless://</c> link can carry (iOS <c>AppModel.handle(url:)</c>), for Shortcuts, the Stream Deck,
/// a hotkey tool or a desktop shortcut: <c>toggle</c>, <c>play</c>, <c>pause</c>, <c>next</c>, <c>previous</c>,
/// <c>like</c>, <c>playlist?name=…&amp;shuffle=1</c> and <c>open?url=…</c> (a Spotify, YouTube or SoundCloud link).
/// </summary>
public abstract record SonglessCommand
{
    private SonglessCommand() { }

    public enum Transport { Play, Pause, Toggle, Next, Previous }

    public sealed record Control(Transport Action) : SonglessCommand;
    public sealed record Like : SonglessCommand;
    /// <summary>A Songless playlist by its name (exact, else the first whose name contains it).</summary>
    public sealed record PlayPlaylist(string Name, bool Shuffle) : SonglessCommand;
    public sealed record Open(ServiceLink Link) : SonglessCommand;

    /// <summary>The command in <paramref name="link"/>, or null when it isn't one (pairing and sign-in links aren't).</summary>
    public static SonglessCommand? Parse(Uri link)
    {
        if (!link.Scheme.Equals(ProductInfo.UrlScheme, StringComparison.OrdinalIgnoreCase)
            && !link.Scheme.Equals("openmusic", StringComparison.OrdinalIgnoreCase)) return null;
        var query = ServiceLink.Query(link);
        switch (link.Host.ToLowerInvariant())
        {
            case "play": return new Control(Transport.Play);
            case "pause": return new Control(Transport.Pause);
            case "toggle" or "playpause": return new Control(Transport.Toggle);
            case "next": return new Control(Transport.Next);
            case "previous" or "back": return new Control(Transport.Previous);
            case "like": return new Like();
            case "playlist":
                return new PlayPlaylist(query.GetValueOrDefault("name") ?? "", query.GetValueOrDefault("shuffle") == "1");
            case "open":
                return query.GetValueOrDefault("url") is { Length: > 0 } shared && ServiceLink.Find(shared) is { } target ? new Open(target) : null;
            default:
                return null;
        }
    }

    /// <summary>Transport controls and Like run in the background: the window stays where it is (a Stream Deck key or a
    /// hotkey tool shouldn't pull Songless to the front).</summary>
    public bool StaysInBackground => this is Control or Like;

    /// <summary>The first <c>songless:</c> (or <c>openmusic:</c>) link in a command line, quoted or not (a quoted one may
    /// hold spaces).</summary>
    public static Uri? FindLink(string commandLine) => Find(commandLine, arg =>
        (arg.StartsWith(ProductInfo.UrlScheme + ":", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("openmusic:", StringComparison.OrdinalIgnoreCase))
        && Uri.TryCreate(arg.Replace(" ", "%20"), UriKind.Absolute, out var link) ? link : null);

    /// <summary>The first <c>.songless</c> file in a command line (one opened in Explorer), by its full path.</summary>
    public static Uri? FindFile(string commandLine) => Find(commandLine, arg =>
        arg.EndsWith(Library.SharedPlaylist.FileExtension, StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(arg) && File.Exists(arg)
        && Uri.TryCreate(arg, UriKind.Absolute, out var file) && file.IsFile ? file : null);

    private static Uri? Find(string commandLine, Func<string, Uri?> take)
    {
        var i = 0;
        while (i < commandLine.Length)
        {
            while (i < commandLine.Length && char.IsWhiteSpace(commandLine[i])) i++;
            if (i >= commandLine.Length) break;
            string arg;
            if (commandLine[i] == '"')
            {
                var end = commandLine.IndexOf('"', i + 1);
                if (end < 0) end = commandLine.Length;
                arg = commandLine[(i + 1)..end];
                i = end + 1;
            }
            else
            {
                var end = i;
                while (end < commandLine.Length && !char.IsWhiteSpace(commandLine[end])) end++;
                arg = commandLine[i..end];
                i = end;
            }
            if (take(arg) is { } found) return found;
        }
        return null;
    }

    /// <summary>A playlist named <paramref name="name"/> among <paramref name="titles"/>: the same name (any case) first,
    /// else the first that contains it. -1 when none.</summary>
    public static int MatchPlaylist(IReadOnlyList<string> titles, string name)
    {
        for (var i = 0; i < titles.Count; i++)
            if (string.Equals(titles[i], name, StringComparison.CurrentCultureIgnoreCase)) return i;
        if (name.Length == 0) return -1;
        for (var i = 0; i < titles.Count; i++)
            if (titles[i].Contains(name, StringComparison.CurrentCultureIgnoreCase)) return i;
        return -1;
    }

    /// <summary>The links listed in Settings › Shortcuts &amp; Links, with what each does (iOS <c>ShortcutsHelpPage</c>).</summary>
    public static readonly IReadOnlyList<(string Link, string What)> Help =
    [
        ("songless://toggle", "Play or pause"),
        ("songless://play", "Play"),
        ("songless://pause", "Pause"),
        ("songless://next", "Next song"),
        ("songless://previous", "Previous song"),
        ("songless://like", "Like the song that's playing"),
        ("songless://playlist?name=Road%20Trip", "Play a Songless playlist by name (add &shuffle=1 to shuffle)"),
        ("songless://open?url=", "Open a Spotify, YouTube or SoundCloud link (put the link after url=)"),
    ];
}
