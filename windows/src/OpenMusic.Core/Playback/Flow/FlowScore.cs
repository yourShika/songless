using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/FlowScore.swift: what a transition of Flow Experimental does, moment by moment.
// Same numbers as the iPhone's.

/// <summary>The ways Flow Experimental brings one song into the next.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FlowBlend>))]
public enum FlowBlend
{
    /// <summary>Two songs that are alike melt into each other, all bands nearly together.</summary>
    [JsonStringEnumMemberName("silk")] Silk,
    /// <summary>Keys and beats that fit: a long time together, the next song already under this one.</summary>
    [JsonStringEnumMemberName("harmonic")] Harmonic,
    /// <summary>The next song comes without its bass; the bass is handed over on a bar.</summary>
    [JsonStringEnumMemberName("bass")] Bass,
    /// <summary>This song dies away, the next one rises from the background.</summary>
    [JsonStringEnumMemberName("floating")] Floating,
    /// <summary>Top, middle and bass change one after another.</summary>
    [JsonStringEnumMemberName("layered")] Layered,
    /// <summary>The middle changes hands where nobody sings.</summary>
    [JsonStringEnumMemberName("vocal")] Vocal,
    /// <summary>This song's ending is heard to the end, the next one comes in under it.</summary>
    [JsonStringEnumMemberName("outro")] Outro,
    /// <summary>A short plain crossfade: nothing more is needed, or would help.</summary>
    [JsonStringEnumMemberName("invisible")] Invisible,
    /// <summary>One song much louder than the other: the levels meet first.</summary>
    [JsonStringEnumMemberName("bridge")] Bridge,
    /// <summary>On one beat and short: tops together, the kicks change hands within a beat.</summary>
    [JsonStringEnumMemberName("rhythm")] Rhythm,
    /// <summary>Songs that don't go together: this one leaves, a breath, the next one comes.</summary>
    [JsonStringEnumMemberName("separation")] Separation,
    /// <summary>Calm music without a beat: very long, very slow.</summary>
    [JsonStringEnumMemberName("ambient")] Ambient,
}

/// <summary>A way a newer version knows reads as none: Flow picks one.</summary>
public sealed class FlowBlendConverter : JsonConverter<FlowBlend?>
{
    public override FlowBlend? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return FlowBlends.Parse(reader.GetString());
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, FlowBlend? value, JsonSerializerOptions options)
    {
        if (value is { } blend) writer.WriteStringValue(blend.RawValue());
        else writer.WriteNullValue();
    }
}

public static class FlowBlends
{
    public static readonly FlowBlend[] All = Enum.GetValues<FlowBlend>();

    public static FlowBlend? Parse(string? raw) => raw is null ? null : All.Cast<FlowBlend?>().FirstOrDefault(b => b!.Value.RawValue() == raw);

    public static string RawValue(this FlowBlend blend) => blend switch
    {
        FlowBlend.Silk => "silk",
        FlowBlend.Harmonic => "harmonic",
        FlowBlend.Bass => "bass",
        FlowBlend.Floating => "floating",
        FlowBlend.Layered => "layered",
        FlowBlend.Vocal => "vocal",
        FlowBlend.Outro => "outro",
        FlowBlend.Invisible => "invisible",
        FlowBlend.Bridge => "bridge",
        FlowBlend.Rhythm => "rhythm",
        FlowBlend.Separation => "separation",
        _ => "ambient",
    };
}

