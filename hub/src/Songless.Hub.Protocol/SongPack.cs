using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Songless.Hub.Protocol;

/// <summary>One thing in a pack: lyrics, a clip, a page.</summary>
/// <param name="Kind"><see cref="PackKinds"/>; a reader leaves out the ones it doesn't know.</param>
/// <param name="Info">Short facts about it, by name.</param>
/// <param name="At">When it was looked up (Unix ms).</param>
public sealed record PackItem(string Kind, byte[] Bytes, IReadOnlyDictionary<string, string>? Info = null, long? At = null);

/// <summary>The JSON is the apps' own for these (Lyrics, Playlist, Album, Track), the same on every device.</summary>
public static class PackKinds
{
    /// <summary>JSON: a song's lyrics.</summary>
    public const string Lyrics = "lyrics";
    /// <summary>An MP4 clip.</summary>
    public const string Canvas = "canvas";
    /// <summary>JSON: the playlist or album a page is about.</summary>
    public const string Playlist = "playlist", Album = "album";
    /// <summary>JSON: the page's songs, a list.</summary>
    public const string Tracks = "tracks";
    /// <summary>JSON: more albums by the artist, a list.</summary>
    public const string More = "more";
}

/// <summary>
/// Songless's own file for what it has looked up once: kept on a device, and given to the listener's other devices as it is
/// (PROTOCOL.md 7e), so that no service is asked for it twice. SonglessHubKit has the same (SongPack.swift).
/// <code>"SLP1" | uint32 LE: length of the list | the list, JSON | the items' bytes, one after the other</code>
/// </summary>
/// <param name="Key">What it is about: <c>lyrics:provider:trackId</c>, <c>canvas:…</c>, <c>playlist:…</c>, <c>album:…</c>.</param>
public sealed record SongPack(string Key, IReadOnlyList<PackItem> Items)
{
    /// <summary>The format's name in <c>song.ask</c>, and the file's extension.</summary>
    public const string Format = "slp1";
    /// <summary>The word in <see cref="DeviceView.Commands"/> of a device that gives packs.</summary>
    public const string Gives = "pack";
    /// <summary>Before the key in <c>song.ask</c>.</summary>
    public const string AskPrefix = "pack:";
    public const int MaxBytes = 64 * 1024 * 1024, MaxListBytes = 1024 * 1024, MaxItems = 64;

    private static readonly byte[] Magic = "SLP1"u8.ToArray();

    internal sealed record Listed
    {
        public string Kind { get; init; } = "";
        public long Size { get; init; }
        public long? At { get; init; }
        public Dictionary<string, string>? Info { get; init; }
    }

    internal sealed record List
    {
        public string Key { get; init; } = "";
        public List<Listed> Items { get; init; } = [];
    }

    public PackItem? Item(string kind) => Items.FirstOrDefault(i => i.Kind == kind);

    public byte[] ToBytes()
    {
        var list = JsonSerializer.SerializeToUtf8Bytes(new List
        {
            Key = Key,
            Items = [.. Items.Select(i => new Listed { Kind = i.Kind, Size = i.Bytes.Length, At = i.At, Info = i.Info is { Count: > 0 } info ? info.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary() : null })],
        }, SongPackJson.Default.List);
        var bytes = new byte[8 + list.Length + Items.Sum(i => i.Bytes.Length)];
        Magic.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)list.Length);
        list.CopyTo(bytes, 8);
        var at = 8 + list.Length;
        foreach (var item in Items)
        {
            item.Bytes.CopyTo(bytes, at);
            at += item.Bytes.Length;
        }
        return bytes;
    }

    /// <summary>Null when it isn't a whole pack.</summary>
    public static SongPack? Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 8 or > MaxBytes || !bytes[..4].SequenceEqual(Magic)) return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        if (length > MaxListBytes || length > bytes.Length - 8) return null;
        List? list;
        try { list = JsonSerializer.Deserialize(bytes.Slice(8, (int)length), SongPackJson.Default.List); }
        catch (JsonException) { return null; }
        if (list is not { Key.Length: > 0, Items.Count: <= MaxItems }) return null;
        var items = new List<PackItem>();
        long at = 8 + length;
        foreach (var item in list.Items)
        {
            if (item is null || item.Size < 0 || item.Size > bytes.Length - at) return null;
            items.Add(new PackItem(item.Kind, bytes.Slice((int)at, (int)item.Size).ToArray(), item.Info, item.At));
            at += item.Size;
        }
        return at == bytes.Length ? new SongPack(list.Key, items) : null;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SongPack.List))]
internal sealed partial class SongPackJson : JsonSerializerContext;
