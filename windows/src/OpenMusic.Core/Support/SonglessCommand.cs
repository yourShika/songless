using System.Globalization;

namespace OpenMusic.Core.Support;

/// <summary>
/// The controls a <c>songless://</c> link can carry (iOS <c>SonglessCommand.swift</c>), for Shortcuts, the Stream Deck,
/// a hotkey tool or a desktop shortcut. The cases of both are Tests/SonglessLogicTests/Fixtures/songless-commands.json.
/// </summary>
public abstract record SonglessCommand
{
    private SonglessCommand() { }

    public enum Transport { Play, Pause, Toggle, Next, Previous }
    /// <summary>What a switch is set to: on, off, or the opposite of what it is.</summary>
    public enum Switch { On, Off, Toggle }
    public enum ShuffleTo { On, Off, Discover, Toggle }
    public enum RepeatTo { Off, All, One, Toggle }
    public enum SleepUntil { Minutes, EndOfSong, Off, LastLength }

    public sealed record Control(Transport Action) : SonglessCommand;
    public sealed record Like : SonglessCommand;
    /// <summary>A Songless playlist by its name (exact, else the first whose name contains it).</summary>
    public sealed record PlayPlaylist(string Name, bool Shuffle) : SonglessCommand;
    /// <param name="Play">Plays an album or a playlist too, instead of opening its page (Share Links' link).</param>
    /// <param name="Words">The best match for these plays where the link's service can't be used.</param>
    public sealed record Open(ServiceLink Link, bool Play = false, string Words = "") : SonglessCommand;
    /// <summary>The sleep timer; <paramref name="Minutes"/> only with <see cref="SleepUntil.Minutes"/>.</summary>
    public sealed record Sleep(SleepUntil Until, double Minutes = 0) : SonglessCommand;
    public sealed record Liked(bool Shuffle) : SonglessCommand;
    public sealed record Downloads(bool Shuffle) : SonglessCommand;
    /// <summary>Today's Your Mix.</summary>
    public sealed record YourMix(bool Shuffle) : SonglessCommand;
    /// <summary>The song in the player, else the newest place of Continue Listening.</summary>
    public sealed record Continue : SonglessCommand;
    /// <summary>Songs like the one that's playing.</summary>
    public sealed record Radio : SonglessCommand;
    public sealed record SetShuffle(ShuffleTo To) : SonglessCommand;
    public sealed record SetRepeat(RepeatTo To) : SonglessCommand;
    public sealed record Flow(Switch To) : SonglessCommand;
    /// <summary>Private Session; <paramref name="Hours"/> ends it by itself.</summary>
    public sealed record Private(Switch To, double? Hours) : SonglessCommand;
    /// <summary>A playlist by its name: one on <paramref name="Service"/>, or without one a Songless playlist first, then
    /// the services'.</summary>
    public sealed record PlayMix(string Name, ProviderId? Service, bool Shuffle) : SonglessCommand;
    /// <summary>The search page with these words.</summary>
    public sealed record Search(string Words) : SonglessCommand;
    /// <summary>The best match for these words plays.</summary>
    public sealed record PlaySearch(string Words) : SonglessCommand;
    /// <summary>Auto mode is on the iPhone only; here the link does nothing.</summary>
    public sealed record AutoMode : SonglessCommand;
    /// <summary>Windows only (on the iPhone the volume belongs to iOS). 0â€¦1.</summary>
    public sealed record SetVolume(double Level) : SonglessCommand;

    /// <summary>The command in <paramref name="link"/>, or null when it isn't one (pairing and sign-in links aren't).</summary>
    public static SonglessCommand? Parse(Uri link)
    {
        if (!link.Scheme.Equals(ProductInfo.UrlScheme, StringComparison.OrdinalIgnoreCase)
            && !link.Scheme.Equals("openmusic", StringComparison.OrdinalIgnoreCase)) return null;
        var query = ServiceLink.Query(link);
        string? Value(string name) => query.TryGetValue(name, out var v) ? v.Trim() : null;
        var shuffled = query.GetValueOrDefault("shuffle") == "1";
        switch (link.Host.ToLowerInvariant())
        {
            case "play": return Value("q") is { Length: > 0 } wanted ? new PlaySearch(wanted) : new Control(Transport.Play);
            case "resume": return new Control(Transport.Play);
            case "pause": return new Control(Transport.Pause);
            case "toggle" or "playpause": return new Control(Transport.Toggle);
            case "next": return new Control(Transport.Next);
            case "previous" or "back": return new Control(Transport.Previous);
            case "like": return new Like();
            case "playlist":
                return new PlayPlaylist(query.GetValueOrDefault("name") ?? "", shuffled);
            case "open":
                return query.GetValueOrDefault("url") is { Length: > 0 } shared && ServiceLink.Find(shared) is { } target
                    ? new Open(target, query.GetValueOrDefault("play") == "1", Value("q") ?? "") : null;
            case "sleep": return ParseSleep(Value("minutes"), Value("end"));
            case "liked": return new Liked(shuffled);
            case "downloads": return new Downloads(shuffled);
            case "yourmix": return new YourMix(shuffled);
            case "continue": return new Continue();
            case "radio": return new Radio();
            case "shuffle":
                if (Value("on")?.ToLowerInvariant() == "discover") return new SetShuffle(ShuffleTo.Discover);
                return OnOff(Value("on")) switch
                {
                    Switch.On => new SetShuffle(ShuffleTo.On),
                    Switch.Off => new SetShuffle(ShuffleTo.Off),
                    Switch.Toggle => new SetShuffle(ShuffleTo.Toggle),
                    _ => null,
                };
            case "repeat":
                return Value("mode")?.ToLowerInvariant() switch
                {
                    null or "" or "toggle" => new SetRepeat(RepeatTo.Toggle),
                    "off" => new SetRepeat(RepeatTo.Off),
                    "all" => new SetRepeat(RepeatTo.All),
                    "one" => new SetRepeat(RepeatTo.One),
                    _ => null,
                };
            case "flow": return OnOff(Value("on")) is { } flow ? new Flow(flow) : null;
            case "private":
                if (OnOff(Value("on")) is not { } on) return null;
                if (Value("hours") is not { Length: > 0 } text) return new Private(on, null);
                return Number(text) is > 0 and var hours ? new Private(on, Math.Min(hours, 24 * 7)) : null;
            case "mix":
                if (Value("name") is not { Length: > 0 } name) return null;
                if (Value("service") is not { Length: > 0 } wantedService) return new PlayMix(name, null, shuffled);
                return ServiceNamed(wantedService) is { } service ? new PlayMix(name, service, shuffled) : null;
            case "search": return Value("q") is { Length: > 0 } words ? new Search(words) : null;
            case "auto": return new AutoMode();
            case "volume":
                return Value("level")?.TrimEnd('%') is { Length: > 0 } level && Number(level) is { } percent ? new SetVolume(Math.Clamp(percent, 0, 100) / 100) : null;
            default:
                return null;
        }
    }

