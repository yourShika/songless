using System.Text.Json.Nodes;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>M3U8 and CSV, the same files on both apps. The Swift twin is Tests/SonglessLogicTests/PlaylistFilesTests.swift;
/// both read Fixtures/swift/playlist-files.json.</summary>
public sealed class PlaylistFileFixtureTests
{
    private static readonly JsonObject Root = (JsonObject)JsonNode.Parse(Fixture("swift/playlist-files"))!;

    private static PlaylistFileEntry[] Entries(JsonNode? list) => [.. list!.AsArray().Select(e => new PlaylistFileEntry
    {
        Title = (string)e!["title"]!, Artist = (string)e["artist"]!, Album = (string)e["album"]!, Duration = (double?)e["duration"],
        Service = (string)e["service"]!, Link = (string)e["link"]!,
    })];

    [Fact]
    public void Writes()
    {
        var write = Root["write"]!;
        Assert.Equal((string)write["m3u8"]!, PlaylistFiles.WriteM3U8((string)write["name"]!, Entries(write["entries"])));
        Assert.Equal((string)write["csv"]!, PlaylistFiles.WriteCsv(Entries(write["entries"])));
    }

    [Fact]
    public void Reads()
    {
        foreach (var c in Root["read"]!.AsArray())
        {
            Assert.Equal(Entries(c!["expect"]), PlaylistFiles.Read((string)c["text"]!, (string?)c["fileName"]));
            Assert.Equal((string?)c["listName"] ?? "Imported Playlist", PlaylistFiles.NameIn((string)c["text"]!, (string?)c["fileName"]));
        }
    }

    [Fact]
    public void FileNamesDurationsAndServices()
    {
        foreach (var (title, name) in Root["fileNames"]!.AsObject()) Assert.Equal((string)name!, PlaylistFiles.SafeFileName(title));
        foreach (var c in Root["durations"]!.AsArray()) Assert.Equal((double?)c![1], PlaylistFiles.ParseDuration((string)c[0]!));
        foreach (var c in Root["links"]!.AsArray())
            Assert.Equal((string?)c![2], new PlaylistFileEntry { Link = (string)c[0]!, Service = (string)c[1]! }.LinkedService?.RawValue());
    }
}
