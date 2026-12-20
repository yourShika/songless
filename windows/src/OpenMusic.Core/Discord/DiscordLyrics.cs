namespace OpenMusic.Core.Discord;

/// <summary>
/// The song's lyrics in the Discord status, the way Overtone shows them: the line sung now under the title ("♪ …"), while the
/// artist moves to the cover's text. Discord takes one update about every 4 s and fast songs change lines every 2, so the
/// lines one update has to cover are joined with " · " when they fit together; a line is cut only when
/// it is too long for Discord by itself (<see cref="DiscordText.Clip"/>, when it is sent), and nothing is joined across a line without words (a break). Swift: DiscordLyrics.swift.
/// </summary>
public static class DiscordLyrics
{
    /// <summary>What fits beside "♪ " in Discord's 128 bytes (UTF-8, as Discord counts: <see cref="DiscordText"/>).</summary>
    public const int MaxBytes = 124;

    /// <summary>A line stands at most this long (the last one, or one before a long break without a mark).</summary>
    public const double LongestHold = 12;

    public const string Separator = " · ";

    /// <summary>What to show at one moment: the text (null for none: the artist shows) and when the first line not in it
    /// starts, in song seconds (null when no line follows).</summary>
    public readonly record struct View(string? Text, double? Next);

    /// <summary>The view at <paramref name="seconds"/>, joining the lines that start within <paramref name="reach"/>
    /// seconds of it.</summary>
    public static View At(Lyrics lyrics, double seconds, double reach)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        var lines = lyrics.Lines;
        // A quarter second early, as the lyrics on screen.
        var at = seconds + 0.25;
        if (lyrics.LineIndex(at) is not { } first) return new(null, After(lines, -1));
        var text = Words(lines[first].Text);
        var next = After(lines, first);
        if (text.Length == 0 || at - lines[first].Time!.Value > LongestHold) return new(null, next);
        var last = first;
        var length = DiscordText.Size(text);
        var joined = new List<string> { text };
        for (var i = Following(lines, last); i is { } k; i = Following(lines, last))
        {
            if (lines[k].Time!.Value >= at + reach) break;
            var more = Words(lines[k].Text);
            var size = DiscordText.Size(Separator) + DiscordText.Size(more);
            if (more.Length == 0 || length + size > MaxBytes) break;
            joined.Add(more);
            length += size;
            last = k;
        }
        return new(string.Join(Separator, joined), After(lines, last));
    }

    /// <summary>The line's text, or empty for one without words ("♪", "..."): a break, as on Discord "♪ ♪" says nothing.</summary>
    private static string Words(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Any(char.IsLetterOrDigit) ? trimmed : "";
    }

    private static int? Following(IReadOnlyList<LyricLine> lines, int index)
    {
        for (var i = index + 1; i < lines.Count; i++)
        {
            if (lines[i].Time is not null) return i;
        }
        return null;
    }

    private static double? After(IReadOnlyList<LyricLine> lines, int index) => Following(lines, index) is { } i ? lines[i].Time : null;
}
