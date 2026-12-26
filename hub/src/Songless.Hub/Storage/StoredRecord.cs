using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Songless.Hub.Protocol;

namespace Songless.Hub.Storage;

/// <summary>A shared record as the hub keeps it: its data as the bytes that came. Parsed, a list of small numbers takes ten
/// times its text, so one library full of them would be more than the container has.</summary>
internal sealed record StoredRecord
{
    public string Collection { get; init; } = "";
    public string Id { get; init; } = "";
    public long UpdatedAt { get; init; }
    public bool Deleted { get; init; }
    [JsonConverter(typeof(RawJson))]
    public byte[]? Data { get; init; }
    public long Revision { get; init; }
    public string? DeviceId { get; init; }

    public static StoredRecord From(LibraryRecord record) => new()
    {
        Collection = record.Collection,
        Id = record.Id,
        UpdatedAt = record.UpdatedAt,
        Deleted = record.Deleted,
        Data = record.Data is { } data ? JsonMarshal.GetRawUtf8Value(data).ToArray() : null,
        Revision = record.Revision,
        DeviceId = record.DeviceId,
    };

    public LibraryRecord ToRecord() => new()
    {
        Collection = Collection,
        Id = Id,
        UpdatedAt = UpdatedAt,
        Deleted = Deleted,
        Data = Data is null ? null : JsonElement.Parse(Data),
        Revision = Revision,
        DeviceId = DeviceId,
    };

    /// <summary>Whether this can go out to a device again. A text with half a character in it (<c>"\ud83d"</c> alone) can be
    /// read but not written, and one such record would end every device's sync with an error.</summary>
    public static bool CanBeSent(ReadOnlySpan<byte> data)
    {
        if (!Utf8.IsValid(data)) return false;
        if (data.IndexOf("\\u"u8) < 0) return true; // only an escape stands for half a character
        try
        {
            using var writer = new Utf8JsonWriter(Stream.Null);
            JsonElement.Parse(data).WriteTo(writer);
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>What the record counts for in the library's size: its data, its id and the rest of it.</summary>
    [JsonIgnore]
    public long Weight => WeightOf(Data?.Length ?? 0, Id);

    public static long WeightOf(int dataBytes, string id) => dataBytes + Encoding.UTF8.GetByteCount(id) + 200L;

    internal sealed class RawJson : JsonConverter<byte[]>
    {
        public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var value = JsonDocument.ParseValue(ref reader);
            return JsonMarshal.GetRawUtf8Value(value.RootElement).ToArray();
        }

        public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options) => writer.WriteRawValue(value, skipInputValidation: true);
    }
}

/// <summary>The dates in a playlist's data, which its devices go by rather than the record's own.</summary>
internal static class PlaylistDates
{
    public const string Updated = "updated", Base = "base";

    /// <summary>The time under <paramref name="name"/>, in Unix ms (an iPhone writes every number as a floating one); the latest
    /// when it is there twice. Null when there is none.</summary>
    public static double? Read(JsonElement data, string name)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        double? latest = null;
        foreach (var property in data.EnumerateObject())
            if (property.NameEquals(name) && property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDouble(out var time)
                && !(time <= latest)) latest = time;
        return latest;
    }

    /// <summary>The same data with these times in it, everything else as it was.</summary>
    public static JsonElement With(JsonElement data, params (string Name, long Time)[] times)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            foreach (var property in data.EnumerateObject())
                if (!times.Any(t => property.NameEquals(t.Name))) property.WriteTo(writer);
            foreach (var (name, time) in times) writer.WriteNumber(name, time);
            writer.WriteEndObject();
        }
        return JsonElement.Parse(stream.GetBuffer().AsSpan(0, (int)stream.Length));
    }
}
