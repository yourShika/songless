using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>Songless playlists as records: one each, in parts when they are large. The iPhone's twin is
/// Tests/SonglessHubKitTests/HubMixRecordsTests.swift, with the same records.</summary>
public class MixRecordsTests
{
    private static readonly Guid Id = Guid.Parse("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162");
    private const string Key = "6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162";

    private static List<Track> Songs(int count, int longer = 0) => [.. Enumerable.Range(0, count).Select(i => new Track
    {
        ProviderID = $"s{i}", Provider = ProviderId.Spotify, Title = $"Song {i}" + new string('x', longer), Artists = [], Duration = 200,
    })];

    private static Mix MixOf(List<Track> tracks, byte[]? cover = null) => new()
    {
        Id = Id, Title = "Road Trip", Tracks = tracks, About = "For the car", Cover = cover,
        Created = DateTimeOffset.FromUnixTimeMilliseconds(1_765_000_000_250), Updated = DateTimeOffset.FromUnixTimeSeconds(1_765_396_795),
        Pinned = DateTimeOffset.FromUnixTimeSeconds(1_765_396_700),
    };

    private static byte[] Cover(int count) => [.. Enumerable.Repeat((byte)0x41, count)];

    private static List<SharedRecord> Pack(Mix mix, MixParts? had = null) => MixRecords.Pack(mix, 1_765_396_000, had)!;

    /// <summary>Through the wire as text, the way the hub hands them on.</summary>
    private static MixInbox.Taken? Unpack(IEnumerable<SharedRecord> records, MixInbox inbox)
    {
        MixInbox.Taken? result = null;
        foreach (var r in records)
        {
            var record = r with { Data = r.Data is { } data ? JsonNode.Parse(SharedRecords.Text(data)) : null };
            if (record.Collection == MixRecords.PartCollection) inbox.TakePart(record);
            if (record.Collection == "mix" && !record.Deleted && inbox.Take(Id, record) is { Outcome: MixInbox.Outcome.Mix } taken) result = taken;
        }
        return result;
    }

    private static void AssertSame(Mix expected, MixInbox.Taken? actual)
    {
        Assert.NotNull(actual?.Mix);
        Assert.True(MixMerge.SameContent(expected, actual.Mix));
        Assert.Equal((expected.Pinned, expected.Created, expected.Updated), (actual.Mix.Pinned, actual.Mix.Created, actual.Mix.Updated));
        Assert.Equal(1_765_396_000, actual.MadeFrom);
        Assert.False(actual.CoverMissing);
    }

    [Fact]
    public void AnOrdinaryPlaylistIsOneRecord()
    {
        var mix = MixOf(Songs(3), [1, 2, 3]);
        var record = Assert.Single(Pack(mix));
        Assert.Equal(("mix", Key, 1_765_396_795_000), (record.Collection, record.Id, record.UpdatedAt));
        var inbox = new MixInbox();
        AssertSame(mix, Unpack([record], inbox));
        // An app from before says nothing about versions and parts.
        var old = new SharedRecord("mix", Key, 1, Data: JsonNode.Parse("""{"title":"Old","tracks":[],"created":1,"updated":1}"""));
        Assert.Null(Unpack([old], inbox)!.MadeFrom);
    }

    [Fact]
    public void ACoverThatDoesNotFitGoesOnItsOwn()
    {
        var mix = MixOf(Songs(2400), Cover(330_000));
        var records = Pack(mix);
        Assert.Equal([$"{Key}/cover", Key], records.Select(r => r.Id));
        // The record an app from before reads: the whole playlist, only without the cover.
        var bare = SharedRecords.MixFrom(Id, records[1].Data, records[1].UpdatedAt)!;
        Assert.Equal(("Road Trip", 2400), (bare.Title, bare.Tracks.Count));
        Assert.Null(bare.Cover);
        AssertSame(mix, Unpack(records, new MixInbox()));
        // Without that part (a hub that lost it) it still arrives, and says that its cover is missing.
        var without = Unpack([records[1]], new MixInbox())!;
        Assert.True(without.CoverMissing);
        Assert.Equal(2400, without.Mix!.Tracks.Count);
    }

