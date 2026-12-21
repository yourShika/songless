namespace OpenMusic.Core.Support;

/// <summary>
/// The whole music video as Canvas (instead of the short loop): where in the video the song is, and keeping it there.
/// The picture comes from YouTube and plays muted; the sound stays the song's. Never while the sound comes from Spotify:
/// its Developer Policy doesn't allow syncing its music with a video (<see cref="Allowed"/>).
///
/// A video often has an intro, a skit or a longer ending, so its length says little. Its sound is compared with the
/// song's once (<see cref="CanvasVideoAlign"/>): at the start and at the end, and only when both agree is the video shown.
/// While it plays, <see cref="CanvasVideoSync"/> keeps it within 0.15 s of the song through pauses, seeks and tempo.
/// </summary>
public static class CanvasVideo
{
    /// <summary>Whether the whole video may play along with <paramref name="playing"/> (the song whose sound is heard, a
    /// stand-in included): not with Spotify's sound.</summary>
    public static bool Allowed(Track? playing) => playing is not null && playing.Provider != ProviderId.Spotify;

    /// <summary>The listener's fine-tuning steps, in seconds (the video earlier or later).</summary>
    public const double SmallStep = 0.1;
    public const double LargeStep = 1;
    /// <summary>The fine-tuning goes no further than this either way.</summary>
    public const double MostNudge = 10;

    public static double Nudged(double nudge, double step) => Math.Round(Math.Clamp(nudge + step, -MostNudge, MostNudge), 2);
}

/// <summary>
/// Lines the video's sound up with the song's: both as onset strength (how much louder each 20 ms got), compared by
/// normalized cross-correlation. The offset is where the song's start is in the video (positive: the video has an intro).
/// </summary>
public static class CanvasVideoAlign
{
    /// <summary>One value per 20 ms: fine enough for 0.15 s with the peak's interpolation.</summary>
    public const double Hop = 0.02;
    /// <summary>The video's sound fetched for the comparison: its first and its last 90 s.</summary>
    public const double VideoPiece = 90;
    /// <summary>Offsets looked for: a song with a 15 s longer intro, up to a minute of video before the song.</summary>
    public const double MinOffset = -15;
    public const double MaxOffset = 60;
    /// <summary>At least this much of the two must overlap for a comparison.</summary>
    public const double MinOverlap = 15;
    /// <summary>A match is sure when its correlation is at least this, and this much above the best one elsewhere (beats
    /// repeat, so the next bar matches a little too).</summary>
    public const double MinScore = 0.35;
    public const double MinMargin = 0.06;
    /// <summary>Start and end must agree this closely, else the video has a break the song hasn't (or the other way).</summary>
    public const double Agreement = 0.25;

    /// <summary>A comparison's best offset, its correlation, and how far it is above the best one elsewhere.</summary>
    public readonly record struct Match(double Offset, double Score, double Margin)
    {
        public bool IsSure => Score >= MinScore && Margin >= MinMargin;
    }

    /// <summary>What the comparison says: the offset, or why the video isn't shown.</summary>
    public readonly record struct Result(double? Offset, string Why);

    /// <summary>Onset strength of mono samples at <paramref name="rate"/>: the rise of the log energy per 20 ms.</summary>
    public static float[] Envelope(ReadOnlySpan<float> samples, double rate)
    {
        var hop = Math.Max(1, (int)Math.Round(rate * Hop));
        var count = samples.Length / hop;
        if (count < 2) return [];
        var energy = new double[count];
        for (var k = 0; k < count; k++)
        {
            double sum = 0;
            var piece = samples.Slice(k * hop, hop);
            foreach (var v in piece) sum += v * v;
            energy[k] = Math.Log(1e-9 + sum / hop);
        }
        var onset = new float[count];
        for (var k = 1; k < count; k++) onset[k] = (float)Math.Max(0, energy[k] - energy[k - 1]);
        return onset;
    }