/// <summary>When a band changes hands: the middle of it and how long before and after (0…1 of the transition).</summary>
public readonly record struct FlowTurn(double At, double Width)
{
    internal FlowTurn Toward(FlowTurn other, double part) => new(At + (other.At - At) * part, Width + (other.Width - Width) * part);

    /// <summary>How far it is at <paramref name="p"/>, 0…1, without a corner at either end.</summary>
    internal double Done(double p)
    {
        var x = Math.Clamp((p - At + Width) / (2 * Math.Max(1e-4, Width)), 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>Moved and narrowed so that it begins and ends within the transition, <paramref name="gap"/> included.</summary>
    internal FlowTurn Within(double gap, double end)
    {
        var half = Math.Abs(gap) / 2;
        var width = Math.Min(Width, Math.Max(0.01, (end - 2 * half) / 2));
        return new FlowTurn(Math.Max(half + width, Math.Min(end - half - width, At)), width);
    }
}

/// <summary>
/// A transition of Flow Experimental: when each band goes from this song (A) to the next (B). Both sides of a band move
/// together with equal power, so it is neither louder nor quieter in between; the bands together make a volume and a tone
/// (<see cref="FlowTone"/>) for each song. A begins untouched and ends silent, B the other way round.
/// </summary>
public sealed record FlowScore(FlowBlend Blend, FlowTurn Bass, FlowTurn LowMid, FlowTurn Mid, FlowTurn Presence, FlowTurn Air)
{
    /// <summary>A leaves by so much later than B comes (negative: earlier), 0…1 of the transition.</summary>
    public double Gap { get; init; }
    /// <summary>How loud B's middle and top are already under A, 0…0.4.</summary>
    public double Under { get; init; }
    /// <summary>How much of A goes into the room as it leaves, 0…1, and how much of its width it loses.</summary>
    public double Room { get; init; }
    public double Narrow { get; init; }
    /// <summary>The two are turned down together in the middle by so much, 0…0.3 (where they would be too loud).</summary>
    public double Ease { get; init; }
    /// <summary>The level A goes to before it leaves, and the one B begins with (1: its own).</summary>
    public double Settle { get; init; } = 1;
    public double Rise { get; init; } = 1;

    public FlowTurn Turn(int band) => band switch { 0 => Bass, 1 => LowMid, 2 => Mid, 3 => Presence, _ => Air };

    private static double Smooth(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>How loud a band of A is at <paramref name="p"/> (0…1 of the transition).</summary>
    public double LevelA(int band, double p)
    {
        var turn = Turn(band);
        var level = Math.Cos((turn with { At = turn.At + Gap / 2 }).Done(p) * Math.PI / 2);
        return level * Shared(p) * (1 + (Settle - 1) * Smooth(p * 2));
    }

    /// <summary>How loud a band of B is.</summary>
    public double LevelB(int band, double p)
    {
        var turn = Turn(band);
        var level = Math.Sin((turn with { At = turn.At - Gap / 2 }).Done(p) * Math.PI / 2);
        if (Under > 0 && band > 0) level = Math.Sqrt(level * level + (1 - level * level) * Under * Under * Smooth(p / 0.35));
        return level * Shared(p) * (Rise + (1 - Rise) * Smooth(p * 1.6 - 0.6));
    }

    private double Shared(double p)
    {
        if (Ease <= 0) return 1;
        var s = Math.Sin(Math.Clamp(p, 0, 1) * Math.PI);
        return 1 - Ease * s * s;
    }

    /// <summary>Both songs' effects at <paramref name="p"/>.</summary>
    public (FlowFX A, FlowFX B) Fx(double p)
    {
        if (p <= 0) return (FlowFX.Neutral, new FlowFX { Gain = 0 });
        if (p >= 1) return (new FlowFX { Gain = 0 }, FlowFX.Neutral);
        var (gainA, toneA) = Split(LevelA(0, p), LevelA(1, p), LevelA(2, p), LevelA(3, p), LevelA(4, p));
        var (gainB, toneB) = Split(LevelB(0, p), LevelB(1, p), LevelB(2, p), LevelB(3, p), LevelB(4, p));
        var a = new FlowFX { Gain = (float)gainA, Tone = toneA, Width = (float)(1 - Narrow * Smooth((1 - gainA) * 1.5)) };
        if (Room > 0)
        {
            // The room rings on behind the song: the volume stays up for it, and closes at the very end.
            a = a with
            {
                Gain = (float)(1 - Smooth((p - 0.94) / 0.06)), Body = (float)gainA,
                Room = (float)(Room * 2 * Math.Sqrt(gainA) * (1 - gainA)),
            };
        }
        return (a, new FlowFX { Gain = (float)gainB, Tone = toneB });
    }

    /// <summary>Five levels as a volume and what is left of each band against it.</summary>
    private static (double Gain, FlowTone Tone) Split(double bass, double lowMid, double mid, double presence, double air)
    {
        var gain = Math.Max(bass, Math.Max(lowMid, Math.Max(mid, Math.Max(presence, air))));
        if (!(gain > 1e-3)) return (gain, FlowTone.Flat);
        return (gain, new FlowTone((float)(bass / gain), (float)(lowMid / gain), (float)(mid / gain), (float)(presence / gain), (float)(air / gain)));
    }

    /// <summary>This song audibly loses some of its width, or goes into a room, as it leaves (the editor says so).</summary>
    public bool Narrows => Narrow >= 0.01;
    public bool LeavesIntoRoom => Room >= 0.01;

    /// <summary>Only what the volume can do.</summary>
    public FlowScore VolumeOnly => this with { Bass = Mid, LowMid = Mid, Presence = Mid, Air = Mid, Under = 0, Room = 0, Narrow = 0 };
}
