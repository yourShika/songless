using System.Text.Json.Nodes;

namespace OpenMusic.Core.Tests;

/// <summary>The beat isn't taken half a beat off (<see cref="OffBeat"/>): the made-up pieces of Fixtures/off-beat.json, which
/// Tests/SonglessLogicTests/OffBeatTests.swift makes and measures alike.</summary>
public class OffBeatTests
{
    private const double Rate = 11025;
    private static readonly JsonNode Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "off-beat.json")))!;

    public static TheoryData<string> Names => [.. Cases["cases"]!.AsArray().Select(c => (string)c!["name"]!)];
    private static JsonNode Case(string name) => Cases["cases"]!.AsArray().First(c => (string)c!["name"]! == name)!;

    /// <summary>The same noise on both apps.</summary>
    private static readonly double[] Noise = MakeNoise(4096);

    private static double[] MakeNoise(int count)
    {
        var x = new double[count];
        long s = 1;
        for (var i = 0; i < count; i++)
        {
            s = (s * 1_103_515_245 + 12_345) % 2_147_483_648;
            x[i] = s / 1_073_741_824.0 - 1;
        }
        return x;
    }

    /// <summary>One hit of an instrument, <paramref name="t"/> s after it began.</summary>
    private static double Sound(string name, int i, double t, double beat)
    {
        double Tone(double hz) => Math.Sin(2 * Math.PI * hz * t);
        double Chord(double gain)
        {
            double s = 0;
            foreach (var hz in new[] { 220.0, 277.2, 329.6 })
                for (var h = 1; h <= 6; h++) s += Tone(hz * h) / h;
            return s * gain * Math.Min(1, t / 0.004) * Math.Exp(-t / 0.25);
        }
        switch (name)
        {
            // Falls from 155 Hz to 45 and is over soon.
            case "kick":
                return t < 0.2 ? 0.8 * Math.Exp(-t / 0.12) * Math.Sin(2 * Math.PI * (45 * t + 3.3 * (1 - Math.Exp(-t / 0.03)))) : 0;
            // Bright, and held until just before the next kick.
            case "bass":
                if (t >= beat / 2 * 0.95) return 0;
                double s = 0;
                for (var h = 2; h < 60; h++) s += Math.Sin(2 * Math.PI * 55 * h * t + h) / Math.Sqrt(h);
                return s * 0.06 * Math.Min(1, t / 0.002);
            case "hat": return t < 0.05 ? Noise[i] * 0.3 * Math.Exp(-t / 0.015) : 0;
            case "openHat": return t < 0.15 ? Noise[i] * 0.6 * Math.Exp(-t / 0.06) : 0;
            case "clap": return t < 0.12 ? Noise[1000 + i] * 0.5 * Math.Exp(-t / 0.03) : 0;
            case "chord": return t < beat / 2 ? Chord(0.1) : 0;
            case "softChord": return t < beat / 2 ? Chord(0.05) : 0;
            case "shortKick": return t < 0.08 ? 0.8 * Math.Exp(-t / 0.03) * Math.Sin(2 * Math.PI * (55 * t + 1.6 * (1 - Math.Exp(-t / 0.02)))) : 0;
            // Low and even, from one kick to the next.
            case "heldBass": return t < beat * 0.9 ? (Tone(55) + 0.6 * Tone(110) + 0.5 * Tone(165)) * 0.3 * Math.Min(1, t / 0.004) : 0;
            case "stab":
                if (t >= 0.12) return 0;
                double chord = 0;
                foreach (var hz in new[] { 165.0, 196, 247, 330 })
                    for (var h = 1; h < 12; h++) chord += Math.Sin(2 * Math.PI * hz * h * t + h) / h;
                return chord * 0.19 * Math.Exp(-t / 0.08) * Math.Min(1, t / 0.002);
            default: throw new ArgumentException(name);
        }
    }

    private static float[] Piece(JsonNode one)
    {
        double seconds = (double)Cases["seconds"]!, first = (double)Cases["first"]!, beat = 60 / (double)one["bpm"]!;
        var x = new double[(int)(seconds * Rate)];
        void Put(string part, double after, int every)
        {
            if (one[part] is not JsonArray names) return;
            for (var k = every - 1; first + (k + after) * beat < seconds; k += every)
            {
                var from = (int)Math.Floor((first + (k + after) * beat) * Rate + 0.5);
                foreach (var name in names)
                    for (var i = 0; i < (int)(0.4 * Rate) && from + i < x.Length; i++) x[from + i] += Sound((string)name!, i, i / Rate, beat);
            }
        }
        Put("beat", 0, 1);
        Put("half", 0.5, 1);
        Put("late", 2 / 3.0, 1);
        Put("back", 0, 2);
        return [.. x.Select(v => (float)v)];
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheBeatIsOnTheKick(string name)
    {
        var one = Case(name);
        var grid = BeatAnalyzer.Analyze(Piece(one), Rate)!;
        double bpm = (double)one["bpm"]!, first = (double)Cases["first"]!;
        Assert.InRange(grid.Bpm, bpm - 0.1, bpm + 0.1);
        Assert.True(grid.IsTrusted, $"confidence {grid.Confidence}");
        var off = (grid.FirstBeat - first) / grid.Period;
        Assert.InRange((off - Math.Round(off)) * grid.Period, -0.03, 0.03);
        // Tempo and confidence are the piece's, whichever half the beat is on: the strongest onsets are as steady.
        if (one["turned"] is not null) Assert.True(grid.Confidence > 0.9, $"confidence {grid.Confidence}");
        // To the last digits as on the iPhone.
        var expected = one["grid"]!;
        Assert.Equal((double)expected["bpm"]!, grid.Bpm, 0.0005);
        Assert.Equal((double)expected["firstBeat"]!, grid.FirstBeat, 0.0002);
        Assert.Equal((double)expected["confidence"]!, grid.Confidence, 0.0005);
        Assert.Equal((int)expected["barPhase"]!, grid.BarPhase);
        Assert.Equal((double)expected["barSure"]!, grid.BarSure!.Value, 0.002);
    }

    /// <summary>A made-up loudness of 24 bands: a hit that fades every <paramref name="period"/> frames, one halfway with its
    /// own strength, and noise.</summary>
    private static float[] Loudness(int frames, double phase, double period, double halfway)
    {
        var log = new float[frames * 24];
        for (var f = 0; f < frames; f++)
        {
            var at = (f - phase) / period + 8;
            double since = (at - Math.Floor(at)) * period, other = (at + 0.5 - Math.Floor(at + 0.5)) * period;
            for (var b = 0; b < 24; b++)
                log[f * 24 + b] = (float)(1 + 0.2 * Noise[(f * 24 + b) % 4096] + 2 * Math.Exp(-since / (3 + b % 5)) + halfway * Math.Exp(-other / (4 + b % 7)));
        }
        return log;
    }

    [Fact]
    public void ItCountsAsOnTheIPhone()
    {
        foreach (var one in Cases["sure"]!.AsArray())
        {
            int frames = (int)one!["frames"]!;
            double phase = (double)one["phase"]!, period = (double)one["period"]!, onsets = (double)one["onsets"]!;
            var log = Loudness(frames, phase, period, (double)one["halfway"]!);
            var sure = OffBeat.Sure(log, frames, phase, period, onsets);
            Assert.Equal((double)one["sure"]!, sure, 0.00005);
            Assert.Equal((bool)one["off"]!, OffBeat.IsOff(log, frames, phase, period, onsets, kick: false));
            Assert.Equal((bool)one["offByKick"]!, OffBeat.IsOff(log, frames, phase, period, onsets, kick: true));
        }
    }
}
