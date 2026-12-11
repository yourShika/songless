using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Support;

/// <summary>
/// Takes the upload noise out of a song title for display: "(Official Video)", "[Lyrics]", "【MV】", "| Official Audio"
/// and the like (Swift: <c>TitleNoise</c> in <c>Sources/OpenMusicCore/Support/TitleNoise.swift</c>, the same rules).
/// Display only: <see cref="Track.Title"/> stays as the service sent it, so matching, search, downloads, sync and
/// everything else keep the original. Settings › Now Playing › Clean Up Song Titles turns it off
/// (<see cref="Enabled"/>).
/// </summary>
/// <remarks>
/// The rules, applied in order (both platforms; every case in
/// <c>windows/tests/OpenMusic.Core.Tests/Fixtures/title-noise-cases.json</c> must give the same result in Swift and C#):
/// <list type="number">
/// <item>Bracketed segments — ( ), [ ], 【 】, （ ）, ［ ］, 〔 〕 — innermost first, are removed when every word in them
/// is a noise word and at least one is a strong one ("Official", "Video", "Lyrics", "HD", "MV"…; weak words such as
/// "Music", "with", "new" or a year only count next to a strong one) or they hold "out now". A segment that held only
/// removed segments goes too. So "(Official Remix)", "(Live Video)" and "(feat. X)" stay whole. 「 」 quote a song's
/// name and are never removed.</item>
/// <item>Trailing tails after " | ", " ｜ " or " // " outside brackets that are all noise ("Song | Official Video")
/// are removed, repeatedly, as long as words stay before them. After " - ", " – " or " — " a tail goes only when it
/// has two or more words with a strong one ("Song - Official Video") or another separator stays before it
/// ("Artist - Song - Lyrics"): in "India.Arie - Video" or "Charli XCX - Official" the tail is the song.</item>
/// <item>A trailing run of noise words outside brackets that starts with an "official" word and holds another strong
/// word ("Song Official Music Video") is cut, when words stay before it. Once something went, a trailing run of
/// quality tags ("HD", "Full HD", "4K"…) outside brackets is cut too ("Song [Official Audio] HD").</item>
/// <item>If anything went: spaces next to brackets and double spaces are tidied, and separators left dangling at
/// either end are trimmed. A result without a word gives back the original.</item>
/// </list>
/// "Outside brackets" means outside any open/close punctuation pair (Unicode Ps/Pe, so 「 」 and ［ ］ count, but not
/// the German low quotes ‚ „ ⹂, which close with other quotes).
/// Words are runs of letters, digits and combining marks, compared after NFKD, without nonspacing marks and with
/// A–Z lowercased ("VIDÉO" and "ＭＶ" match). "M/V", "M V", "M.V" and "M-V" count as "mv".
/// </remarks>
public static class TitleNoise
{
    /// <summary>The setting's key in a backup (and the iPhone's UserDefaults key).</summary>
    public const string SettingKey = "nowPlaying.cleanTitles";

    private static volatile bool _enabled = true;

