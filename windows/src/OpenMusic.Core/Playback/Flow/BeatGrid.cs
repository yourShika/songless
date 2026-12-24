using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/BeatGrid.swift (what finds it is in BeatAnalyzer.cs). Flow: transitions that blend one song into the next like a
// mix (beats matched, bass swapped, filters swept). Plain C# (no Windows types), so the analysis and the planning test
// anywhere. Keep the numbers the same as the iPhone's.

/// <summary>Where a piece of music's beats fall: a steady tempo and the time of one beat, plus how loud each beat is.
/// Stored as the iPhone stores it (flow-beats.json).</summary>
public sealed record BeatGrid
{
    /// <summary>Beats per minute.</summary>
    [JsonPropertyName("bpm")] public double Bpm { get; init; }
    /// <summary>Time (s, in the song) of a beat, the first one in the analyzed piece.</summary>
    [JsonPropertyName("firstBeat")] public double FirstBeat { get; init; }
    /// <summary>Index of a beat that starts a bar (0…3), counted from <see cref="FirstBeat"/>.</summary>
    [JsonPropertyName("barPhase")] public int BarPhase { get; init; }
    /// <summary>How clearly the beat stands out, 0…1. Below <see cref="BeatAnalyzer.MinConfidence"/> the grid isn't trusted.</summary>
    [JsonPropertyName("confidence")] public double Confidence { get; init; }
    /// <summary>Loudness of each beat from <see cref="FirstBeat"/> on (RMS, 0…1), for finding intros and outros.</summary>
    [JsonPropertyName("energy")] public float[] Energy { get; init; } = [];
    /// <summary>Three bytes a beat: how loud its bass (under 150 Hz), its middle and its top (over 2 kHz) are, the square
    /// root of the RMS, 255 for 1. Null: measured by an app before 2026-12-14.</summary>
    [JsonPropertyName("bands")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte[]? Bands { get; init; }
    /// <summary>How much of each note (C to B) is heard, 255 for the most. Null: as <see cref="Bands"/>.</summary>
    [JsonPropertyName("chroma")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte[]? Chroma { get; init; }
    /// <summary>How sure <see cref="BarPhase"/> is, 0.25 (a guess)…1. Null: as <see cref="Bands"/>.</summary>
    [JsonPropertyName("barSure")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? BarSure { get; init; }

    [JsonIgnore] public double Period => 60 / Bpm;

    public double TimeOfBeat(int index) => FirstBeat + index * Period;

    /// <summary>The beat at or after <paramref name="t"/>.</summary>
    public int BeatAtOrAfter(double t) => (int)Math.Ceiling((t - FirstBeat) / Period - 0.001);

    /// <summary>The beat at or before <paramref name="t"/>.</summary>
    public int BeatAtOrBefore(double t) => (int)Math.Floor((t - FirstBeat) / Period + 0.001);

    /// <summary>The first beat of a bar at or after <paramref name="index"/>.</summary>
    public int BarStartAtOrAfter(int index)
    {
        var r = ((index - BarPhase) % 4 + 4) % 4;
        return r == 0 ? index : index + 4 - r;
    }

    /// <summary>The first beat of a bar at or before <paramref name="index"/>.</summary>
    public int BarStartAtOrBefore(int index) => index - ((index - BarPhase) % 4 + 4) % 4;

    /// <summary>The same beats and bars over the same piece, as near as nobody could tell: what is counted on one comes to the
    /// same place on the other.</summary>
    internal bool LiesOn(BeatGrid other)
    {
        if (IsTrusted != other.IsTrusted || Math.Abs(Energy.Length - other.Energy.Length) > 2) return false;
        var beat = (int)Math.Round((other.FirstBeat - FirstBeat) / Period, MidpointRounding.AwayFromZero);
        return Math.Abs(beat) <= 2 && (beat - BarPhase + other.BarPhase) % 4 == 0 && Math.Abs(TimeOfBeat(beat) - other.FirstBeat) < 0.02
            && Math.Abs(TimeOfBeat(beat + other.Energy.Length) - other.TimeOfBeat(other.Energy.Length)) < 0.02;
    }

    [JsonIgnore] public bool IsTrusted => Confidence >= BeatAnalyzer.MinConfidence;

    public bool Equals(BeatGrid? other) =>
        other is not null && Bpm == other.Bpm && FirstBeat == other.FirstBeat && BarPhase == other.BarPhase
        && Confidence == other.Confidence && BarSure == other.BarSure && Energy.AsSpan().SequenceEqual(other.Energy)
        && Bands.AsSpan().SequenceEqual(other.Bands) && Chroma.AsSpan().SequenceEqual(other.Chroma);

    public override int GetHashCode() => HashCode.Combine(Bpm, FirstBeat, BarPhase, Confidence, Energy.Length);
}

/// <summary>The plain pass filters Flow uses (RBJ cookbook).</summary>
public enum PassKind { LowPass, HighPass, AllPass }

public partial struct Biquad
{
    /// <summary>A low-, high- or all-pass (the iPhone's Flow <c>Biquad</c>), Butterworth Q by default.</summary>
    public static Biquad Pass(PassKind kind, double frequency, double sampleRate, double q = 0.7071067811865476)
    {
        var w0 = 2 * Math.PI * Math.Min(frequency, sampleRate * 0.45) / sampleRate;
        double cw = Math.Cos(w0), alpha = Math.Sin(w0) / (2 * q);
        var a0 = 1 + alpha;
        var (b0, b1, b2) = kind switch
        {
            PassKind.LowPass => ((1 - cw) / 2, 1 - cw, (1 - cw) / 2),
            PassKind.HighPass => ((1 + cw) / 2, -(1 + cw), (1 + cw) / 2),
            _ => (1 - alpha, -2 * cw, 1 + alpha),
        };
        return new Biquad { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A1 = -2 * cw / a0, A2 = (1 - alpha) / a0 };
    }

    /// <summary>New pass coefficients, the state kept (a sweep without clicks).</summary>
    public void Retune(PassKind kind, double frequency, double sampleRate)
    {
        var (z1, z2) = (Z1, Z2);
        this = Pass(kind, frequency, sampleRate);
        (Z1, Z2) = (z1, z2);
    }
}
