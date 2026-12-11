using System.Globalization;

namespace OpenMusic.Core;

/// <summary>
/// Karaoke (iOS <c>KaraokeTiming</c>, LyricsStyles.swift): when each word of a line fills, from the lyrics' own word
/// times (enhanced LRC) or, without them, spread over the line by syllables and ending a little before the next line.
/// </summary>
public static class KaraokeTiming
{
    public sealed record Piece(double Start, double End, double Share);

    public sealed record Word(string Text, IReadOnlyList<Piece> Pieces)
    {
        /// <summary>0 before the word, 1 once sung.</summary>
        public double Progress(double time)
        {
            var sum = 0.0;
            foreach (var piece in Pieces)
            {
                var span = Math.Max(0.01, piece.End - piece.Start);
                sum += piece.Share * Math.Min(1, Math.Max(0, (time - piece.Start) / span));
            }
            return sum;
        }
    }

    /// <param name="Timed">From the lyrics' word times, not estimated.</param>
    public sealed record Line(IReadOnlyList<Word> Words, bool Timed);

    /// <summary>A word or syllable with its own time (enhanced LRC); a trailing space ends a word.</summary>
    public sealed record TimedPiece(double Time, string Text);

    /// <summary>One entry per lyric line; null for lines without a time.</summary>
    public static IReadOnlyList<Line?> Lines(Lyrics lyrics)
    {
        var lines = lyrics.Lines;
        var result = new Line?[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Time is not { } start) continue;
            double? next = null;
            for (var j = i + 1; j < lines.Count; j++)
                if (lines[j].Time is { } t && t > start)
                {
                    next = t;
                    break;
                }
            result[i] = Estimated(lines[i].Text, start, next);
        }
        return result;
    }

    /// <summary>Without word times: each word gets a share of the line's time by its syllables (and a little by its length).</summary>
    public static Line Estimated(string text, double start, double? next)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new Line([], false);
        var syllables = words.Select(Syllables).ToArray();
        var weights = words.Select((w, i) => syllables[i] + 0.15 * new StringInfo(w).LengthInTextElements).ToArray();
        var total = weights.Sum();
        // About as fast as a line is sung; never past a moment before the next line.
        var natural = syllables.Sum() * 0.42 + 0.3;
        var duration = natural;
        if (next is { } n)
        {
            var available = n - start;
            duration = Math.Max(0.25, Math.Min(available - Math.Min(0.6, available * 0.15), natural));
        }
        var time = start;
        var result = new List<Word>(words.Length);
        for (var i = 0; i < words.Length; i++)
        {
            var length = duration * weights[i] / total;
            result.Add(new Word(words[i], [new Piece(time, time + length, 1)]));
            time += length;
        }
        return new Line(result, false);
    }

    /// <summary>From word (or syllable) times: pieces up to a space make one word on screen.</summary>
    public static Line Timed(IReadOnlyList<TimedPiece> pieces, double? end, double? next)
    {
        var words = new List<Word>();
        var current = new List<(string Text, double Start, double End)>();
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            double pieceEnd;
            if (i + 1 < pieces.Count) pieceEnd = pieces[i + 1].Time;
            else if (end is { } e) pieceEnd = e;
            else
            {
                var guess = piece.Time + Syllables(piece.Text) * 0.42 + 0.2;
                pieceEnd = next is { } n ? Math.Min(guess, n - 0.1) : guess;
            }
            current.Add((piece.Text, piece.Time, Math.Max(piece.Time + 0.05, pieceEnd)));
            var breaks = piece.Text.Length > 0 && char.IsWhiteSpace(piece.Text[^1]);
            if (breaks || i + 1 == pieces.Count)
            {
                var text = string.Concat(current.Select(c => c.Text)).Trim(' ', '\t');
                if (text.Length > 0)
                {
                    var letters = (double)Math.Max(1, current.Sum(c => c.Text.Trim(' ', '\t').Length));
                    words.Add(new Word(text, current.Select(c => new Piece(c.Start, c.End, c.Text.Trim(' ', '\t').Length / letters)).ToList()));
                }
                current.Clear();
            }
        }
        return new Line(words, true);
    }

    private const string Vowels = "aeiouyäöüàáâãåæèéêëìíîïòóôõøùúûýąęœ";

    /// <summary>A rough syllable count: groups of vowels in Latin-script words, each character in Chinese, Japanese or Korean.</summary>
    public static int Syllables(string word)
    {
        var cjk = 0;
        foreach (var rune in word.EnumerateRunes())
        {
            var v = rune.Value;
            if (v is >= 0x3040 and <= 0x30FF or >= 0x4E00 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF) cjk++;
        }
        if (cjk > 0) return cjk;
        var lower = word.ToLowerInvariant();
        var count = 0;
        var inVowel = false;
        foreach (var c in lower)
        {
            var v = Vowels.Contains(c);
            if (v && !inVowel) count++;
            inVowel = v;
        }
        var letters = new string(lower.Where(char.IsLetter).ToArray());
        if (count > 1 && letters.EndsWith('e') && !letters.EndsWith("le", StringComparison.Ordinal) && !letters.EndsWith("ee", StringComparison.Ordinal)) count--;
        return Math.Max(1, count);
    }

    /// <summary>The line sung at <paramref name="time"/> (a tenth of a second early, so its first word starts filling on
    /// the beat): the last timed line that started by then, or null before the first.</summary>
    public static int? LineAt(Lyrics lyrics, double time)
    {
        var now = time + 0.1;
        int? found = null;
        for (var i = 0; i < lyrics.Lines.Count; i++)
        {
            if (lyrics.Lines[i].Time is not { } t) continue;
            if (t <= now) found = i;
            else break;
        }
        return found;
    }
}
