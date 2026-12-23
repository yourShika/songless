using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenMusic.Core;

// Port of Sources/SonglessLogic/Flow/FlowTaste.swift: which Flow plays, and what the listener wants of Flow Experimental.

/// <summary>A word of a newer version (or anything else that isn't one of ours) is the first value, never an error: one
/// setting must not take the others with it.</summary>
public sealed class LenientEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly Dictionary<string, T> Values = Enum.GetValues<T>().ToDictionary(Raw);

    public static string Raw(T value) => char.ToLowerInvariant(value.ToString()[0]) + value.ToString()[1..];

    public static T? Parse(string? raw) => raw is not null && Values.TryGetValue(raw, out var value) ? value : null;

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return Parse(reader.GetString()) ?? default;
        reader.Skip();
        return default;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(Raw(value));
}

/// <summary>For a value that may be missing: a word of a newer version is nothing, as if it weren't there.</summary>
public sealed class LenientNullableEnumConverter<T> : JsonConverter<T?> where T : struct, Enum
{
    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return LenientEnumConverter<T>.Parse(reader.GetString());
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
    {
        if (value is { } known) writer.WriteStringValue(LenientEnumConverter<T>.Raw(known));
        else writer.WriteNullValue();
    }
}

/// <summary>0…100. Another number is the nearest one, anything else the default: as <see cref="LenientEnumConverter{T}"/>.</summary>
public sealed class LenientIntensityConverter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.GetDouble() is var number && double.IsFinite(number))
            return (int)Math.Clamp(Math.Round(number, MidpointRounding.AwayFromZero), 0, 100);
        reader.Skip();
        return FlowTaste.DefaultIntensity;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

/// <summary>For a switch that is on by default: anything but true or false is on.</summary>
public sealed class LenientSwitchConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var isOn = reader.TokenType != JsonTokenType.False;
        reader.Skip();
        return isOn;
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
}

/// <summary>Which Flow plans the transitions.</summary>
[JsonConverter(typeof(LenientEnumConverter<FlowVersion>))]
public enum FlowVersion
{
    Classic,
    Experimental,
}

/// <summary>How much Flow Experimental may be heard at work.</summary>
[JsonConverter(typeof(LenientEnumConverter<FlowCharacter>))]
public enum FlowCharacter
{
    Natural,
    Balanced,
    Creative,
}

/// <summary>About how long Flow Experimental's transitions are.</summary>
[JsonConverter(typeof(LenientEnumConverter<FlowLength>))]
public enum FlowLength
{
    Automatic,
    Short,
    Medium,
    Long,
}

/// <summary>What the listener picked for Flow Experimental (Settings › Transitions). Read when a transition is planned:
/// one that plays keeps what it was planned with.</summary>
public sealed record FlowTaste
{
    public const int DefaultIntensity = 40;

    // (set, not init: read by a source-generated context, a field that is missing would lose its default otherwise)

    [JsonPropertyName("character")] public FlowCharacter Character { get; set; } = FlowCharacter.Natural;
    [JsonPropertyName("length")] public FlowLength Length { get; set; } = FlowLength.Automatic;
    /// <summary>0…100: how far the bands are handed over apart from each other, and how much room there is. 0: volume only.</summary>
    [JsonPropertyName("intensity")] [JsonConverter(typeof(LenientIntensityConverter))] public int Intensity { get; set; } = DefaultIntensity;
    /// <summary>One bass at a time.</summary>
    [JsonPropertyName("bassHandover")] [JsonConverter(typeof(LenientSwitchConverter))] public bool BassHandover { get; set; } = true;
    [JsonPropertyName("protectVocals")] [JsonConverter(typeof(LenientSwitchConverter))] public bool ProtectVocals { get; set; } = true;
    [JsonPropertyName("harmony")] [JsonConverter(typeof(LenientSwitchConverter))] public bool Harmony { get; set; } = true;
    [JsonPropertyName("evenLoudness")] [JsonConverter(typeof(LenientSwitchConverter))] public bool EvenLoudness { get; set; } = true;
    [JsonPropertyName("naturalOutros")] [JsonConverter(typeof(LenientSwitchConverter))] public bool NaturalOutros { get; set; } = true;

    [JsonIgnore] public FlowTaste Normalized => Intensity is >= 0 and <= 100 ? this : this with { Intensity = Math.Clamp(Intensity, 0, 100) };
}
