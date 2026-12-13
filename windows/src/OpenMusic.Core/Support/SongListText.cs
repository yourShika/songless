using System.Text.RegularExpressions;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Support;

/// <summary>A line of text in a picture, as text recognition gives it: its place as a share of the picture (0...1), from
/// the top left corner.</summary>
public sealed record SeenLine(string Text, double X, double Y, double Width, double Height)
{
    internal double Middle => Y + Height / 2;
}

/// <summary>
/// Songs from text somebody wrote or copied, or from a screenshot of a playlist: "Artist - Title", "Title by Artist",
/// numbered lists, tables, lists with a time per song, links, and the two-line rows of Spotify, YouTube Music and Apple
/// Music. Times, counts and buttons are left out. What comes out is only a guess to search with; the review page shows
/// every match. Port of Sources/SonglessLogic/SongListText.swift, with the same cases (Fixtures/song-lists.json).
/// </summary>
public static class SongListText
{
    /// <param name="Name">The list's name, when it says one.</param>
    public sealed record Found(string? Name, IReadOnlyList<PlaylistFileEntry> Songs);

    public const int MaxSongs = 1000;
    private const int MaxLength = 400_000;

    // MARK: Text

    /// <param name="titleFirst">"Title - Artist" instead of "Artist - Title".</param>
    public static Found Parse(string text, bool titleFirst = false)
    {
        if (text.Length > MaxLength) text = text[..MaxLength];
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => SharedPlaylist.Clean(l, 600, tabs: true)).ToList();
        string? name = null;
        if (Heading(lines) is var (heading, at))
        {
            name = heading;
            lines.RemoveRange(0, at + 1);
        }
        // "7 Years" keeps its number, "7 Song / 8 Song / 9 Song" loses it.
        var numbers = lines.Select(l => BareNumber.Match(l)).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var counted = numbers.Count >= 3 && numbers.Zip(numbers.Skip(1)).Count(p => p.Second == p.First + 1) >= (numbers.Count - 1) * 4 / 5;
        var cleaned = lines.Select(l =>
        {
            var line = new Line(l);
            line.Strip(counted);
            return line;
        }).ToList();
        var words = cleaned.Where(l => !l.IsNoise).ToList();
        // "by" is in many titles ("Stand by Me"): it only means the artist when the list is written that way.
        var by = words.Count(l => l.Link.Length == 0 && Split(l.Text) is null && By.IsMatch(l.Text));
        var usesBy = by >= 2 && by * 2 >= words.Count || words.Count == 1 && by == 1 && words[0].Text[0] is '"' or '“' or '„' or '«';
        var dashed = words.Count(l => Split(l.Text) is not null || l.Text.Contains('\t') || l.Link.Length > 0);
        // Songless's own shared text: "Title — Artist link".
        var shared = words.Any(l => l.Link.Length > 0 && l.Text.Contains(SharedDash, StringComparison.Ordinal));
        var songs = !usesBy && dashed * 3 < words.Count && Pairs(cleaned) is { } pairs ? pairs
            : words.Select(l => Song(l, titleFirst, usesBy, shared)).OfType<PlaylistFileEntry>().ToList();
        return new Found(name, [.. songs.Take(MaxSongs)]);
    }

    /// <summary>The songs as lines to check and correct, the way <see cref="Parse(string, bool)"/> reads them.</summary>
    public static string TextOf(IEnumerable<PlaylistFileEntry> songs, bool titleFirst = false) => string.Join("\n", songs.Select(song =>
    {
        var name = song.Artist.Length == 0 ? song.Title : titleFirst ? $"{song.Title} - {song.Artist}" : $"{song.Artist} - {song.Title}";
        return song.Duration is { } d ? $"{name} ({PlaylistFiles.FormatDuration(d)})" : name;
    }));

    /// <summary>Songs of another screenshot after the ones before: where the list was scrolled, the same ones show twice.</summary>
    public static IReadOnlyList<PlaylistFileEntry> Joined(IReadOnlyList<PlaylistFileEntry> songs, IReadOnlyList<PlaylistFileEntry> more)
    {
        static string Key(PlaylistFileEntry song) => (song.Artist + "|" + song.Title).ToLowerInvariant();
        var seen = songs.Select(Key).ToHashSet();
        return [.. songs, .. more.Where(s => seen.Add(Key(s)))];
    }

    /// <summary>A list's name on its first line: followed by an empty line, and not a song itself while the rest are.</summary>
    private static (string Text, int Line)? Heading(List<string> lines)
    {
        var first = lines.FindIndex(l => l.Length > 0);
        if (first < 0 || first + 2 >= lines.Count || lines[first + 1].Length > 0) return null;
        var line = new Line(lines[first]);
        if (line.IsNoise || line.Link.Length > 0 || Split(line.Text) is not null || line.Text.Contains('\t')) return null;
        var rest = lines.Skip(first + 2).Select(l => new Line(l)).Where(l => !l.IsNoise).ToList();
        if (rest.Count < 2 || rest.Count(l => Split(l.Text) is not null || By.IsMatch(l.Text) || l.Link.Length > 0) * 2 < rest.Count) return null;
        return (line.Text, first);
    }

    /// <summary>Title and artist on two lines, told by what stands between the songs (empty lines, times, numbers). Null
    /// when the lines don't come in twos.</summary>
    private static List<PlaylistFileEntry>? Pairs(List<Line> lines)
    {
        var groups = new List<List<Line>>();
        var group = new List<Line>();
        var times = new Dictionary<int, double>();
        foreach (var line in lines)
        {
            if (line.IsNoise)
            {
                if (line.Time is { } time) times[group.Count == 0 ? groups.Count - 1 : groups.Count] = time;
                if (group.Count > 0) groups.Add(group);
                group = [];
            }
            else group.Add(line);
        }
        if (group.Count > 0) groups.Add(group);
        var twos = groups.Select((g, i) => (Group: g, At: i)).Where(g => g.Group.Count is 2 or 3).ToList();
        if (twos.Count < 2 || twos.Count * 10 < groups.Count * 7) return null;
        return [.. twos.Select(g =>
        {
            var (artist, album) = Credits(g.Group[1].Text);
            if (album.Length == 0 && g.Group.Count == 3) album = g.Group[2].Text;
            return new PlaylistFileEntry
            {
                Title = Unquoted(g.Group[0].Text), Artist = Unquoted(artist), Album = album,
                Duration = times.TryGetValue(g.At, out var time) ? time : g.Group[0].Time,
            };
        })];
    }

    /// <summary>One line without its bullet, number and times.</summary>
    private sealed class Line
    {
        public string Text { get; private set; }
        public string Link { get; } = "";
        /// <summary>The song's length: a time at the end (one at the start is where it begins in a mix).</summary>
        public double? Time { get; private set; }
        public bool IsNoise { get; private set; }

        public Line(string raw)
        {
            Text = raw.Trim();
            if (LinkPattern.Match(Text) is { Success: true } found)
            {
                Link = found.Value.TrimEnd('.', ',', ';', ')', ']', '>');
                Text = Text.Replace(found.Value, " ").Trim();
            }
            Strip(false);
        }

        public void Strip(bool number)
        {
            if (Link.Length == 0 && Text.Length == 0)
            {
                IsNoise = true;
                return;
            }
            if (OnlyTime.Match(Text) is { Success: true } only)
            {
                Time = PlaylistFiles.ParseDuration(only.Groups[1].Value);
                IsNoise = Link.Length == 0;
                return;
            }
            Text = Bullet.Replace(Text, "");
            Text = LeadingTime.Replace(Text, "");
            Text = Number.Replace(Text, "");
            // "01 - Artist - Title"
            if (DashedNumber.Match(Text) is { Success: true } dashed) Text = dashed.Groups[1].Value;
            if (number) Text = BareNumberStart.Replace(Text, "");
            // "JAY - 4:44" is a title, not a length.
            if (TrailingTime.Match(Text) is { Success: true } end && !OpenDash.IsMatch(end.Groups[1].Value))
            {
                Text = end.Groups[1].Value.Trim();
                Time = PlaylistFiles.ParseDuration(end.Groups[2].Value);
            }
            if (Text.Length == 0) IsNoise = Link.Length == 0;
            else if (Link.Length == 0) IsNoise = SongListText.IsNoise(Text);
        }
    }

    private static PlaylistFileEntry? Song(Line line, bool titleFirst, bool usesBy, bool shared)
    {
        var entry = new PlaylistFileEntry { Duration = line.Time, Link = line.Link };
        if (line.Text.Length == 0) return line.Link.Length == 0 ? null : entry;
        if (line.Text.Contains('\t'))
        {
            // A table: title, artist, album, with numbers and times between them.
            var all = line.Text.Split('\t').Select(c => c.Trim()).ToList();
            var cells = all.Where(c => c.Length > 0 && !Symbols.IsMatch(c)).ToList();
            if (cells.Count == 0) return null;
            return entry with
            {
                Title = Unquoted(cells[0]), Artist = cells.Count > 1 ? cells[1] : "", Album = cells.Count > 2 ? cells[2] : "",
                Duration = entry.Duration ?? all.Select(c => OnlyTime.Match(c)).Where(m => m.Success).Select(m => PlaylistFiles.ParseDuration(m.Groups[1].Value)).LastOrDefault(d => d is not null),
            };
        }
        if (usesBy && Split(line.Text) is null && By.Match(line.Text) is { Success: true } found)
            return entry with { Title = Unquoted(found.Groups[1].Value), Artist = found.Groups[2].Value.Trim() };
        var ownDash = shared && line.Text.Contains(SharedDash, StringComparison.Ordinal);
        if (Split(line.Text, titleFirst || ownDash, ownDash ? [SharedDash] : null) is not var (first, second)) return entry with { Title = Unquoted(line.Text) };
        // A part in quotes is the title.
        var titleLeads = IsQuoted(first) != IsQuoted(second) ? IsQuoted(first) : titleFirst || ownDash;
        return entry with { Title = Unquoted(titleLeads ? first : second), Artist = Unquoted(titleLeads ? second : first) };
    }

    private const string SharedDash = " — ";
    private static readonly string[] Dashes = [" - ", " – ", " — ", " | "];

    /// <summary>The two halves at a dash (or bar) with room around it: the first one, or with the title in front the last
    /// one ("Title - Live - Artist").</summary>
    internal static (string First, string Second)? Split(string text, bool titleFirst = false, string[]? marks = null)
    {
        var (best, length) = (-1, 0);
        foreach (var mark in marks ?? Dashes)
        {
            var at = titleFirst ? text.LastIndexOf(mark, StringComparison.Ordinal) : text.IndexOf(mark, StringComparison.Ordinal);
            if (at <= 0 || best >= 0 && (titleFirst ? at < best : at > best)) continue;
            (best, length) = (at, mark.Length);
        }
        if (best < 0) return null;
        var (a, b) = (text[..best].Trim(), text[(best + length)..].Trim());
        return a.Length == 0 || b.Length == 0 ? null : (a, b);
    }

    /// <summary>The line under a title: "Song • Artist • Album • 3:45", "E Artist", "Artist". Kinds, times, years and
    /// counts go.</summary>
    private static (string Artist, string Album) Credits(string line)
    {
        var parts = Explicit.Replace(line, "").Split('•', '·').Select(p => p.Trim()).Where(p => p.Length > 0 && !IsNoise(p) && !Kinds.Contains(p.ToLowerInvariant())).ToList();
        return (Topic.Replace(parts.Count > 0 ? parts[0] : "", ""), parts.Count > 1 ? parts[1] : "");
    }

    private static bool IsQuoted(string text) => Quoted.IsMatch(text);
    private static string Unquoted(string text) => Quoted.Match(text) is { Success: true } m ? m.Groups[1].Value.Trim() : text;

    // MARK: Pictures

    /// <summary>The songs in a screenshot. The rows share a left edge; whether a song has one line or two shows in the
    /// distances.</summary>
    public static Found Parse(IEnumerable<SeenLine> seen)
    {
        var lines = seen.Select(l => l with { Text = SharedPlaylist.Clean(l.Text, 300) }).Where(l => l.Text.Length > 0 && l.Height > 0).ToList();
        var texts = lines.Where(l => l.Text.Length > 1 && !Count.IsMatch(l.Text) && (!Symbols.IsMatch(l.Text) || NumberTitle.IsMatch(l.Text))).ToList();
        if (texts.Count == 0) return new Found(null, []);
        // The left edge most lines share: titles and artists. Albums and lengths stand further right, numbers left of it.
        var (edge, most) = (0.0, 0);
        foreach (var x in texts.Select(l => l.X).Order())
        {
            var count = texts.Count(l => Math.Abs(l.X - x) <= 0.025);
            if (count > most) (edge, most) = (x, count);
        }
        // An explicit mark before the artist moves the name a little to the right.
        var column = texts.Where(l => l.X >= edge - 0.03 && l.X <= edge + 0.09).OrderBy(l => l.Middle).ToList();
        var times = lines.Select(l => (l.Middle, Time: OnlyTime.Match(l.Text) is { Success: true } m ? PlaylistFiles.ParseDuration(m.Groups[1].Value) : null)).Where(t => t.Time is not null).ToList();
        var limit = RowGap(column);
        var groups = new List<List<SeenLine>>();
        foreach (var line in column)
        {
            if (limit > 0 && groups.Count > 0 && line.Middle - groups[^1][^1].Middle < limit) groups[^1].Add(line);
            else groups.Add([line]);
        }
        var usual = groups.Select(g => g[0].Height).Order().ElementAt(groups.Count / 2);
        var start = 1.0;
        var songs = new List<PlaylistFileEntry>();
        foreach (var group in groups)
        {
            var words = group.Where(l => !IsNoise(l.Text) || NumberTitle.IsMatch(l.Text)).ToList();
            if (words.Count == 0) continue;
            var first = words[0];
            // Much larger than the songs: the playlist's name.
            if (first.Height > usual * 1.5) continue;
            var (top, bottom) = (group[0].Y - group[0].Height * 0.5, group[^1].Y + group[^1].Height * 1.5);
            PlaylistFileEntry song;
            if (limit > 0)
            {
                // Alone between rows of two: a heading or a button.
                if (words.Count < 2) continue;
                song = Song(string.Join(' ', words.SkipLast(1).Select(l => l.Text)), words[^1].Text);
            }
            else
            {
                var beside = texts.Where(l => l.X > edge + 0.09 && Math.Abs(l.Middle - first.Middle) < first.Height * 0.6).OrderBy(l => l.X).ToList();
                if (beside.Count > 0) song = new PlaylistFileEntry { Title = first.Text, Artist = beside[0].Text, Album = beside.Count > 1 ? beside[1].Text : "" };
                else if (Parse(first.Text).Songs is [{ } one, ..]) song = one;
                else continue;
            }
            if (song.Duration is null && times.FindIndex(t => t.Middle >= top && t.Middle <= bottom) is >= 0 and var at) song = song with { Duration = times[at].Time };
            songs.Add(song);
            start = Math.Min(start, first.Y);
        }
        var name = texts.Where(l => l.Y < start && l.Height > usual * 1.5 && !IsNoise(l.Text)).MaxBy(l => l.Height)?.Text;
        return new Found(name, [.. songs.Take(MaxSongs)]);
    }

    /// <summary>A row's two lines. A YouTube video's title often holds the artist already, under it stands the channel.</summary>
    private static PlaylistFileEntry Song(string title, string credits)
    {
        static string Letters(string text) => new([.. text.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
        var (artist, album) = Credits(credits);
        if (Split(title) is var (first, second))
        {
            var (channel, name) = (Letters(artist), Letters(first));
            if (name.Length > 0 && (channel.StartsWith(name, StringComparison.Ordinal) || name.StartsWith(channel, StringComparison.Ordinal)
                || channel.EndsWith("vevo", StringComparison.Ordinal) || channel.EndsWith("official", StringComparison.Ordinal)))
                return new PlaylistFileEntry { Title = Unquoted(second), Artist = first };
        }
        return new PlaylistFileEntry { Title = title, Artist = artist, Album = album };
    }

    /// <summary>Where the distance between two lines says a new song begins; 0 when every line is one.</summary>
    private static double RowGap(List<SeenLine> lines)
    {
        var gaps = lines.Zip(lines.Skip(1), (a, b) => b.Middle - a.Middle).Order().ToList();
        if (gaps.Count == 0) return 0;
        // One song: its two lines stand closer than two rows would.
        if (gaps.Count == 1) return gaps[0] < lines[0].Height * 2.2 ? gaps[0] * 1.5 : 0;
        var (best, limit) = (1.22, 0.0);
        for (var i = 1; i < gaps.Count; i++)
        {
            var share = (double)i / gaps.Count;
            if (gaps[i - 1] <= 0 || share is < 0.34 or > 0.8) continue;
            var ratio = gaps[i] / gaps[i - 1];
            if (ratio > best) (best, limit) = (ratio, Math.Sqrt(gaps[i] * gaps[i - 1]));
        }
        return limit;
    }

    // MARK: What isn't a song

    /// <summary>Buttons, headings, counts and bare numbers of the services' pages, in the app's three languages.</summary>
    internal static bool IsNoise(string text)
    {
        text = text.Trim();
        return text.Length < 2 || Symbols.IsMatch(text) || Count.IsMatch(text) || Views.IsMatch(text) || Words.Contains(text.ToLowerInvariant());
    }

    /// <summary>What the services write before the artist.</summary>
    private static readonly HashSet<string> Kinds =
    [
        "song", "songs", "video", "music video", "single", "ep", "titel", "lied", "musikvideo", "utwór", "teledysk", "wideo",
        "explicit", "lyrics", "songtext", "tekst", "youtube music", "spotify", "soundcloud", "apple music",
    ];

    private static readonly HashSet<string> Words =
    [
        "shuffle", "shuffle play", "play", "play all", "pause", "download", "downloaded", "add", "add songs", "add to this playlist", "follow", "following", "share", "edit",
        "sort", "lyrics", "explicit", "songs", "video", "search", "library", "your library", "premium", "browse", "listen now", "explore", "samples", "up next",
        "now playing", "queue", "playlist", "public playlist", "private playlist", "title", "artist", "album", "date added", "duration", "time", "find in playlist",
        "recommended songs", "see all", "show more", "save", "saved", "more",
        "zufällige wiedergabe", "zufall", "zufallswiedergabe", "abspielen", "wiedergabe", "wiedergeben", "herunterladen", "heruntergeladen", "hinzufügen", "folgen", "teilen",
        "bearbeiten", "sortieren", "songtext", "titel", "startseite", "suche", "suchen", "mediathek", "bibliothek", "deine bibliothek", "entdecken", "warteschlange",
        "öffentliche playlist", "private playlist", "interpret", "künstler", "künstler:in", "hinzugefügt am", "dauer", "jetzt hören", "empfohlene songs", "mehr anzeigen", "speichern",
        "odtwórz", "odtwarzaj losowo", "losowo", "odtwarzanie losowe", "pobierz", "pobrano", "dodaj", "obserwuj", "udostępnij", "edytuj", "sortuj", "tekst", "utwór", "utwory", "szukaj", "biblioteka",
        "twoja biblioteka", "strona główna", "eksploruj", "kolejka", "playlista", "publiczna playlista", "prywatna playlista", "tytuł", "wykonawca", "data dodania", "czas", "zapisz",
    ];

    private const string Time = @"(?:\d{1,2}:)?\d{1,2}:\d{2}";
    private static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex OnlyTime = R($@"^[\[(]?({Time})[\])]?$");
    private static readonly Regex LeadingTime = R($@"^[\[(]?{Time}[\])]?\s*(?:[-–—|.]\s)?\s*(?=\S)");
    private static readonly Regex TrailingTime = R($@"^(.*\S)\s*[\s\[(•·|]\s*[\[(]?({Time})[\])]?$");
    private static readonly Regex OpenDash = R(@"[-–—|]$");
    private static readonly Regex Bullet = R(@"^(?:[•·●▪‣◦*>►▶♪♫☐✓]+|[-–—](?=\s))\s*");
    private static readonly Regex Number = R(@"^(?:#\d{1,4}[.):]?\s+|\d{1,4}\s?[.)\]:](?:\s+|(?=[^\s\d])))");
    private static readonly Regex DashedNumber = R(@"^\d{1,3}\s*[-–—]\s+(.+\s[-–—|]\s.+)$");
    private static readonly Regex BareNumber = R(@"^\s*(\d{1,4})[\s\t]+\S");
    private static readonly Regex BareNumberStart = R(@"^\d{1,4}[\s\t]+(?=\S)");
    private static readonly Regex By = R(@"^(.+)\s+(?:by|von|autorstwa)\s+(.+)$");
    private static readonly Regex LinkPattern = R(@"https?://\S+");
    private static readonly Regex Quoted = R("""^["“”„«»']\s*(.+?)\s*["“”„«»']$""");
    private static readonly Regex Explicit = R(@"^(?:\[E\]|E|🅴)\s+(?=\S)");
    private static readonly Regex Topic = R(@"\s+-\s+Topic$");
    /// <summary>No letters at all.</summary>
    private static readonly Regex Symbols = R(@"^[^\p{L}]+$");
    /// <summary>"1979": in a picture a title, in a text the place in the list.</summary>
    private static readonly Regex NumberTitle = R(@"^\d{2,4}$");
    private static readonly Regex Count = R(@"^(?:ca\. |about )?\d[\d.,\s]*\s*(?:songs?|titel|titles?|tracks?|utwor\w*|utwór|piosen\w*|lieder|min\b|std\b|godz\b|hrs?\b|h\b|likes?|saves?|followers?|gefällt).*$");
    private static readonly Regex Views = R(@"^(?:\d[\d.,\s]*\s*(?:[KMB]|Tsd\.|Mio\.|Mrd\.|tys\.|mln|mld)?\s*(?:views?|aufrufe|wyświetle\w*)\b.*|vor \d+ \S+|\d+ \S+ (?:ago|temu))$");
}