    [Fact]
    public void ALargePlaylistGoesInParts()
    {
        var mix = MixOf(Songs(9000), Cover(200_000));
        var records = Pack(mix);
        Assert.All(records, r => Assert.True(MixRecords.Size(r.Data!) <= SharedRecords.MaxDataLength));
        Assert.Equal("mix", records[^1].Collection);
        Assert.True(records.Count(r => r.Collection == "mix.part") >= 3);
        // No title: an app from before skips the record and keeps the playlist it has.
        var manifest = (JsonObject)records[^1].Data!;
        Assert.False(manifest.ContainsKey("title"));
        Assert.Null(SharedRecords.MixFrom(Id, manifest, records[^1].UpdatedAt));
        Assert.Equal(("Road Trip", 9000), ((string)manifest["name"]!, (int)manifest["count"]!));
        var inbox = new MixInbox();
        AssertSame(mix, Unpack(records, inbox));
        Assert.Empty(inbox.Incomplete);
    }

    [Fact]
    public void MissingPartsAreAskedForOnce()
    {
        var mix = MixOf(Songs(9000));
        var records = Pack(mix);
        var inbox = new MixInbox();
        // The first part was seen before a restart.
        Assert.Null(Unpack(records.Skip(1), inbox));
        Assert.Equal([Key], inbox.Incomplete);
        AssertSame(mix, Unpack(records, inbox));
        Assert.Empty(inbox.Incomplete);
        // Parts of another version don't count.
        Assert.Null(Unpack([records[0] with { UpdatedAt = records[0].UpdatedAt - 1000 }, .. records.Skip(1)], inbox));
        inbox.GiveUp();
        Assert.Empty(inbox.Incomplete);
    }

    [Fact]
    public void PartsNotNeededAnyMoreAreRemoved()
    {
        var had = new MixParts();
        foreach (var record in Pack(MixOf(Songs(20_000), Cover(600))))
        {
            if (MixRecords.PartOf(record) is not var (mix, key)) continue;
            Assert.Equal(Key, mix);
            had = had.Take(key, record.Deleted);
        }
        Assert.True(had.Songs >= 3 && had.Cover);
        var smaller = Pack(MixOf(Songs(9000)), had);
        var gone = smaller.Where(r => r.Deleted).Select(r => r.Id).ToList();
        Assert.Contains($"{Key}/cover", gone);
        Assert.Contains($"{Key}/{had.Songs - 1}", gone);
        Assert.Equal(Key, smaller[^1].Id);
        Assert.Equal(had.Songs + 1, Pack(MixOf(Songs(3)), had).Count(r => r.Deleted));
        var removal = MixRecords.Removal(Id, DateTimeOffset.FromUnixTimeSeconds(5), had);
        Assert.Equal(had.Songs + 2, removal.Count);
        Assert.All(removal, r => Assert.True(r.Deleted && r.UpdatedAt == 5000));
        foreach (var record in removal) if (MixRecords.PartOf(record) is var (_, key)) had = had.Take(key, deleted: true);
        Assert.True(had.IsEmpty);
    }

    [Fact]
    public void APlaylistTooLargeEvenInPartsStaysHere() => Assert.Null(MixRecords.Pack(MixOf(Songs(3, longer: 450_000))));

    [Fact]
    public void ReadsAndWritesTheSameParts()
    {
        // The iPhone's test reads the same two records.
        var inbox = new MixInbox();
        var taken = Unpack([
            new SharedRecord("mix.part", $"{Key}/0", 1_765_396_795_000, Data: JsonNode.Parse("""{"tracks":[{"id":"a","provider":"spotify","title":"A","artists":[]}]}""")),
            new SharedRecord("mix", Key, 1_765_396_795_000, Data: JsonNode.Parse(
                """{"name":"Big","parts":1,"count":1,"created":1765000000250,"updated":1765396795000,"base":1765396000000}""")),
        ], inbox)!;
        Assert.Equal(("Big", "spotify:a", 1_765_396_000), (taken.Mix!.Title, taken.Mix.Tracks.Single().Id, taken.MadeFrom));
        var big = Pack(MixOf(Songs(9000)) with { Title = "Big", About = null, Pinned = null });
        Assert.StartsWith("""{"tracks":[{"id":"s0","provider":"spotify","title":"Song 0","artists":[]""", SharedRecords.Text(big[0].Data!));
        Assert.Equal($$"""{"name":"Big","parts":{{big.Count - 1}},"count":9000,"created":1765000000250,"updated":1765396795000,"base":1765396000000}""",
            SharedRecords.Text(big[^1].Data!));
    }
}
