using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Library;

// Finding a song by a line of its lyrics, in the lyrics this device has kept: local only. Port of
// Sources/SonglessLogic/LyricsSearch.swift, the same rules; both run Fixtures/lyrics-search.json.

/// <summary>One song's lyrics as the search reads them: folded to plain lowercase letters, with where each line starts. About
/// as large as the text itself (1 to 3 KB a song).</summary>
public sealed class LyricsSearchEntry
{
    public string Id { get; }
    /// <summary>All lines in one, a space before, between and after the words.</summary>
    internal byte[] Text { get; }
    /// <summary>Where each line starts in <see cref="Text"/>, and its place in the lyrics (lines without a letter are left
    /// out).</summary>
    internal (int Offset, int Line)[] Starts { get; }

    private LyricsSearchEntry(string id, byte[] text, (int, int)[] starts)
    {
        Id = id;
        Text = text;
        Starts = starts;
    }

    /// <summary>Null when there is nothing to look for ("Instrumental" alone).</summary>
    public static LyricsSearchEntry? Make(string id, Lyrics lyrics)
    {
        var text = new List<byte> { 0x20 };
        var starts = new List<(int, int)>();
        for (var i = 0; i < lyrics.Lines.Count; i++)
        {
            var folded = LyricsSearch.Fold(lyrics.Lines[i].Text);
            if (folded.Length == 0) continue;
            starts.Add((text.Count, i));
            text.AddRange(Encoding.UTF8.GetBytes(folded));
            text.Add(0x20);
        }
        return starts.Count > 1 ? new LyricsSearchEntry(id, [.. text], [.. starts]) : null;
    }

    /// <summary>The lyrics' line at a place in <see cref="Text"/>.</summary>
    internal int LineAt(int offset)
    {
        int low = 0, high = Starts.Length;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (Starts[mid].Offset <= offset) low = mid + 1;
            else high = mid;
        }
        return Starts[Math.Max(0, low - 1)].Line;
    }
}

public static class LyricsSearch
{
    /// <summary>At most this many songs for one query.</summary>
    public const int MaxHits = 20;

    /// <summary>A song and the line's place in its lyrics.</summary>
    public sealed record Hit(string Id, int Line);

    /// <summary>Lowercase without accents and marks, one space between words: "Don't Stop, Believin'" is "dont stop
    /// believin".</summary>
    public static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        var gap = false;
        void Add(string letters)
        {
            if (gap && sb.Length > 0) sb.Append(' ');
            gap = false;
            sb.Append(letters);
        }
        string plain;
        // Half of a surrogate pair can't be normalized.
        try { plain = text.Normalize(NormalizationForm.FormKD); }
        catch (ArgumentException) { plain = text; }
        foreach (var upper in plain.EnumerateRunes())
        {
            var rune = Rune.ToLowerInvariant(upper);
            switch (rune.Value)
            {
                case 'ς': Add("σ"); continue;
                case 'ł': Add("l"); continue;
                case 'ø': Add("o"); continue;
                case 'đ': Add("d"); continue;
                case 'ß' or 'ẞ': Add("ss"); continue;
                case 'æ': Add("ae"); continue;
                case 'œ': Add("oe"); continue;
                case '\'' or '’' or '‘' or '`' or '´' or 'ʼ': continue;
            }
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark: break;
                case UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
                    or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber:
                    Add(rune.ToString());
                    break;
                default: gap = true; break;
            }
        }
        return sb.ToString();
    }

    private static string[] Words(string query) => Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether a query is worth looking for in lyrics: three words, two longer ones, or a few characters of a script
    /// without spaces. Less would find every second song.</summary>
    public static bool IsWorthIt(string query)
    {
        var words = Words(query);
        var letters = words.Sum(w => w.EnumerateRunes().Count());
        if (words.Any(w => w.EnumerateRunes().Any(IsSpaceless))) return letters >= 4;
        return words.Length >= 3 || words.Length == 2 && letters >= 9;
    }

    /// <summary>A letter of a script written without spaces (Thai, Japanese, Chinese, Korean): a word may start anywhere
    /// there.</summary>
    private static bool IsSpaceless(Rune rune) => rune.Value is >= 0x0E00 and < 0x0E80 or >= 0x3040;

    /// <summary>What to look for: the text at the start of a word.</summary>
    private static byte[] Needle(string text) => Encoding.UTF8.GetBytes(text.EnumerateRunes().FirstOrDefault() is var first && IsSpaceless(first) ? text : " " + text);

    /// <summary>Where the lyrics hold the query: its first line. First as it was typed (it may run over into the next line;
    /// the last word may be unfinished), then with all its words in any order within two lines.</summary>
    private static (int Line, bool Exact)? LineOf(byte[] phrase, byte[][] words, LyricsSearchEntry entry)
    {
        var text = entry.Text.AsSpan();
        if (text.IndexOf(phrase) is >= 0 and var offset) return (entry.LineAt(offset + 1), true);
        for (var i = 0; i < entry.Starts.Length; i++)
        {
            var end = i + 2 < entry.Starts.Length ? entry.Starts[i + 2].Offset : text.Length;
            if (!Holds(text[(entry.Starts[i].Offset - 1)..end], words)) continue;
            // The second line alone, when it has them all.
            if (i + 1 < entry.Starts.Length && Holds(text[(entry.Starts[i + 1].Offset - 1)..end], words)) return (entry.Starts[i + 1].Line, false);
            return (entry.Starts[i].Line, false);
        }
        return null;
    }

    private static bool Holds(ReadOnlySpan<byte> text, byte[][] words)
    {
        foreach (var word in words)
            if (text.IndexOf(word) < 0) return false;
        return true;
    }

    /// <summary>The songs whose lyrics hold the query, as typed first, each once, in the entries' order.</summary>
    public static IReadOnlyList<Hit> Hits(string query, IEnumerable<LyricsSearchEntry> entries, int max = MaxHits)
    {
        if (!IsWorthIt(query)) return [];
        var words = Words(query);
        var phrase = Needle(string.Join(' ', words));
        var needles = words.Select(Needle).ToArray();
        List<Hit> exact = [], loose = [];
        foreach (var entry in entries)
        {
            if (LineOf(phrase, needles, entry) is not var (line, isExact)) continue;
            (isExact ? exact : loose).Add(new Hit(entry.Id, line));
            if (exact.Count >= max) break;
        }
        return [.. exact.Concat(loose).Take(max)];
    }
}
