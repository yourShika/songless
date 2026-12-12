using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>One playlist changed on two devices, and versions and deleted playlists that are kept. The iPhone's twin is
/// Tests/SonglessLogicTests/MixMergeTests.swift; both read Fixtures/mix-merge.json.</summary>
public class MixMergeTests
{
    private static readonly Guid Id = Guid.NewGuid();

    internal static DateTimeOffset At(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);

    internal static JsonObject Fixture(string name) =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", name + ".json")))!;

    internal static Track Song(string id) => new() { ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = id, Artists = [] };

    private static Mix? MixOf(JsonNode? node) => node is null ? null : new Mix
    {
        Id = Id,
        Title = (string)node["title"]!,
        About = (string?)node["about"],
        Cover = (string?)node["cover"] is { } cover ? System.Text.Encoding.UTF8.GetBytes(cover) : null,
        Pinned = (long?)node["pinned"] is { } pinned ? At(pinned) : null,
        Tracks = [.. node["songs"]!.AsArray().Select(s => Song((string)s!))],
        Created = At(1),
        Updated = At((long)node["version"]!),
    };

    [Fact]
    public void MergesAsTheSharedCasesSay()
    {
        var cases = Fixture("mix-merge")["merges"]!.AsArray();
        Assert.True(cases.Count >= 17);
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            var common = MixOf(c["base"]) is { } b ? MixSnapshot.Of(b) : null;
            var merged = MixMerge.Merge(common, MixOf(c["local"])!, MixOf(c["remote"])!, At((long)c["now"]!));
            var expected = MixOf(c["expect"])!;
            Assert.True(expected.Tracks.Select(t => t.Id).SequenceEqual(merged.Tracks.Select(t => t.Id)), $"{name}: {string.Join(" ", merged.Tracks.Select(t => t.ProviderID))}");
            Assert.True(MixMerge.SameContent(expected, merged), name);
            Assert.True(expected.Pinned == merged.Pinned, name);
            Assert.True(SharedRecords.Version(expected) == SharedRecords.Version(merged), name);
        }
    }

    [Fact]
    public void ArrivalsAsTheSharedCasesSay()
    {
        var cases = Fixture("mix-merge")["arrivals"]!.AsArray();
        Assert.True(cases.Count >= 10);
        foreach (var c in cases)
        {
            var arrival = MixMerge.ArrivalOf(MixOf(c!["remote"])!, (long?)c["madeFrom"], (bool)c["own"]!, MixOf(c["local"]), (long)c["known"]!);
            Assert.True((string)c["expect"]! == (arrival == MixMerge.Arrival.Merge ? "merge" : "newest"), (string)c["name"]!);
        }
    }

    [Fact]
    public void AnAppWithoutPartsLosesNothingItDidNotHave()
    {
        var cases = Fixture("mix-merge")["oldApps"]!.AsArray();
        Assert.True(cases.Count >= 10);
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            var (common, local, remote) = (MixSnapshot.Of(MixOf(c["common"])!), MixOf(c["local"])!, MixOf(c["remote"])!);
            var madeFrom = (long?)c["madeFrom"];
            var unseen = MixMerge.UnseenBy(remote, madeFrom, (bool?)c["coverApart"] == true, new MixParts((int)c["songParts"]!, (bool)c["coverPart"]!));
            Assert.True((string)c["unseen"]! == unseen.ToString().ToLowerInvariant(), name);
            var arrival = MixMerge.ArrivalOf(remote, madeFrom, own: false, local, common.Version, unseen);
            Assert.True((string)c["arrival"]! == arrival.ToString().ToLowerInvariant(), name);
            if (MixOf(c["expect"]) is not { } expected) continue;
            var merged = MixMerge.Merge(MixMerge.BaseFor(common, remote, unseen), local, remote, At((long)c["now"]!));
            Assert.True(MixMerge.SameContent(expected, merged) && expected.Updated == merged.Updated, $"{name}: {string.Join(" ", merged.Tracks.Select(t => t.ProviderID))}");
        }
    }

    [Fact]
    public void ReplacedVersionsAsTheSharedCasesSay()
    {
        var cases = Fixture("mix-merge")["replaced"]!.AsArray();
        Assert.True(cases.Count >= 5);
        foreach (var c in cases)
        {
            List<KeptMix> kept = [];
            foreach (var step in c!["steps"]!.AsArray())
                kept = KeptMix.Replacing(MixOf(step!["from"])!, MixOf(step["to"])!, kept, At((long)step["now"]!), (bool)step["fromHub"]!);
            var songs = KeptMix.VersionsOf(Id, kept).Select(k => string.Join(" ", k.Mix.Tracks.Select(t => t.ProviderID))).ToList();
            Assert.True(c["expect"]!.AsArray().Select(n => (string)n!).SequenceEqual(songs), $"{c["name"]}: {string.Join(", ", songs)}");
            var back = KeptMix.FromNode((JsonArray)JsonNode.Parse(KeptMix.ToNode(kept).ToJsonString())!);
            Assert.Equal(kept.Select(k => (k.Id, k.By)), back.Select(k => (k.Id, k.By)));
        }
    }

    [Fact]
    public void ADateAheadOfTheHubIsCorrected()
    {
        var cases = Fixture("mix-merge")["versions"]!.AsArray();
        Assert.True(cases.Count >= 6);
        foreach (var c in cases)
            Assert.True((long)c!["expect"]! == MixMerge.VersionToSend((long)c["version"]!, (long)c["known"]!, (long)c["hubNow"]!), (string)c["name"]!);
    }

    [Fact]
    public void AVersionIsAlwaysLaterThanTheOneBefore()
    {
        Assert.Equal(At(200), MixMerge.Later(At(100), At(200)));
        // The same second, and a clock that is behind.
        Assert.Equal(At(101), MixMerge.Later(At(100), At(100).AddSeconds(0.9)));
        Assert.Equal(At(101), MixMerge.Later(At(100).AddSeconds(0.5), At(40)));
    }

    [Fact]
    public void SnapshotsKeepWhatMergingNeeds()
    {
        var mix = new Mix { Id = Id, Title = "Road", Tracks = [Song("a")], Created = At(5), Updated = At(5), Cover = "one"u8.ToArray(), About = "x", Pinned = At(7) };
        var snapshot = MixSnapshot.Of(mix);
        // FNV-1a of "one"; the iPhone's test has the same.
        Assert.Equal("1a08aa1921ca5caf", snapshot.Cover);
        Assert.Equal(["youtubeMusic:a"], snapshot.Songs);
        var back = MixSnapshot.From(JsonNode.Parse(snapshot.ToNode().ToJsonString()))!;
        Assert.Equal(snapshot with { Songs = back.Songs }, back);
        Assert.Equal(snapshot.Songs, back.Songs);
        Assert.Null(MixSnapshot.Of(mix with { Cover = [] }).Cover);
    }

    // MARK: Kept for a month

    private static Mix Road(Guid id, params string[] songs) => new() { Id = id, Title = "Road", Tracks = [.. songs.Select(Song)], Created = At(1), Updated = At(1) };

    [Fact]
    public void DeletedPlaylistsAreKeptForAMonth()
    {
        var other = Guid.NewGuid();
        var kept = KeptMix.Deleting(Road(Id, "a"), [], At(0));
        kept = KeptMix.Deleting(Road(other, "b"), kept, At(86_400));
        Assert.Equal([other, Id], KeptMix.DeletedIn(kept).Select(k => k.Mix.Id));
        // Deleted again after it was restored: once, with what it had then.
        kept = KeptMix.Deleting(Road(Id, "a", "c"), kept, At(2 * 86_400));
        Assert.Equal([Id, other], KeptMix.DeletedIn(kept).Select(k => k.Mix.Id));
        Assert.Equal(2, KeptMix.DeletedIn(kept)[0].Mix.Tracks.Count);
        Assert.Equal(30, KeptMix.DeletedIn(kept)[0].DaysLeft(At(2 * 86_400)));
        Assert.Equal([Id], KeptMix.Current(kept, At(31 * 86_400 + 1)).Select(k => k.Mix.Id));
        Assert.Empty(KeptMix.Current(kept, At(32 * 86_400)));
        var back = KeptMix.FromNode((JsonArray)JsonNode.Parse(KeptMix.ToNode(kept).ToJsonString())!);
        Assert.Equal(kept.Select(k => (k.Id, k.At, k.Reason, k.Mix.Tracks.Count)), back.Select(k => (k.Id, k.At, k.Reason, k.Mix.Tracks.Count)));
    }

    [Fact]
    public void ReplacedVersionsAreKeptOncePerBurst()
    {
        Mix a = Road(Id, "a"), ab = Road(Id, "a", "b"), abc = Road(Id, "a", "b", "c");
        // A pin or a new date alone is no other version.
        Assert.Empty(KeptMix.Replacing(a, a, [], At(0), fromHub: true));
        var kept = KeptMix.Replacing(a, ab, [], At(0), fromHub: true);
        // Song after song arriving: what was there before them is kept, not each step.
        kept = KeptMix.Replacing(ab, abc, kept, At(60), fromHub: true);
        Assert.Equal([1], KeptMix.VersionsOf(Id, kept).Select(k => k.Mix.Tracks.Count));
        // Changes made here are kept whatever came before, but not twice.
        kept = KeptMix.Replacing(ab, abc, kept, At(61), fromHub: false);
        kept = KeptMix.Replacing(ab, abc, kept, At(62), fromHub: false);
        Assert.Equal([2, 1], KeptMix.VersionsOf(Id, kept).Select(k => k.Mix.Tracks.Count));
        // At most ten, the oldest go.
        for (var n = 0; n < 12; n++) kept = KeptMix.Replacing(Road(Id, $"n{n}"), a, kept, At(1000 * (n + 1)), fromHub: true);
        var versions = KeptMix.VersionsOf(Id, kept);
        Assert.Equal(10, versions.Count);
        Assert.Equal("n11", versions[0].Mix.Tracks[0].ProviderID);
        Assert.Equal("n2", versions[^1].Mix.Tracks[0].ProviderID);
    }
}
