using System.Globalization;
using System.Text;

namespace OpenMusic.Core.Support;

/// <summary>
/// The command palette's search: how well what was typed fits a name, without regard to case, accents and the order of
/// the words. A word fits where a name starts with it, where one of its words does, anywhere inside, as the words'
/// first letters ("np" finds New Playlist), or with letters left out ("equlizer" finds Equalizer).
/// </summary>
public static class FuzzyMatch
{
    /// <summary>Higher is better; null: it doesn't fit. Every word typed has to be found in <paramref name="name"/> or,
    /// worth less, in <paramref name="more"/> (an artist, a description, the name in another language).</summary>
    public static double? Score(string typed, string name, string more = "")
    {
        var words = Words(Fold(typed));
        if (words.Count == 0) return 0;
        var folded = Fold(name);
        var details = more.Length == 0 ? "" : Fold(more);
        double sum = 0;
        foreach (var word in words)
        {
            var here = Word(word, folded);
            // Letters left out only count in the name: in a long description nearly everything would fit.
            var there = details.Length == 0 ? 0 : Plain(word, details) * 0.5;
            var best = Math.Max(here, there);
            if (best <= 0) return null;
            sum += best;
        }
        var score = sum / words.Count;
        // The whole of it in the order typed beats the same words elsewhere, and a short name one that says more.
        var whole = string.Join(' ', words);
        if (folded == whole) score += 30;
        else if (folded.StartsWith(whole, StringComparison.Ordinal)) score += 15;
        else if (words.Count > 1 && folded.Contains(whole, StringComparison.Ordinal)) score += 8;
        return score - Math.Min(folded.Length, 60) * 0.1;
    }

    private static double Word(string word, string text)
    {
        var plain = Plain(word, text);
        if (plain > 0 || word.Length < 2) return plain;
        return Initials(word, text) ? 55 : Loose(word, text);
    }

    private static double Plain(string word, string text)
    {
        var best = 0.0;
        for (var at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            if (at == 0) return 100;
            best = Math.Max(best, text[at - 1] == ' ' ? 85 : word.Length > 1 ? 60 : 0);
            if (best >= 85) break;
        }
        return best;
    }

    /// <summary>The first letters of consecutive words.</summary>
    private static bool Initials(string word, string text)
    {
        var initials = string.Concat(Words(text).Select(w => w[0]));
        return initials.Contains(word, StringComparison.Ordinal);
    }

    /// <summary>The letters in their order within one word of the name, starting where it starts, with few left out.</summary>
    private static double Loose(string word, string text)
    {
        if (word.Length < 3) return 0;
        var best = 0.0;
        foreach (var candidate in Words(text))
        {
            if (candidate[0] != word[0] || candidate.Length < word.Length) continue;
            var (i, last) = (0, 0);
            for (var k = 0; k < candidate.Length && i < word.Length; k++)
                if (candidate[k] == word[i]) (i, last) = (i + 1, k);
            if (i < word.Length) continue;
            var skipped = last + 1 - word.Length;
            if (skipped > word.Length) continue;
            best = Math.Max(best, 45 - 3.0 * skipped);
        }
        return best;
    }

    private static List<string> Words(string folded) => [.. folded.Split(' ', StringSplitOptions.RemoveEmptyEntries)];

    /// <summary>Small letters without accents; everything that isn't a letter or digit is a space.</summary>
    public static string Fold(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            // No accents as far as Unicode is concerned.
            var plain = char.ToLowerInvariant(c) switch { 'ł' => 'l', 'ø' => 'o', 'đ' => 'd', 'ı' => 'i', var other => other };
            if (plain == 'ß') result.Append("ss");
            else if (plain is '\'' or '’') continue; // "don't" is one word, typed with or without it
            else result.Append(char.IsLetterOrDigit(plain) || char.IsSurrogate(plain) ? plain : ' ');
        }
        return string.Join(' ', result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
