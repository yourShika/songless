using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Support;

// The songs of a long DJ set, read from the description its uploader wrote ("12:34 Artist - Title"). Port of
// Sources/SonglessLogic/Tracklist.swift, the same rules; both run Fixtures/tracklists.json.

/// <summary>One song of a set.</summary>
/// <param name="Start">Where it starts in the set, seconds.</param>
public sealed partial record TracklistEntry(
    [property: JsonPropertyName("start")] double Start, [property: JsonPropertyName("title")] string Title, [property: JsonPropertyName("artist")] string? Artist = null)
{
    /// <summary>"Artist - Title", or the title alone.</summary>
    [JsonIgnore] public string Text => Artist is null ? Title : $"{Artist} - {Title}";

    private static readonly HashSet<string> Unknown = new(StringComparer.OrdinalIgnoreCase) { "id", "???", "??", "?", "unknown", "unreleased", "unreleased id" };

    /// <summary>What to search a service for: without the label and other notes in square brackets. Null for a song the
    /// uploader doesn't know either ("ID - ID") and for an intro.</summary>
    [JsonIgnore]
    public string? SearchText
    {
        get
        {
            var name = Notes.Replace(Title, "").Trim();
            if (Unknown.Contains(name) || Artist is null && name.ToLowerInvariant() is "intro" or "outro") return null;
            return Notes.Replace(Text, "").Trim() is { Length: > 0 } clean ? clean : null;
        }
    }

    [GeneratedRegex(@"\s*\[[^\]]*\]")] private static partial Regex Notes { get; }
}

public sealed partial record Tracklist([property: JsonPropertyName("entries")] IReadOnlyList<TracklistEntry> Entries)
{
    /// <summary>Shorter songs are no sets.</summary>
    public const double MinLength = 15 * 60;
    public const int MaxEntries = 300;
    /// <summary>Back goes to the song before only this soon after a song's start, as the player's own Previous does.</summary>
    internal const double Restart = 3;

    /// <summary>Reads a description. Null unless it lists at least three songs at times that rise and reach well into the
    /// set: nothing shown is better than wrong marks.</summary>
    public static Tracklist? Parse(string description, double? duration)
    {
        if (duration < MinLength || Encoding.UTF8.GetByteCount(description) > 200_000) return null;
        var entries = new List<TracklistEntry>();
        var dropped = 0;
        // A line with nothing but a time: the song is on the next one.
        double? waiting = null;
        void Add(double start, string text)
        {
            if (entries.Count >= MaxEntries) return;
            if (entries.Count > 0 && start <= entries[^1].Start || start >= duration)
            {
                dropped++;
                return;
            }
            var chars = new StringInfo(text);
            var kept = chars.LengthInTextElements > 200 ? chars.SubstringByTextElements(0, 200) : text;
            entries.Add(SongListText.Split(kept, marks: [" - ", " – ", " — "]) is var (artist, title) ? new TracklistEntry(start, title, artist) : new TracklistEntry(start, kept));
        }
        foreach (var raw in Breaks.Split(description))
        {
            var line = Link.Replace(raw, " ").Trim();
            if (line.Length == 0) continue;
            if (TimeIn(line) is not var (start, rest))
            {
                if (waiting is { } time && Clean(line) is var song && HasLetters(song)) Add(time, song);
                waiting = null;
                continue;
            }
            var text = Clean(rest);
            if (HasLetters(text))
            {
                Add(start, text);
                waiting = null;
            }
            else waiting = start;
        }
        if (entries.Count < 3 || dropped * 4 > entries.Count) return null;
        var length = duration ?? entries[^1].Start;
        return length >= MinLength && entries[^1].Start >= length * 0.25 ? new Tracklist(entries) : null;
    }

    // MARK: Where the set is

    /// <summary>The song at <paramref name="time"/>. Null before the first one starts.</summary>
    public int? Index(double time)
    {
        int low = 0, high = Entries.Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (Entries[mid].Start <= time + 0.25) low = mid + 1;
            else high = mid;
        }
        return low > 0 ? low - 1 : null;
    }

    /// <summary>Where the next song starts; null in the last one.</summary>
    public double? Next(double after) => (Index(after) ?? -1) + 1 is var next && next < Entries.Count ? Entries[next].Start : null;

    /// <summary>Where this song starts, or the one before when this one just started; the set's start in the first one.</summary>
    public double Previous(double before)
    {
        if (Index(before) is not { } index) return 0;
        if (before - Entries[index].Start > Restart) return Entries[index].Start;
        return index > 0 ? Entries[index - 1].Start : 0;
    }

    /// <summary>Where song <paramref name="index"/> ends: where the next one starts, or the end of the set.</summary>
    public double? End(int index, double? duration) => index + 1 < Entries.Count ? Entries[index + 1].Start : duration;

    public bool Equals(Tracklist? other) => other is not null && Entries.SequenceEqual(other.Entries);
    public override int GetHashCode() => HashCode.Combine(Entries.Count, Entries.Count > 0 ? Entries[0] : null);

    // MARK: Reading a line

    /// <summary>The line's first time, and the line without it (and without the end, in "00:00 - 03:45").</summary>
    private static (double Start, string Others)? TimeIn(string line)
    {
        foreach (Match found in Clock.Matches(line))
        {
            int Number(int i) => int.Parse(found.Groups[i].ValueSpan, CultureInfo.InvariantCulture);
            var hours = found.Groups[1].Success ? Number(1) : 0;
            if (found.Groups[1].Success && Number(2) > 59) continue;
            return (hours * 3600 + Number(2) * 60 + Number(3), line[..found.Index] + " " + line[(found.Index + found.Length)..]);
        }
        return null;
    }

    /// <summary>Without the number in front, bullets, and what is left over at either end.</summary>
    private static string Clean(string text)
    {
        text = Edge.Replace(text.Trim(), "");
        text = Edge.Replace(Leading.Replace(text, ""), "");
        return Spaces.Replace(Tail.Replace(text, ""), " ").Trim();
    }

    private static bool HasLetters(string text) => text.Contains('?') || text.EnumerateRunes().Any(r => Rune.IsLetter(r) || r.Value is >= '0' and <= '9');

    [GeneratedRegex(@"\r\n|[\n\r\u000B\u000C\u0085  ]")] private static partial Regex Breaks { get; }
    /// <summary>A time with its brackets, and the end of a range.</summary>
    [GeneratedRegex(@"[\[(<{]?\s*(?<![0-9:.,])(?:([0-9]{1,2}):)?([0-9]{1,3}):([0-5][0-9])(?![0-9:])(?:\s*[-–—]\s*(?:[0-9]{1,2}:)?[0-9]{1,3}:[0-5][0-9](?![0-9:]))?\s*[\])>}]?")]
    private static partial Regex Clock { get; }
    [GeneratedRegex(@"https?://\S+")] private static partial Regex Link { get; }
    [GeneratedRegex(@"^[\s\-–—|:.,~>•·●▪‣◦*►▶♪♫✓]+")] private static partial Regex Edge { get; }
    [GeneratedRegex(@"^(?:#\s?[0-9]{1,3}[.):]?\s*|[0-9]{1,3}\s?[.)\]:]\s*|[0-9]{1,3}\s+[-–—]\s+|0[0-9]\s+)")] private static partial Regex Leading { get; }
    [GeneratedRegex(@"[\s\-–—|:,~•·]+$")] private static partial Regex Tail { get; }
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces { get; }
}