    /// <summary>minutes=30, minutes=0 or minutes=off turns it off, end=song waits for the song's end; nothing is the
    /// length chosen last.</summary>
    private static Sleep? ParseSleep(string? minutes, string? end)
    {
        if (end?.ToLowerInvariant() == "song") return new Sleep(SleepUntil.EndOfSong);
        if (minutes is not { Length: > 0 }) return new Sleep(SleepUntil.LastLength);
        if (OnOff(minutes) == Switch.Off) return new Sleep(SleepUntil.Off);
        return Number(minutes) is > 0 and var length ? new Sleep(SleepUntil.Minutes, Math.Clamp(length, 1, 24 * 60)) : null;
    }

    /// <summary>1, on, true, yes; 0, off, false, no; toggle or nothing. Null for anything else.</summary>
    private static Switch? OnOff(string? text) => (text ?? "").ToLowerInvariant() switch
    {
        "1" or "on" or "true" or "yes" => Switch.On,
        "0" or "off" or "false" or "no" => Switch.Off,
        "" or "toggle" => Switch.Toggle,
        _ => null,
    };

    private static double? Number(string text) =>
        text.All(c => c is (>= '0' and <= '9') or '.' or ',')
        && double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>spotify, youtube (also youtubemusic, ytmusic, yt) or soundcloud (sc).</summary>
    public static ProviderId? ServiceNamed(string name) => new string([.. name.ToLowerInvariant().Where(char.IsLetter)]) switch
    {
        "spotify" => ProviderId.Spotify,
        "youtube" or "youtubemusic" or "ytmusic" or "yt" => ProviderId.YouTubeMusic,
        "soundcloud" or "sc" => ProviderId.SoundCloud,
        _ => null,
    };

    /// <summary>Transport controls, Like and the switches run in the background: the window stays where it is (a Stream
    /// Deck key or a hotkey tool shouldn't pull Songless to the front).</summary>
    public bool StaysInBackground => this is Control or Like or Sleep or Liked or Downloads or YourMix or Continue or Radio or SetShuffle or SetRepeat or Flow or Private or AutoMode or SetVolume;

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

    /// <summary>The links listed in Settings › Shortcuts &amp; Links, in its sections (controls, what to play, switches),
    /// with what each does (iOS <c>SonglessCommand.help</c>).</summary>
    public static readonly IReadOnlyList<IReadOnlyList<(string Link, string What)>> Help =
    [
        [
            ("songless://toggle", "Play or pause"),
            ("songless://play", "Play"),
            ("songless://pause", "Pause"),
            ("songless://next", "Next song"),
            ("songless://previous", "Previous song"),
            ("songless://like", "Like the song that's playing"),
        ],
        [
            ("songless://playlist?name=Road%20Trip", "Play a Songless playlist by name (add &shuffle=1 to shuffle)"),
            ("songless://mix?name=Road%20Trip&service=spotify", "Play a playlist from your library by name (service: spotify, youtube or soundcloud)"),
            ("songless://liked?shuffle=1", "Play your liked songs shuffled"),
            ("songless://downloads?shuffle=1", "Play your downloads shuffled"),
            ("songless://yourmix", "Play Your Mix"),
            ("songless://continue", "Go on with the last song, album or playlist"),
            ("songless://play?q=Bohemian%20Rhapsody", "Search and play the best match"),
            ("songless://radio", "Start a radio from the song that's playing"),
            ("songless://resume", "Go on where you stopped"),
            ("songless://open?url=", "Open a Spotify, YouTube or SoundCloud link (put the link after url=)"),
            ("songless://search?q=Queen", "Search"),
        ],
        [
            ("songless://sleep?minutes=30", "Sleep timer (minutes=off turns it off, end=song waits for the end of the song)"),
            ("songless://shuffle?on=1", "Shuffle on (0: off, discover: Shuffle & Discover)"),
            ("songless://repeat?mode=all", "Repeat (off, all or one)"),
            ("songless://flow?on=1", "Flow on (0: off)"),
            ("songless://private?on=1", "Private Session on (0: off, &hours=2: for two hours)"),
        ],
    ];
}
