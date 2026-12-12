namespace OpenMusic.Core;

// The Sound Picture: what moves behind a song without a Canvas. Only numbers here, from the beats Flow measured already
// (BeatGrid); no sound is listened to. Port of Sources/SonglessLogic/SoundPicture.swift, the same rules; both run
// Fixtures/sound-picture.json.

/// <summary>How the picture stands at one moment of the song.</summary>
/// <param name="Pulse">1 on a beat, fading until the next one; a bar's first beat is stronger than the others.</param>
/// <param name="Level">How loud this part of the song is against its loudest, 0…1.</param>
/// <param name="Drift">How far the colors have wandered, in turns: grows evenly with time, a little faster in a fast song.</param>
public readonly record struct SoundPictureFrame(double Pulse, double Level, double Drift);

/// <summary>The beats of a whole song from the two pieces Flow measures (its first 45 and last 60 seconds).</summary>
public sealed class SoundPicture
{
    /// <summary>Beats between two song times.</summary>
    /// <param name="Levels">The measured loudness per beat from <paramref name="First"/> on, against the song's loudest;
    /// empty between the two pieces.</param>
    /// <param name="Strength">How much of the pulse shows: less where the beat is counted on rather than measured.</param>
    private sealed record Stretch(double From, double To, double First, double Period, int BarPhase, double[] Levels, double Strength);

    private readonly List<Stretch> _stretches;
    /// <summary>Turns per second.</summary>
    private readonly double _pace;

    private SoundPicture(List<Stretch> stretches, double pace)
    {
        _stretches = stretches;
        _pace = pace;
    }

    /// <summary>Nothing measured: the colors wander slowly and nothing pulses.</summary>
    public static SoundPicture Calm { get; } = new([], 1 / 40.0);

    /// <summary>How loud a part nobody measured counts.</summary>
    internal const double UnknownLevel = 0.6;

    /// <param name="head">The beats of the song's start.</param>
    /// <param name="tail">The beats of its end.</param>
    public static SoundPicture Make(BeatGrid? head, BeatGrid? tail, double duration)
    {
        head = Usable(head) ? head : null;
        tail = Usable(tail) ? tail : null;
        if (duration <= 0 || !double.IsFinite(duration) || (head ?? tail) is not { } main) return Calm;
        var loudest = Math.Max(0.0001, (head?.Energy ?? []).Concat(tail?.Energy ?? []).DefaultIfEmpty(0).Max());
        double[] Levels(BeatGrid grid) => [.. grid.Energy.Select(e => Math.Clamp(e / loudest, 0, 1))];

        var stretches = new List<Stretch>();
        var headEnd = head is null ? 0 : Math.Min(duration, head.FirstBeat + Math.Max(1, head.Energy.Length) * head.Period);
        var tailStart = tail is null ? duration : Math.Max(headEnd, tail.FirstBeat);
        if (head is not null) stretches.Add(new Stretch(0, headEnd, head.FirstBeat, head.Period, head.BarPhase, Levels(head), 1));
        if (tailStart > headEnd)
        {
            // Between the pieces the start's beat goes on. When the end has the same tempo, the tiny error of the measured
            // tempo is taken out so both meet.
            var period = main.Period;
            if (head is not null && tail is not null)
            {
                var beats = Math.Round((tail.FirstBeat - head.FirstBeat) / period, MidpointRounding.AwayFromZero);
                if (beats > 0)
                {
                    var fitted = (tail.FirstBeat - head.FirstBeat) / beats;
                    if (Math.Abs(fitted - period) / period < 0.004) period = fitted;
                }
            }
            stretches.Add(new Stretch(headEnd, tailStart, main.FirstBeat, period, main.BarPhase, [], 0.7));
        }
        if (tail is not null && tailStart < duration)
            stretches.Add(new Stretch(tailStart, duration, tail.FirstBeat, tail.Period, tail.BarPhase, Levels(tail), 1));
        return new SoundPicture(stretches, Math.Clamp(main.Bpm / 120, 0.6, 1.5) / 40);
    }

    private static bool Usable(BeatGrid? grid) =>
        grid is { IsTrusted: true } && double.IsFinite(grid.Bpm) && grid.Bpm is >= 40 and <= 240 && double.IsFinite(grid.FirstBeat);

    /// <summary>Something pulses: there is a measured beat.</summary>
    public bool HasBeat => _stretches.Count > 0;

    public SoundPictureFrame Frame(double time)
    {
        var drift = time * _pace % 1;
        if ((_stretches.Find(s => time < s.To) ?? _stretches.LastOrDefault()) is not { } s) return new SoundPictureFrame(0, UnknownLevel, drift);
        var place = (time - s.First) / s.Period;
        var beat = (int)Math.Floor(place);
        // A fast attack would flicker at 30 pictures a second; the fall is what is seen.
        var since = place - beat;
        var fall = Math.Pow(1 - since, 2.2);
        var accent = ((beat - s.BarPhase) % 4 + 4) % 4 == 0 ? 1.0 : 0.62;
        var level = UnknownLevel;
        if (s.Levels.Length > 0)
        {
            // From beat to beat without a step.
            double a = s.Levels[Math.Clamp(beat, 0, s.Levels.Length - 1)], b = s.Levels[Math.Clamp(beat + 1, 0, s.Levels.Length - 1)];
            level = a + (b - a) * since;
        }
        return new SoundPictureFrame(fall * accent * s.Strength * (0.35 + 0.65 * level), level, drift);
    }
}
