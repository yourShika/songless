using System.Text.Json.Serialization;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessHubKit/LyricsRecords.swift: what the listener set for a song's lyrics (collection "lyrics") and
// lines translated on one of their iPhones ("translation"), hub/PROTOCOL.md 7a.

/// <summary>How a song's lyrics are shown; its id is the song that plays, <c>&lt;provider&gt;:&lt;trackId&gt;</c>. Lyrics
/// shown as they are found have no record.</summary>
public sealed record LyricsRecord
{
    /// <summary>Later by this many ms, earlier when negative. Null: as the source times them.</summary>
    [JsonConverter(typeof(LyricsOffsetMs))]
    public int? OffsetMs { get; init; }
    /// <summary>Which lyrics: <c>lrclib:&lt;id&gt;</c>, or <c>none</c> for none at all. Null: what Songless finds.</summary>
    public string? Choice { get; init; }

    [JsonIgnore] public bool IsEmpty => OffsetMs is null or 0 && Choice is null;
}

/// <summary>A song's lines in another language; its id is <c>&lt;language&gt;:&lt;provider&gt;:&lt;trackId&gt;</c>. Only an
/// iPhone makes them, on the iPhone itself.</summary>
public sealed record TranslationRecord
{
    /// <summary>The language they were sung in.</summary>
    public string? From { get; init; }
    /// <summary>The translated text by the line's key (<see cref="LyricsTranslation.Key"/>).</summary>
    public required IReadOnlyDictionary<string, string> Lines { get; init; }

    public static string Id(string language, string song) => $"{language}:{song}";

    public bool Equals(TranslationRecord? other) => other is not null && From == other.From && Lines.Count == other.Lines.Count
        && Lines.All(l => other.Lines.TryGetValue(l.Key, out var text) && text == l.Value);

    public override int GetHashCode() => HashCode.Combine(From, Lines.Count);
}

/// <summary>An offset that can't be one counts as none; the choice is still there.</summary>
internal sealed class LyricsOffsetMs : JsonConverter<int?>
{
    public override int? Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options) =>
        SharedNumber.Real(ref reader) is { } ms && Math.Abs(ms) <= 3_600_000 && Math.Round(ms, MidpointRounding.AwayFromZero) is var whole and not 0 ? (int)whole : null;

    public override void Write(System.Text.Json.Utf8JsonWriter writer, int? value, System.Text.Json.JsonSerializerOptions options)
    {
        if (value is { } number) writer.WriteNumberValue(number);
        else writer.WriteNullValue();
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(LyricsRecord))]
[JsonSerializable(typeof(TranslationRecord))]
internal sealed partial class LyricsRecordsJson : JsonSerializerContext;

public static class LyricsCollections
{
    public static SharedSpec<LyricsRecord> Lyrics { get; } = new("lyrics", LyricsRecordsJson.Default.LyricsRecord, Cap: 5000, WhenFull.Refuse);

    /// <summary>Made again when needed, so not in the backup; about 3 KB a song.</summary>
    public static SharedSpec<TranslationRecord> Translations { get; } =
        new("translation", LyricsRecordsJson.Default.TranslationRecord, Cap: 400, IsAutomatic: true, IsInBackup: false);
}
