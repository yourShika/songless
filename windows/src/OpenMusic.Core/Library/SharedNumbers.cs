using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenMusic.Core.Library;

// Numbers in shared records (sharedTime and sharedNumber in Sources/SonglessHubKit/SharedLedger.swift): whatever another app
// or an edited backup wrote there, it can be counted with. One that isn't a number within ±SharedLedger.MaxTime is left out,
// and the rest of the record is read. Put them on a record type's properties with [JsonConverter].

/// <summary>A time (Unix ms); 0 when there is no real one.</summary>
internal sealed class SharedTime : JsonConverter<long>
{
    public override bool HandleNull => true;
    public override long Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => (long)(SharedNumber.Real(ref reader) ?? 0);
    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

/// <summary>A time (Unix ms) that may be missing.</summary>
internal sealed class SharedTimeOrNull : JsonConverter<long?>
{
    public override long? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => (long?)SharedNumber.Real(ref reader);

    public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options)
    {
        if (value is { } number) writer.WriteNumberValue(number);
        else writer.WriteNullValue();
    }
}

/// <summary>A number that may be missing.</summary>
internal sealed class SharedNumber : JsonConverter<double?>
{
    public override double? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Real(ref reader);

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value is { } number) writer.WriteNumberValue(number);
        else writer.WriteNullValue();
    }

    internal static double? Real(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number) return reader.TryGetDouble(out var number) && Math.Abs(number) <= SharedLedger.MaxTime ? number : null;
        reader.Skip();
        return null;
    }
}
