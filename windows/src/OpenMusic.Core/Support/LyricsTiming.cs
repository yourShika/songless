using System.Globalization;

namespace OpenMusic.Core;

// The listener's own timing of a song's lyrics and the version they chose. Port of Sources/SonglessLogic/LyricsTiming.swift,
// the same rules; both run Fixtures/lyrics.json.

/// <summary>Which lyrics a song shows when the listener chose them by hand; null (no choice) is what Songless finds by
/// itself. <paramref name="LrcLib"/> is an entry of LRCLIB, null for no lyrics at all.</summary>
public sealed record LyricsChoice(int? LrcLib)
{
    private const string LrcLibPrefix = "lrclib:";

    /// <summary>No lyrics for this song.</summary>
    public static LyricsChoice Off { get; } = new((int?)null);

    /// <summary>As saved (<c>LyricsRecord.Choice</c>): <c>none</c> or <c>lrclib:&lt;id&gt;</c>. Null for anything else: a
    /// kind only a newer Songless knows counts as no choice here.</summary>
    public static LyricsChoice? Parse(string? text)
    {
        if (text == "none") return Off;
        return text?.StartsWith(LrcLibPrefix, StringComparison.Ordinal) == true
            && int.TryParse(text.AsSpan(LrcLibPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? new LyricsChoice(id) : null;
    }

    public string Text => LrcLib is { } id ? LrcLibPrefix + id.ToString(CultureInfo.InvariantCulture) : "none";
}

/// <summary>How far a song's lyrics are moved, in ms: positive is later, negative is earlier.</summary>
public static class LyricsOffset
{
    /// <summary>A video with a long scene before the music needs minutes.</summary>
    public const int Limit = 600_000;
    /// <summary>The buttons' steps.</summary>
    public const int Small = 100, Large = 500;
    /// <summary>"Sung now" is tapped after the line was heard starting.</summary>
    internal const double Reaction = 0.2;

    /// <summary>Within <see cref="Limit"/>, in tenths of a second.</summary>
    public static int Clamped(int ms) => (int)Math.Round(Math.Clamp(ms, -Limit, Limit) / (double)Small, MidpointRounding.AwayFromZero) * Small;

    public static int Moved(int ms, int step) => Clamped(Clamped(ms) + step);

    /// <summary>The move that puts the line the lyrics time at <paramref name="line"/> (as the source has it) where the song
    /// is now.</summary>
    public static int Synced(double line, double now)
    {
        if (!double.IsFinite(line) || !double.IsFinite(now)) return 0;
        var seconds = Math.Clamp(now - Reaction - line, -Limit, Limit);
        return Clamped((int)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero));
    }

    /// <summary>The same for a line as it is shown, with the lyrics moved by <paramref name="offset"/> already.</summary>
    public static int Synced(double shown, int offset, double now) => Synced(shown - offset / 1000.0, now);

    /// <summary>"+0.3", "−1.5", "0.0": always one decimal, with the sign a listener reads.</summary>
    public static string Text(int ms, string decimalSeparator = ".")
    {
        var tenths = Math.Abs(Clamped(ms)) / Small;
        return (tenths == 0 ? "" : ms > 0 ? "+" : "−") + $"{tenths / 10}{decimalSeparator}{tenths % 10}";
    }

    /// <summary>The same lyrics <paramref name="ms"/> later (negative: earlier). Lines moved to before the song
    /// keep their negative times, so each can be moved back.</summary>
    public static Lyrics Moved(this Lyrics lyrics, int ms)
    {
        if (ms == 0 || !lyrics.IsSynced) return lyrics;
        var shift = ms / 1000.0;
        return lyrics with { Lines = [.. lyrics.Lines.Select(l => l.Time is { } time ? l with { Time = time + shift } : l)] };
    }
}
