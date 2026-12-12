using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Support;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>The songs of a DJ set. The Swift twin is Tests/SonglessLogicTests/TracklistTests.swift; both read
/// Fixtures/swift/tracklists.json (made-up sets).</summary>
public sealed class TracklistTests
{
    private static readonly JsonObject Root = (JsonObject)JsonNode.Parse(Fixture("swift/tracklists"))!;

    public static TheoryData<string> Names => [.. Root["lists"]!.AsArray().Select(c => (string)c!["name"]!)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Lists(string name)
    {
        var c = Root["lists"]!.AsArray().First(c => (string)c!["name"]! == name)!;
        Assert.Equal(c["songs"].Deserialize<List<TracklistEntry>>(), Tracklist.Parse((string)c["text"]!, (double?)c["duration"])?.Entries);
    }

    [Fact]
    public void Searches()
    {
        foreach (var c in Root["searches"]!.AsArray())
            Assert.Equal((string?)c!["search"], new TracklistEntry(0, (string)c["title"]!, (string?)c["artist"]).SearchText);
    }

    [Fact]
    public void Walking()
    {
        var walk = Root["walk"]!;
        var list = new Tracklist([.. walk["starts"]!.AsArray().Select(s => new TracklistEntry((double)s!, "a"))]);
        foreach (var c in walk["at"]!.AsArray()) Assert.Equal((int)c![1]!, list.Index((double)c[0]!));
        foreach (var c in walk["next"]!.AsArray()) Assert.Equal((double?)c![1], list.Next((double)c[0]!));
        foreach (var c in walk["previous"]!.AsArray()) Assert.Equal((double)c![1]!, list.Previous((double)c[0]!));
        Assert.Equal(754, list.End(0, 3000));
        Assert.Equal(3000, list.End(2, 3000));
        Assert.Null(new Tracklist([new TracklistEntry(5, "a")]).Index(1));
    }
}