    /// <summary>Settings › Now Playing › Clean Up Song Titles (on by default). Read by <see cref="Track.DisplayTitle"/>.</summary>
    public static bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            EnabledChanged?.Invoke();
        }
    }

    /// <summary>Raised on the thread that changed <see cref="Enabled"/>, after the change, so shown titles can refresh.</summary>
    public static event Action? EnabledChanged;

    /// <summary>The title as shown: cleaned when <see cref="Enabled"/>, else as it is.</summary>
    public static string Display(string title) => Enabled ? Clean(title) : title;

    // Words compare folded (see Fold). Keep these lists identical to TitleNoise.swift.
    private static readonly HashSet<string> Official = new(StringComparer.Ordinal)
    {
        "official", "officiel", "officielle", "oficial", "oficiales", "offiziell", "offizielles", "offizielle",
        "offizieller", "oficjalny", "oficjalne", "oficjalna", "ufficiale", "officieel", "officiell",
    };

    private static readonly HashSet<string> Strong = new(StringComparer.Ordinal)
    {
        "official", "officiel", "officielle", "oficial", "oficiales", "offiziell", "offizielles", "offizielle",
        "offizieller", "oficjalny", "oficjalne", "oficjalna", "ufficiale", "officieel", "officiell",
        "video", "videos", "videoclip", "videoclipe", "clipe", "clip", "klip", "wideoklip", "musikvideo", "musicvideo",
        "teledysk", "visualizer", "visualiser", "audio", "lyrics", "lyric", "letra", "letras", "paroles", "songtext",
        "tekst", "hd", "hq", "uhd", "fhd", "hdr", "4k", "8k", "480p", "720p", "1080p", "1440p", "2160p", "mv",
        "explicit",
    };

    private static readonly HashSet<string> Weak = new(StringComparer.Ordinal)
    {
        "music", "musique", "musica", "musical", "musik", "muzyka", "muzyczny", "piosenki", "with", "and", "en", "con",
        "y", "et", "und", "i", "de", "the", "out", "now", "new", "full", "only", "high", "quality",
    };

    /// <summary>Quality tags Rule 3 cuts off the end once something else went.</summary>
    private static readonly HashSet<string> Quality = new(StringComparer.Ordinal)
    {
        "hd", "hq", "uhd", "fhd", "hdr", "4k", "8k", "480p", "720p", "1080p", "1440p", "2160p",
    };

    private const string Openers = "([【（［〔";
    private const string Closers = ")]】）］〕";
    // Open punctuation that closes with something other than close punctuation: not a bracket for Depths.
    private const string LowQuotes = "\u201A\u201E\u2E42";
    private static readonly string[] Separators = [" | ", " ｜ ", " // ", " - ", " – ", " — "];
    // Separators[DashSeparators..] can also part an artist from the song ("India.Arie - Video").
    private const int DashSeparators = 3;
    private const string Dangling = "-–—|｜/:·•,";
    private static readonly string[] MvGaps = ["/", " ", ".", "-"];

    private readonly record struct Token(int Start, int End, string Word);

    /// <summary>The title without upload noise; the title itself when nothing is noise or nothing else would stay.</summary>
    public static string Clean(string title)
    {
        if (string.IsNullOrEmpty(title)) return title;
        var removed = false;
        var s = RemoveBrackets(title, ref removed);
        s = RemoveTails(s, ref removed);
        s = RemoveTrailingRun(s, ref removed);
        if (!removed) return title;
        s = RemoveQualityRun(s);
        var tidy = Tidy(s);
        return Tokenize(tidy).Count == 0 ? title : tidy;
    }

    // MARK: Rule 1: bracketed segments

    private sealed class Frame(char opener)
    {
        public char Opener { get; } = opener;
        public StringBuilder Text { get; } = new();
        public bool RemovedInside { get; set; }
    }

    private static string RemoveBrackets(string s, ref bool removed)
    {
        var stack = new List<Frame> { new('\0') };
        foreach (var c in s)
        {
            var top = stack[^1];
            if (Openers.Contains(c, StringComparison.Ordinal))
            {
                stack.Add(new Frame(c));
                continue;
            }
            var closer = Closers.IndexOf(c, StringComparison.Ordinal);
            if (closer >= 0 && stack.Count > 1 && Openers.IndexOf(top.Opener, StringComparison.Ordinal) == closer)
            {
                stack.RemoveAt(stack.Count - 1);
                var parent = stack[^1];
                var content = top.Text.ToString();
                var words = Tokenize(content);
                if (IsNoise(words) || (top.RemovedInside && words.Count == 0))
                {
                    parent.Text.Append(' ');
                    parent.RemovedInside = true;
                    removed = true;
                }
                else
                {
                    parent.Text.Append(top.Opener).Append(content).Append(c);
                }
                continue;
            }
            top.Text.Append(c);
        }
        // Unclosed brackets stay as they were written.
        while (stack.Count > 1)
        {
            var top = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            stack[^1].Text.Append(top.Opener).Append(top.Text);
        }
        return stack[0].Text.ToString();
    }

    // MARK: Rule 2: " - Official Video" tails

    private static string RemoveTails(string s, ref bool removed)
    {
        while (true)
        {
            var depth = Depths(s);
            var (cut, length, kind) = LastSeparator(s, depth, s.Length);
            if (cut < 0) return s;
            var head = s[..cut];
            var tail = Tokenize(s[(cut + length)..]);
            if (!IsNoise(tail) || Tokenize(head).Count == 0) return s;
            if (kind >= DashSeparators && !(tail.Count >= 2 && tail.Exists(w => Strong.Contains(w.Word)))
                && LastSeparator(s, depth, cut).Position < 0) return s;
            s = head;
            removed = true;
        }
    }

    /// <summary>The last separator outside brackets that ends by <paramref name="end"/>: its position (-1 when there is
    /// none), length and index in <see cref="Separators"/>.</summary>
    private static (int Position, int Length, int Kind) LastSeparator(string s, int[] depth, int end)
    {
        for (var p = end - 1; p >= 0; p--)
        {
            if (depth[p] != 0) continue;
            for (var k = 0; k < Separators.Length; k++)
            {
                var separator = Separators[k];
                if (p + separator.Length <= end && string.CompareOrdinal(s, p, separator, 0, separator.Length) == 0)
                    return (p, separator.Length, k);
            }
        }
        return (-1, 0, -1);
    }

    // MARK: Rule 3: "Song Official Music Video"

    private static string RemoveTrailingRun(string s, ref bool removed)
    {
        var words = Tokenize(s);
        var start = words.Count;
        while (start > 0 && IsNoiseWord(words[start - 1].Word)) start--;
        var official = -1;
        for (var i = start; i < words.Count; i++)
        {
            if (Official.Contains(words[i].Word)) { official = i; break; }
        }
        if (official <= 0) return s;
        var another = false;
        for (var i = official + 1; i < words.Count; i++)
        {
            if (Strong.Contains(words[i].Word) && !Official.Contains(words[i].Word)) { another = true; break; }
        }
        if (!another || Depths(s)[words[official].Start] != 0) return s;
        removed = true;
        return s[..words[official].Start];
    }

    private static string RemoveQualityRun(string s)
    {
        var words = Tokenize(s);
        var start = words.Count;
        while (start > 0 && (Quality.Contains(words[start - 1].Word) || words[start - 1].Word == "full")) start--;
        var quality = false;
        for (var i = start; i < words.Count; i++) quality |= Quality.Contains(words[i].Word);
        if (start == 0 || !quality || Depths(s)[words[start].Start] != 0) return s;
        return s[..words[start].Start];
    }

    // MARK: Rule 4: tidying

    private static string Tidy(string s)
    {
        var b = new StringBuilder(s.Length);
        var i = 0;
        while (i < s.Length)
        {
            Rune.DecodeFromUtf16(s.AsSpan(i), out var rune, out var n);
            if (Rune.IsWhiteSpace(rune))
            {
                var j = i + n;
                while (j < s.Length)
                {
                    Rune.DecodeFromUtf16(s.AsSpan(j), out var next, out var m);
                    if (!Rune.IsWhiteSpace(next)) break;
                    j += m;
                }
                var before = b.Length > 0 && Openers.Contains(b[^1], StringComparison.Ordinal);
                var after = j < s.Length && Closers.Contains(s[j], StringComparison.Ordinal);
                if (!before && !after) b.Append(' ');
                i = j;
                continue;
            }
            b.Append(s, i, n);
            i += n;
        }
        var start = 0;
        var end = b.Length;
        while (start < end && (b[start] == ' ' || Dangling.Contains(b[start], StringComparison.Ordinal))) start++;
        while (end > start && (b[end - 1] == ' ' || Dangling.Contains(b[end - 1], StringComparison.Ordinal))) end--;
        return b.ToString(start, end - start);
    }

    // MARK: Words

    private static bool IsNoiseWord(string word) => Strong.Contains(word) || Weak.Contains(word) || IsYear(word);

    private static bool IsYear(string word) =>
        word.Length == 4 && (word.StartsWith("19", StringComparison.Ordinal) || word.StartsWith("20", StringComparison.Ordinal))
        && word.All(c => c is >= '0' and <= '9');

    /// <summary>Every word is noise and at least one is a strong noise word, or "out" "now" stand in it.</summary>
    private static bool IsNoise(List<Token> words)
    {
        if (words.Count == 0) return false;
        var strong = false;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i].Word;
            if (!IsNoiseWord(w)) return false;
            if (Strong.Contains(w) || (w == "out" && i + 1 < words.Count && words[i + 1].Word == "now")) strong = true;
        }
        return strong;
    }

    /// <summary>Bracket depth before each UTF-16 position: any open punctuation (Ps, but not <see cref="LowQuotes"/>)
    /// opens, any close punctuation (Pe) closes, never below 0.</summary>
    private static int[] Depths(string s)
    {
        var depths = new int[s.Length + 1];
        var depth = 0;
        for (var i = 0; i < s.Length; i++)
        {
            depths[i] = depth;
            var category = CharUnicodeInfo.GetUnicodeCategory(s, i);
            if (category == UnicodeCategory.OpenPunctuation && !LowQuotes.Contains(s[i], StringComparison.Ordinal)) depth++;
            else if (category == UnicodeCategory.ClosePunctuation && depth > 0) depth--;
        }
        depths[s.Length] = depth;
        return depths;
    }

    private static bool IsWordRune(Rune r) => Rune.GetUnicodeCategory(r) is UnicodeCategory.UppercaseLetter
        or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
        or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.NonSpacingMark
        or UnicodeCategory.SpacingCombiningMark;

    private static List<Token> Tokenize(string s)
    {
        var words = new List<Token>();
        var start = -1;
        var i = 0;
        while (i < s.Length)
        {
            Rune.DecodeFromUtf16(s.AsSpan(i), out var rune, out var n);
            var word = IsWordRune(rune);
            if (word && start < 0) start = i;
            else if (!word && start >= 0)
            {
                words.Add(new Token(start, i, Fold(s[start..i])));
                start = -1;
            }
            i += n;
        }
        if (start >= 0) words.Add(new Token(start, s.Length, Fold(s[start..])));
        // "M/V", "M V", "M.V", "M-V" are one word, "mv".
        for (var k = words.Count - 2; k >= 0; k--)
        {
            if (words[k].Word == "m" && words[k + 1].Word == "v" && MvGaps.Contains(s[words[k].End..words[k + 1].Start]))
            {
                words[k] = new Token(words[k].Start, words[k + 1].End, "mv");
                words.RemoveAt(k + 1);
            }
        }
        return words;
    }

    /// <summary>NFKD, nonspacing marks dropped, A–Z lowercased (only ASCII: noise words are ASCII).</summary>
    private static string Fold(string word)
    {
        var d = word.Normalize(NormalizationForm.FormKD);
        var b = new StringBuilder(d.Length);
        foreach (var rune in d.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark) continue;
            if (rune.Value is >= 'A' and <= 'Z') b.Append((char)(rune.Value + 32));
            else b.Append(rune.ToString());
        }
        return b.ToString();
    }
}
