using System.Text.Json.Nodes;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Songs out of text and screenshots. The Swift twin is Tests/SonglessLogicTests/SongListTextTests.swift; both
/// read Fixtures/swift/song-lists.json (made-up songs, places as text recognition gives them).</summary>
public sealed class SongListTextTests
{
    private static readonly JsonObject Root = (JsonObject)JsonNode.Parse(Fixture("swift/song-lists"))!;

    private static string Show(IEnumerable<PlaylistFileEntry> songs) =>
        string.Join("\n", songs.Select(s => $"{s.Artist} | {s.Title} | {s.Duration} | {s.Album} | {s.Link}"));

    private static string Wanted(JsonNode c) => Show(c["songs"]!.AsArray().Select(s => new PlaylistFileEntry
    {
        Artist = (string)s!["artist"]!, Title = (string)s["title"]!, Duration = (double?)s["duration"], Album = (string)s["album"]!, Link = (string)s["link"]!,
    }));

    public static TheoryData<string> Names(string kind) => [.. Root[kind]!.AsArray().Select(c => (string)c!["name"]!)];

    [Theory]
    [MemberData(nameof(Names), "texts")]
    public void Texts(string name)
    {
        var c = Root["texts"]!.AsArray().First(c => (string)c!["name"]! == name)!;
        var found = SongListText.Parse((string)c["text"]!, (bool?)c["titleFirst"] ?? false);
        Assert.Equal(Wanted(c), Show(found.Songs));
        Assert.Equal((string?)c["listName"], found.Name);
    }

    [Theory]
    [MemberData(nameof(Names), "pictures")]
    public void Pictures(string name)
    {
        var c = Root["pictures"]!.AsArray().First(c => (string)c!["name"]! == name)!;
        var found = SongListText.Parse(c["lines"]!.AsArray().Select(l => new SeenLine((string)l!["text"]!, (double)l["x"]!, (double)l["y"]!, (double)l["width"]!, (double)l["height"]!)));
        Assert.Equal(Wanted(c), Show(found.Songs));
        Assert.Equal((string?)c["listName"], found.Name);
    }

    /// <summary>The lines shown for checking read back as the same songs.</summary>
    [Fact]
    public void TextReadsBack()
    {
        PlaylistFileEntry[] songs = [new() { Artist = "Blue Foxes", Title = "Paper Moon", Duration = 185 }, new() { Artist = "Duo X", Title = "Nacht - Live" }, new() { Title = "Regen" }, new() { Artist = "A", Title = "B" }];
        Assert.Equal(Show(songs), Show(SongListText.Parse(SongListText.TextOf(songs)).Songs));
        Assert.Equal(4, SongListText.Joined(songs, songs[1..]).Count);
    }

    [Fact]
    public void LongTextStaysQuick()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(SongListText.MaxSongs, SongListText.Parse(string.Concat(Enumerable.Repeat("Blue Foxes - Paper Moon\n", 30_000))).Songs.Count);
        SongListText.Parse(new string('-', 300_000));
        SongListText.Parse(string.Concat(Enumerable.Repeat("a - ", 100_000)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }
}
