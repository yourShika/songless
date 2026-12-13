using System.Globalization;
using System.Text;

namespace OpenMusic.Core;

/// <summary>
/// Translated lyrics: what is kept of a translation, how it finds its lines again, and translations that came with the
/// lyrics. Nothing here translates. Port of Sources/SonglessLogic/LyricsTranslation.swift, the same rules; both run
/// Fixtures/lyrics.json.
/// </summary>
public static class LyricsTranslation
{
    /// <summary>The languages lyrics can be translated into (Apple's Translation framework), offered by both apps.</summary>
    public static IReadOnlyList<string> Languages { get; } = ["ar", "de", "en", "es", "fr", "hi", "id", "it", "ja", "ko", "nl", "pl", "pt", "ru", "th",
        "tr", "uk", "vi", "zh-Hans", "zh-Hant"];

    /// <summary>A translated line is found by its text, not its place: another version of the same lyrics, and a chorus that
    /// comes back, get it as well. FNV-1a (64 bit) of the text with single spaces, in hex. Null for a line without a
    /// letter.</summary>
    public static string? Key(string line)
    {
        var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (!words.Any(w => w.EnumerateRunes().Any(Rune.IsLetter))) return null;
        var hash = 0xcbf2_9ce4_8422_2325UL;
        foreach (var b in Encoding.UTF8.GetBytes(string.Join(' ', words))) hash = unchecked((hash ^ b) * 0x100_0000_01b3UL);
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    /// <summary>The lines to translate, each text once, in the order they are sung.</summary>
    public static IReadOnlyList<(string Key, string Text)> Texts(Lyrics lyrics)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. lyrics.Lines.Select(l => (Key: Key(l.Text), Text: l.Text.Trim())).Where(l => l.Key is not null && seen.Add(l.Key)).Select(l => (l.Key!, l.Text))];
    }

    /// <summary>What to show below each line: null where there is no translation, or it says the same as the line.</summary>
    public static IReadOnlyList<string?> Below(Lyrics lyrics, IReadOnlyDictionary<string, string> translations) => [.. lyrics.Lines.Select(line =>
        Key(line.Text) is { } key && translations.GetValueOrDefault(key)?.Trim() is { Length: > 0 } text
            && !text.Equals(line.Text.Trim(), StringComparison.InvariantCultureIgnoreCase) ? text : null)];

    /// <summary>Whether <paramref name="translations"/> cover enough of these lyrics to be about them (half of the lines that
    /// can have one): else the song got other lyrics since.</summary>
    public static bool Covers(Lyrics lyrics, IReadOnlyDictionary<string, string> translations)
    {
        var keys = Texts(lyrics);
        return keys.Count > 0 && keys.Count(k => translations.ContainsKey(k.Key)) * 2 >= keys.Count;
    }

    /// <summary>Lyrics that bring their translation along: some synced lyrics hold each line twice, at the very same time,
    /// the second one translated. They come back as the sung lines and the text below each. Null when they aren't that way:
    /// less than three pairs, or lines that stand alone in more than a third of the cases.</summary>
    public static (Lyrics Lyrics, IReadOnlyList<string?> Below)? Included(Lyrics lyrics)
    {
        var all = lyrics.Lines;
        var lines = new List<LyricLine>();
        var below = new List<string?>();
        int pairs = 0, alone = 0, i = 0;
        while (i < all.Count)
        {
            var line = all[i];
            lines.Add(line);
            if (i + 1 < all.Count && line.Time is { } time && all[i + 1].Time == time && Key(line.Text) is { } key && Key(all[i + 1].Text) is { } next)
            {
                // Three at one time (text, translation, how it is spoken): not for us to tell apart.
                if (i + 2 < all.Count && all[i + 2].Time == time) return null;
                below.Add(key == next ? null : all[i + 1].Text);
                pairs++;
                i += 2;
            }
            else
            {
                below.Add(null);
                if (Key(line.Text) is not null) alone++;
                i++;
            }
        }
        return pairs >= 3 && alone * 2 <= pairs ? (lyrics with { Lines = lines }, below) : null;
    }
}
