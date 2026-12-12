using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Suggestions;

// Port of Sources/SonglessHubKit/SuggestionRecords.swift: what Songless suggests and what it shouldn't (collections "block",
// "find" and "daily", hub/PROTOCOL.md 7a). Records only; the rules are in SuggestionBlocks, Finds and DailyMix.

/// <summary>A song or artist that isn't suggested any more. Its id is <c>song:&lt;song id&gt;</c> or
/// <c>artist:&lt;the name, normalized&gt;</c>.</summary>
public sealed record BlockRecord
{
    /// <summary>The song, for the list in Settings and to know it on another service.</summary>
    [JsonConverter(typeof(SuggestedTrack))] public Track? Track { get; init; }
    /// <summary>The artist's name as written.</summary>
    [JsonConverter(typeof(TextOrNull))] public string? Name { get; init; }
    /// <summary>Unix ms.</summary>
    [JsonConverter(typeof(SharedTime))] public long At { get; init; }
}

/// <summary>What the listener made of a find.</summary>
public enum FindState { New, Kept, Gone }

/// <summary>A song Songless suggested and the listener heard to the end. Its id is the song's.</summary>
public sealed record FindRecord
{
    /// <summary>Null for a song of a service this version doesn't know.</summary>
    [JsonConverter(typeof(SuggestedTrack))] public required Track? Track { get; init; }
    /// <summary>When it was found, Unix ms.</summary>
    [JsonConverter(typeof(SharedTime))] public long At { get; init; }
    [JsonConverter(typeof(FindStateText))] public FindState State { get; init; }
}

/// <summary>Your Mix of one day; its id is the day (<c>2026-03-14</c>). Whichever device makes it first, the others show the
/// same.</summary>
public sealed record DailyMixRecord
{
    [JsonConverter(typeof(SuggestedTracks))] public required IReadOnlyList<Track> Tracks { get; init; }
    /// <summary>The ids (<c>&lt;provider&gt;:&lt;trackId&gt;</c>) of the songs in it that are new to the listener.</summary>
    [JsonConverter(typeof(Texts))] public IReadOnlyList<string> Fresh { get; init; } = [];
    /// <summary>When it was made, Unix ms.</summary>
    [JsonConverter(typeof(SharedTime))] public long At { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(BlockRecord))]
[JsonSerializable(typeof(FindRecord))]
[JsonSerializable(typeof(DailyMixRecord))]
internal sealed partial class SuggestionJson : JsonSerializerContext;

/// <summary>The collections.</summary>
public static class SuggestionSpecs
{
    public static SharedSpec<BlockRecord> Block { get; } = new("block", SuggestionJson.Default.BlockRecord, Cap: 2000, WhenFull.Refuse);
    public static SharedSpec<FindRecord> Find { get; } = new("find", SuggestionJson.Default.FindRecord, Cap: 500, IsAutomatic: true);
    /// <summary>A few days, so yesterday's songs stay out of today's.</summary>
    public static SharedSpec<DailyMixRecord> Daily { get; } =
        new("daily", SuggestionJson.Default.DailyMixRecord, Cap: 4, IsAutomatic: true, IsInBackup: false);
}

// The other app's forgiving reading: what can't be read is left out, the record stays.

/// <summary>A song as the hub carries it.</summary>
internal sealed class SuggestedTrack : JsonConverter<Track?>
{
    public override Track? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => SharedRecords.TrackFrom(JsonNode.Parse(ref reader));

    public override void Write(Utf8JsonWriter writer, Track? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue();
        else SharedRecords.TrackNode(value).WriteTo(writer);
    }
}

internal sealed class SuggestedTracks : JsonConverter<IReadOnlyList<Track>>
{
    public override IReadOnlyList<Track> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        JsonNode.Parse(ref reader) is JsonArray list ? list.Select(SharedRecords.TrackFrom).OfType<Track>().ToList() : throw new JsonException("no songs");

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<Track> value, JsonSerializerOptions options) =>
        new JsonArray([.. value.Select(t => (JsonNode)SharedRecords.TrackNode(t))]).WriteTo(writer);
}

internal sealed class Texts : JsonConverter<IReadOnlyList<string>>
{
    public override IReadOnlyList<string> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        JsonNode.Parse(ref reader) is JsonArray list ? list.Select(SharedRecords.String).OfType<string>().ToList() : [];

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var text in value) writer.WriteStringValue(text);
        writer.WriteEndArray();
    }
}

internal sealed class TextOrNull : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => SharedRecords.String(JsonNode.Parse(ref reader));

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

/// <summary>A state from a later version counts as kept: it was decided somehow, so it doesn't come back as new.</summary>
internal sealed class FindStateText : JsonConverter<FindState>
{
    public override FindState Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        SharedRecords.String(JsonNode.Parse(ref reader)) switch { null or "new" => FindState.New, "gone" => FindState.Gone, _ => FindState.Kept };

    public override void Write(Utf8JsonWriter writer, FindState value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch { FindState.New => "new", FindState.Gone => "gone", _ => "kept" });
}
