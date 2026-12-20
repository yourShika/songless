using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Discord;

/// <summary>
/// The texts of the Discord status. Discord takes at least 2 characters and at most 128 bytes of
/// UTF-8: "♪" is three, a Polish "ł" two.
/// Swift: DiscordText.swift.
/// </summary>
public static class DiscordText
{
    public const int MaxBytes = 128;

    /// <summary>The text as Discord takes it: one too long ends with "…", at a word where one ends nearby; one of a single
    /// letter gets a space.</summary>
    public static string Clip(string text, int maxBytes = MaxBytes)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length < 2) return text.PadRight(2);
        if (Size(text) <= maxBytes) return text;
        var bytes = Size("…");
        var end = 0;
        // Whole letters only: one can be several code units (an emoji).
        while (end < text.Length)
        {
            var length = StringInfo.GetNextTextElementLength(text, end);
            bytes += Size(text.Substring(end, length));
            if (bytes > maxBytes) break;
            end += length;
        }
        var kept = text[..end];
        // Back to the last whole word, unless that takes off more than a quarter (one very long word).
        if (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            var space = kept.Length - 1;
            while (space >= 0 && !char.IsWhiteSpace(kept[space])) space--;
            if (space >= 0 && Size(kept[..space]) * 4 >= maxBytes * 3) kept = kept[..space];
        }
        return kept.TrimEnd(' ', '\t', '\r', '\n', '\u00A0', ',', ';', ':', '·', '-', '–') + "…";
    }

    public static int Size(string text) => Encoding.UTF8.GetByteCount(text);
}