    /// <summary>The offset (video time = song time + offset) at which <paramref name="video"/>, starting at
    /// <paramref name="videoStart"/> s of the video, best matches <paramref name="song"/>, starting at
    /// <paramref name="songStart"/> s of the song; envelopes from <see cref="Envelope"/>. Null when they hardly overlap.</summary>
    public static Match? Compare(float[] song, double songStart, float[] video, double videoStart, double minOffset = MinOffset, double maxOffset = MaxOffset)
    {
        var minOverlap = (int)(MinOverlap / Hop);
        if (song.Length < minOverlap || video.Length < minOverlap) return null;
        // A lag of L frames: song[i] lines up with video[i + L].
        var from = (int)Math.Ceiling((minOffset - videoStart + songStart) / Hop);
        var to = (int)Math.Floor((maxOffset - videoStart + songStart) / Hop);
        from = Math.Max(from, minOverlap - song.Length);
        to = Math.Min(to, video.Length - minOverlap);
        if (to < from) return null;
        var scores = new double[to - from + 1];
        for (var lag = from; lag <= to; lag++) scores[lag - from] = Correlation(song, video, lag);
        var best = 0;
        for (var i = 1; i < scores.Length; i++) if (scores[i] > scores[best]) best = i;
        // The best one more than 0.3 s away: how much the winner stands out.
        var away = (int)Math.Round(0.3 / Hop);
        var second = double.NegativeInfinity;
        for (var i = 0; i < scores.Length; i++) if (Math.Abs(i - best) > away && scores[i] > second) second = scores[i];
        // Between frames: the top of a parabola through the peak and its neighbors.
        var shift = 0.0;
        if (best > 0 && best < scores.Length - 1)
        {
            double a = scores[best - 1], b = scores[best], c = scores[best + 1];
            var bend = a - 2 * b + c;
            if (bend < 0) shift = Math.Clamp(0.5 * (a - c) / bend, -0.5, 0.5);
        }
        var offset = (from + best + shift) * Hop + videoStart - songStart;
        return new Match(offset, scores[best], double.IsNegativeInfinity(second) ? scores[best] : scores[best] - second);
    }

    private static double Correlation(float[] song, float[] video, int lag)
    {
        var start = Math.Max(0, -lag);
        var end = Math.Min(song.Length, video.Length - lag);
        var n = end - start;
        if (n <= 1) return 0;
        double ss = 0, sv = 0;
        for (var i = start; i < end; i++)
        {
            ss += song[i];
            sv += video[i + lag];
        }
        double ms = ss / n, mv = sv / n, cross = 0, es = 0, ev = 0;
        for (var i = start; i < end; i++)
        {
            double a = song[i] - ms, b = video[i + lag] - mv;
            cross += a * b;
            es += a * a;
            ev += b * b;
        }
        return es <= 0 || ev <= 0 ? 0 : cross / Math.Sqrt(es * ev);
    }

    /// <summary>
    /// Lines up the song (as Flow decodes it: whole, or its first 45 s and last 60 s) with the video's first 90 s and its
    /// last 90 s from <paramref name="videoTailStart"/>, all mono at <paramref name="rate"/>. The video is shown only when
    /// both ends are sure and agree.
    /// </summary>
    public static Result Align(FlowAudio song, float[] videoIntro, float[]? videoTail, double videoTailStart, double rate)
    {
        float[] songIntro;
        float[]? songTail;
        double songTailStart;
        switch (song)
        {
            case FlowAudio.Whole whole:
                var length = whole.Samples.Length / rate;
                songIntro = Envelope(whole.Samples.AsSpan(0, (int)Math.Min(whole.Samples.Length, FlowAnalyzer.IntroPiece * rate)), rate);
                songTailStart = Math.Max(0, length - FlowAnalyzer.TailPiece);
                songTail = length > FlowAnalyzer.IntroPiece + 1 ? Envelope(whole.Samples.AsSpan((int)(songTailStart * rate)), rate) : null;
                break;
            case FlowAudio.Pieces pieces:
                songIntro = Envelope(pieces.Intro, rate);
                songTail = pieces.Tail is { } t ? Envelope(t, rate) : null;
                songTailStart = pieces.TailStart ?? 0;
                break;
            default:
                return new(null, "no sound of the song");
        }
        if (Compare(songIntro, 0, Envelope(videoIntro, rate), 0) is not { } start) return new(null, "too short to compare");
        if (!start.IsSure) return new(null, Describe("the start doesn't match", start));
        if (songTail is null || videoTail is null) return new(null, Describe("only the start could be compared", start));
        if (Compare(songTail, songTailStart, Envelope(videoTail, rate), videoTailStart) is not { } end) return new(null, "the end is too short to compare");
        if (!end.IsSure) return new(null, Describe("the end doesn't match", end));
        if (Math.Abs(end.Offset - start.Offset) > Agreement)
            return new(null, FormattableString.Invariant($"start ({start.Offset:0.00} s) and end ({end.Offset:0.00} s) differ: a break in the middle"));
        return new(start.Offset, FormattableString.Invariant($"offset {start.Offset:0.00} s (score {start.Score:0.00}/{end.Score:0.00})"));
    }

