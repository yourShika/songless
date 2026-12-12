using System.Globalization;

namespace OpenMusic.Core.Support;

/// <summary>
/// The controls a <c>songless://</c> link can carry (iOS <c>AppModel.handle(url:)</c>), for Shortcuts, the Stream Deck,
/// a hotkey tool or a desktop shortcut: <c>toggle</c>, <c>play</c>, <c>pause</c>, <c>next</c>, <c>previous</c>,
/// <c>like</c>, <c>playlist?name=…&amp;shuffle=1</c> and <c>open?url=…</c> (a Spotify, YouTube or SoundCloud link). The ones
/// for automations: <c>resume</c>, <c>sleep?minutes=</c>, <c>liked</c>, <c>downloads</c>, <c>radio</c>, <c>shuffle?on=</c>,
/// <c>repeat?mode=</c>, <c>volume?level=</c>, <c>flow?on=</c>, <c>private?on=</c>, <c>mix?name=&amp;service=</c>,
/// <c>search?q=</c> and <c>play?q=</c>.
/// The local interface's commands are these too (OpenMusic.LocalApi).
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

    /// <summary>The sleep timer: minutes from now, at the end of the song, or (0 minutes) off. Null minutes: the length it
    /// was set to last.</summary>
    public sealed record Sleep(double? Minutes, bool EndOfSong = false) : SonglessCommand;
    public sealed record PlayLiked(bool Shuffle) : SonglessCommand;
    public sealed record PlayDownloads(bool Shuffle) : SonglessCommand;
    /// <summary>The radio of the song that's playing.</summary>
    public sealed record Radio : SonglessCommand;
    /// <summary>On or off; null switches over.</summary>
    public sealed record SetShuffle(bool? On) : SonglessCommand;
    /// <summary>Null goes to the next one: off, all, one.</summary>
    public sealed record SetRepeat(RepeatMode? Mode) : SonglessCommand;
    /// <summary>0…1 (the link says 0…100).</summary>
    public sealed record SetVolume(double Level) : SonglessCommand;
    public sealed record SetFlow(bool? On) : SonglessCommand;
    public sealed record SetPrivate(bool? On) : SonglessCommand;
    /// <summary>A playlist or mix by its name: on one service, or (null) a Songless playlist first, then every service's.</summary>
    public sealed record PlayMix(string Name, MixService? Service, bool Shuffle) : SonglessCommand;
    public sealed record Search(string Query) : SonglessCommand;
    /// <summary>Plays the best match for the words.</summary>
    public sealed record PlaySearch(string Query) : SonglessCommand;

    public enum MixService { Songless, YouTubeMusic, Spotify, SoundCloud }

    /// <summary>The command in <paramref name="link"/>, or null when it isn't one (pairing and sign-in links aren't).</summary>
    public static SonglessCommand? Parse(Uri link)
    {
        if (!link.Scheme.Equals(ProductInfo.UrlScheme, StringComparison.OrdinalIgnoreCase)
            && !link.Scheme.Equals("openmusic", StringComparison.OrdinalIgnoreCase)) return null;
        return Parse(link.Host, ServiceLink.Query(link));
    }

    /// <summary>The command called <paramref name="name"/> with its parameters, or null when there is none or a parameter
    /// makes no sense.</summary>
    private static SonglessCommand? Parse(string name, IReadOnlyDictionary<string, string> query)
    {
        string Text(string key) => (query.GetValueOrDefault(key) ?? "").Trim();
        var shuffle = query.GetValueOrDefault("shuffle") == "1";
        switch (name.ToLowerInvariant())
        {
            case "play" when Text("q") is { Length: > 0 } words: return new PlaySearch(words);
            case "play" or "resume": return new Control(Transport.Play);
            case "pause": return new Control(Transport.Pause);
            case "toggle" or "playpause": return new Control(Transport.Toggle);
            case "next": return new Control(Transport.Next);
            case "previous" or "back": return new Control(Transport.Previous);
            case "like": return new Like();
            case "playlist":
                return new PlayPlaylist(query.GetValueOrDefault("name") ?? "", shuffle);
            case "open":
                return query.GetValueOrDefault("url") is { Length: > 0 } shared && ServiceLink.Find(shared) is { } target ? new Open(target) : null;
            case "sleep" when Text("end").Equals("song", StringComparison.OrdinalIgnoreCase): return new Sleep(null, EndOfSong: true);
            case "sleep":
                return Text("minutes").ToLowerInvariant() switch
                {
                    "" => new Sleep(null),
                    "off" => new Sleep(0),
                    var minutes => Number(minutes) is >= 0 and <= MaxSleepMinutes and var m ? new Sleep(m) : null,
                };
            case "liked": return new PlayLiked(shuffle);
            case "downloads": return new PlayDownloads(shuffle);
            case "radio": return new Radio();
            case "shuffle": return Switch(Text("on"), out var shuffled) ? new SetShuffle(shuffled) : null;
            case "flow": return Switch(Text("on"), out var flow) ? new SetFlow(flow) : null;
            case "private": return Switch(Text("on"), out var hidden) ? new SetPrivate(hidden) : null;
            case "repeat":
                return Text("mode").ToLowerInvariant() switch
                {
                    "" => new SetRepeat(null),
                    "off" => new SetRepeat(RepeatMode.Off),
                    "all" => new SetRepeat(RepeatMode.All),
                    "one" => new SetRepeat(RepeatMode.One),
                    _ => null,
                };
            case "volume":
                return Number(Text("level").TrimEnd('%')) is { } level ? new SetVolume(Math.Clamp(level, 0, 100) / 100) : null;
            case "mix":
                if (Text("name") is not { Length: > 0 } title) return null;
                return Text("service").ToLowerInvariant() switch
                {
                    "" => new PlayMix(title, null, shuffle),
                    "songless" => new PlayMix(title, MixService.Songless, shuffle),
                    "youtube" or "youtubemusic" => new PlayMix(title, MixService.YouTubeMusic, shuffle),
                    "spotify" => new PlayMix(title, MixService.Spotify, shuffle),
                    "soundcloud" => new PlayMix(title, MixService.SoundCloud, shuffle),
                    _ => null,
                };
            case "search": return Text("q") is { Length: > 0 } q ? new Search(q) : null;
            default:
                return null;
        }
    }

    /// <summary>A day: a longer sleep timer is a mistake.</summary>
    public const double MaxSleepMinutes = 24 * 60;

    /// <summary>"1" or "0" (also true/false, yes/no, on/off); nothing at all switches over (null).</summary>
    internal static bool Switch(string text, out bool? on)
    {
        on = text.ToLowerInvariant() switch { "1" or "true" or "yes" or "on" => true, "0" or "false" or "no" or "off" => false, _ => null };
        return on is not null || text.Length == 0;
    }

    /// <summary>A plain number with a point, whatever the PC's language.</summary>
    internal static double? Number(string text) =>
        double.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    /// <summary>Most commands run in the background: the window stays where it is (a Stream Deck key or a hotkey tool
    /// shouldn't pull Songless to the front). A playlist, a link and a search bring it up.</summary>
    public bool StaysInBackground => this is not (PlayPlaylist or Open or Search);

    /// <summary>The first <c>songless:</c> (or <c>openmusic:</c>) link in a command line, quoted or not (a quoted one may
    /// hold spaces).</summary>
    public static Uri? FindLink(string commandLine)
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
            if ((arg.StartsWith(ProductInfo.UrlScheme + ":", StringComparison.OrdinalIgnoreCase) || arg.StartsWith("openmusic:", StringComparison.OrdinalIgnoreCase))
                && Uri.TryCreate(arg.Replace(" ", "%20"), UriKind.Absolute, out var link)) return link;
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
        ("songless://play?q=Blinding%20Lights", "Play the best match for what you write after q="),
        ("songless://search?q=Daft%20Punk", "Search for what you write after q="),
        ("songless://liked?shuffle=1", "Shuffle your liked songs (without shuffle=1: in order)"),
        ("songless://downloads?shuffle=1", "Shuffle your downloads (without shuffle=1: in order)"),
        ("songless://mix?name=Discover%20Weekly&service=spotify", "Play a playlist or mix by name from one service (spotify, youtube or soundcloud)"),
        ("songless://radio", "Start the radio of the song that's playing"),
        ("songless://resume", "Go on playing where you stopped"),
        ("songless://sleep?minutes=30", "Start the sleep timer (end=song: at the end of the song, minutes=0: off)"),
        ("songless://volume?level=40", "Set the volume, 0 to 100"),
        ("songless://shuffle?on=1", "Shuffle on (on=0: off, without on: switch over)"),
        ("songless://repeat?mode=all", "Repeat the queue (mode=one: the song, mode=off: off)"),
        ("songless://flow?on=1", "Flow on (on=0: off, without on: switch over)"),
        ("songless://private?on=1", "Start a Private Session (on=0: end it)"),
    ];
}
