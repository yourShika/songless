namespace OpenMusic.Core;

// Port of SilenceInfo and the measuring rules of Sources/OpenMusicCore/Playback/SilenceAnalyzer.swift.

/// <summary>How long a song is silent at its start and quiet at its end (Skip Silence).</summary>
/// <param name="Leading">Seconds before the first sound.</param>
/// <param name="Trailing">Seconds of quiet after the last sound, null when the end wasn't measured.</param>
/// <param name="SoundEnd">The last sound's end, when the whole song was measured (a downloaded file).</param>
/// <param name="Length">The measured length, when the whole song was measured.</param>
public sealed record SilenceInfo(double Leading, double? Trailing, double? SoundEnd = null, double? Length = null)
{
    /// <summary>Where to start playing: just before the first sound, when the silence before it is long enough to skip.</summary>
    public double? IntroSkip => Leading >= Silence.MinIntroSilence ? Math.Max(0, Leading - Silence.Window) : null;

    /// <summary>Where the song should end for a song <paramref name="duration"/> long: just after its last sound, when the
    /// quiet after it lasts long enough and starts in the song's last fifth. Null when nothing should be cut.</summary>
    public double? EndTime(double? duration)
    {
        if (Trailing is not { } trailing || trailing < Silence.MinTailQuiet) return null;
        if ((duration ?? Length) is not { } total || total <= 0) return null;
        var end = (SoundEnd ?? total - trailing) + Silence.Window;
        if (end < total * (1 - Silence.TailZone) || end >= total - 1) return null;
        return end;
    }
}

/// <summary>Measures where songs are silent: the mean square per 50 ms window, a window counting as sound above −45 dBFS.
/// Real quiet music is never cut: the end needs 1.5 s or more below the threshold, in the last 20 % of the song; the start
/// 0.6 s or more.</summary>
public static class Silence
{
    public const double Window = 0.05;
    public const float ThresholdDb = -45;
    public const double MinIntroSilence = 0.6;
    public const double MinTailQuiet = 1.5;
    public const double TailZone = 0.2;
    /// <summary>How much of a stream's start and end are decoded to measure.</summary>
    public const double IntroPiece = 12;
    public const double TailPiece = 30;

    /// <summary>The start of the first and the end of the last window above the threshold in mono
    /// <paramref name="samples"/> at <paramref name="rate"/>, and their length (all in seconds).</summary>
    public static (double? First, double? Last, double Total) Measure(ReadOnlySpan<float> samples, int rate)
    {
        var threshold = MathF.Pow(10, ThresholdDb / 20);
        var limit = threshold * threshold;
        var frames = Math.Max(1, (int)(rate * Window));
        double? first = null, last = null;
        for (var start = 0; start < samples.Length; start += frames)
        {
            var count = Math.Min(frames, samples.Length - start);
            var sum = 0f;
            for (var i = start; i < start + count; i++) sum += samples[i] * samples[i];
            if (sum / count <= limit) continue;
            first ??= (double)start / rate;
            last = (double)(start + count) / rate;
        }
        return (first, last, (double)samples.Length / rate);
    }
}