    private static string Describe(string what, Match m) => FormattableString.Invariant($"{what} (offset {m.Offset:0.00} s, score {m.Score:0.00}, margin {m.Margin:0.00})");
}

/// <summary>
/// Keeps the video within <see cref="Tolerance"/> of the song: asked whenever the song's time moves (a tick, a seek, a
/// pause), it says whether to seek the video, hold it at a picture (before its start, after its end), or leave it. A seek
/// takes a moment to land, so it aims a little ahead (<see cref="Lead"/>, learned from how far the last seeks fell short),
/// and nothing is checked until it has landed. A video that can't keep up (five seeks in 20 s) is given up for the loop.
/// </summary>
public sealed class CanvasVideoSync(double offset, double length)
{
    public const double Tolerance = 0.15;
    /// <summary>After a seek, this long before the video is compared again.</summary>
    public const double Settle = 0.7;
    public const int MostSeeks = 5;
    public const double SeekWindow = 20;

    public abstract record Step
    {
        private Step() { }

        /// <summary>Close enough: leave it running (or start it, when the song plays).</summary>
        public sealed record Keep : Step;

        /// <summary>Move the video there.</summary>
        public sealed record Seek(double To) : Step;

        /// <summary>The song is before the video's start or past its end: stand still at this picture.</summary>
        public sealed record Hold(double At) : Step;

        /// <summary>It doesn't keep up: back to the loop.</summary>
        public sealed record GiveUp : Step;
    }

    /// <summary>Video time = song time + offset (the listener's fine-tuning included).</summary>
    public double Offset { get; set; } = offset;
    public double Length { get; } = length;
    /// <summary>How far ahead a seek aims while playing, learned (0 … 0.5 s).</summary>
    public double Lead { get; private set; } = 0.08;

    private double _settleUntil = double.NegativeInfinity;
    private double? _seekedTo;
    private readonly List<double> _seeks = [];

    /// <summary>Where the video should be at song time <paramref name="songTime"/>.</summary>
    public double Target(double songTime) => songTime + Offset;

    /// <param name="songTime">Where the song is (seconds).</param>
    /// <param name="videoTime">Where the video is.</param>
    /// <param name="playing">Whether the song plays.</param>
    /// <param name="now">A clock in seconds.</param>
    public Step Next(double songTime, double videoTime, bool playing, double now)
    {
        var target = Target(songTime);
        if (target < 0) return new Step.Hold(0);
        if (target >= Length - 0.1) return new Step.Hold(Math.Max(0, Length - 0.1));
        if (playing && now < _settleUntil) return new Step.Keep();
        var drift = videoTime - target;
        if (Math.Abs(drift) <= Tolerance)
        {
            // A seek landed: how far behind it fell tells the next one how far ahead to aim.
            if (_seekedTo is not null && playing && !_jumped) Lead = Math.Clamp(Lead - drift * 0.5, 0, 0.5);
            _seekedTo = null;
            _jumped = false;
            return new Step.Keep();
        }
        if (!playing)
        {
            _seekedTo = null;
            return new Step.Seek(target);
        }
        if (_seekedTo is not null && !_jumped) Lead = Math.Clamp(Lead - drift * 0.5, 0, 0.5);
        _seeks.RemoveAll(t => now - t > SeekWindow);
        // A seek because the song jumped isn't the video's fault.
        if (!_jumped)
        {
            if (_seeks.Count >= MostSeeks) return new Step.GiveUp();
            _seeks.Add(now);
        }
        _jumped = false;
        _settleUntil = now + Settle;
        var to = Math.Min(Length - 0.1, target + Lead);
        _seekedTo = to;
        return new Step.Seek(to);
    }

    /// <summary>The song jumped (a seek of its own, a new start): a seek for that isn't the video's fault.</summary>
    public void SongJumped()
    {
        _settleUntil = double.NegativeInfinity;
        _seekedTo = null;
        _jumped = true;
    }

    private bool _jumped;
}
