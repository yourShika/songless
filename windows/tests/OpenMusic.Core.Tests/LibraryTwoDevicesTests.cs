using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.MixMergeTests;

namespace OpenMusic.Core.Tests;

/// <summary>Two PCs and a hub between them: changes on both at once, large playlists, deletions and plays that were taken
/// out (audit I3, B4, B6, D1 and Recently Deleted).</summary>
public sealed class LibraryTwoDevicesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"two-devices-{Guid.NewGuid():N}");
    private DateTimeOffset _now = At(1_765_000_000);
    private readonly Hub _hub = new();
    /// <summary>How far the devices' clock is ahead of the hub's.</summary>
    private int _ahead;
    private long HubNow => _now.ToUnixTimeSeconds() - _ahead;

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    /// <summary>The newest record of each id, as the real hub keeps them.</summary>
    private sealed class Hub
    {
        private readonly Dictionary<(string, string), (long Revision, SharedRecord Record)> _records = [];
        private long _revision;

        /// <summary>Its library is started again: library.json was lost.</summary>
        public void Reset()
        {
            _records.Clear();
            _revision = 0;
            if (Id is not null) Id += "'";
        }

        /// <summary>Null: a hub from before.</summary>
        public string? Id { get; set; } = "library";

        public int Count(string collection) => _records.Keys.Count(k => k.Item1 == collection);

        public void Put(string device, IEnumerable<SharedRecord> records)
        {
            foreach (var r in records)
            {
                if (_records.TryGetValue((r.Collection, r.Id), out var old) && old.Record.UpdatedAt >= r.UpdatedAt) continue;
                if (r.Data is { } data) Assert.True(SharedRecords.Text(data).Length <= SharedRecords.MaxDataLength);
                _records[(r.Collection, r.Id)] = (++_revision, r with { Data = r.Data is { } d ? JsonNode.Parse(SharedRecords.Text(d)) : null, DeviceId = device });
            }
        }

        public (long Revision, List<SharedRecord> Records) Since(long revision) =>
            (_revision, [.. _records.Values.Where(v => v.Revision > revision).OrderBy(v => v.Revision).Select(v => v.Record)]);
    }

    private sealed class Device(LibraryTwoDevicesTests test, string name)
    {
        public MixStore Mixes { get; private set; } = new(Path.Combine(test._folder, name, "mixes.json"), () => test._now);
        public PlayLog Plays { get; private set; } = new(Path.Combine(test._folder, name, "play-log.json"), clock: () => test._now);
        public LibrarySync Sync { get; private set; } = null!;
        private string StatePath => Path.Combine(test._folder, name, "library.json");

        public Device Start()
        {
            Directory.CreateDirectory(Path.Combine(test._folder, name));
            Mixes = new(Path.Combine(test._folder, name, "mixes.json"), () => test._now);
            Plays = new(Path.Combine(test._folder, name, "play-log.json"), clock: () => test._now);
            Sync = new(Mixes, Plays, StatePath, deviceId: name);
            return this;
        }

        /// <summary>Gets what's new and sends what the hub lacks, like HubService.</summary>
        public Device Meet()
        {
            var since = Sync.Revision;
            var (revision, records) = test._hub.Since(since);
            if (revision < since) (revision, records) = test._hub.Since(0);
            if (Sync.Answered(since, revision, test._hub.Id))
            {
                (revision, records) = test._hub.Since(0);
                Assert.False(Sync.Answered(0, revision, test._hub.Id));
            }
            Sync.Apply(records);
            if (Sync.NeedsEverything)
            {
                (revision, records) = test._hub.Since(0);
                Sync.Apply(records);
            }
            Assert.Equal(0, Sync.GiveUpOnParts());
            Sync.SetRevision(revision);
            Sync.CaughtUp();
            foreach (var batch in Sync.PendingMixes(out _, test.HubNow).Concat(Sync.PendingPlays()))
            {
                test._hub.Put(name, batch);
                Sync.Sent(batch);
            }
            return this;
        }

        public string Songs(Guid id) => string.Join(" ", Mixes.Get(id)!.Tracks.Select(t => t.ProviderID));
    }

    private Device Open(string name) => new Device(this, name).Start();

    private void Later(int seconds = 60) => _now = _now.AddSeconds(seconds);

    private static List<Track> List(string ids) => [.. ids.Split(' ').Select(Song)];

    [Fact]
    public void SongsAddedOnBothDevicesAreAllThere()
    {
        var a = Open("a");
        var b = Open("b");
        var id = a.Mixes.Create("Road", List("1 2 3")).Id;
        a.Meet();
        b.Meet();
        Later();
        a.Mixes.Add([Song("x")], id);
        Later();
        b.Mixes.Add([Song("y")], id);
        b.Mixes.Rename(id, "Road Trip");
        a = a.Start().Meet();    // the last common version survives a restart
        Later();
        b.Meet();
        Assert.Equal("1 2 3 x y", b.Songs(id));
        a.Meet();
        Assert.Equal("1 2 3 x y", a.Songs(id));
        Assert.Equal("Road Trip", a.Mixes.Get(id)!.Title);
        Assert.Empty(a.Sync.PendingMixes(out _));
        Assert.Empty(b.Meet().Sync.PendingMixes(out _));

        // What either had before is kept, and can come back on both.
        var earlier = Assert.Single(b.Mixes.Versions(id));
        Assert.Equal("1 2 3 y", string.Join(" ", earlier.Mix.Tracks.Select(t => t.ProviderID)));
        Later();
        b.Mixes.RestoreVersion(earlier);
        Assert.Equal("1 2 3 y", b.Songs(id));
        b.Meet();
        a.Meet();
        Assert.Equal("1 2 3 y", a.Songs(id));
        Assert.Contains(b.Mixes.Versions(id), v => v.Mix.Tracks.Count == 5);
    }

    [Fact]
    public void ADeletedPlaylistCanComeBackOnEveryDevice()
    {
        var a = Open("a");
        var b = Open("b");
        var id = a.Mixes.Create("Road", List("1 2 3")).Id;
        a.Meet();
        b.Meet();
        Later();
        a.Mixes.Delete(id);
        a.Meet();
        b.Meet();
        Assert.Empty(b.Mixes.All);
        // Deleted on the other device: in Recently Deleted here too, with its songs, also after a restart.
        b.Start();
        var entry = Assert.Single(b.Mixes.RecentlyDeleted);
        Assert.Equal(3, entry.Mix.Tracks.Count);
        Later(86_400);
        b.Mixes.RestoreDeleted(entry);
        Assert.Empty(b.Mixes.RecentlyDeleted);
        b.Meet();
        a.Meet();
        Assert.Equal("1 2 3", a.Songs(id));
        Assert.Empty(a.Mixes.RecentlyDeleted);

        b.Mixes.Delete(id);
        Later(31 * 86_400);
        Assert.Empty(b.Mixes.RecentlyDeleted);
        b.Mixes.Create("Other");
        b.Mixes.Delete(b.Mixes.All[0].Id);
        var changed = 0;
        b.Mixes.Changed += () => changed++;
        b.Mixes.DeleteForGood(b.Mixes.RecentlyDeleted);
        Assert.Empty(b.Mixes.RecentlyDeleted);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void ALargePlaylistReachesTheOtherDeviceInParts()
    {
        var a = Open("a");
        var b = Open("b");
        var id = a.Mixes.Create("Everything", T.MakeTracks(9000, "s")).Id;
        a.Plays.Record(new PlayedTrack(Song("p"), _now));
        a.Meet();
        b.Meet();
        Assert.Equal(9000, b.Mixes.Get(id)!.Tracks.Count);
        Assert.Single(b.Plays.Plays);
        Later();
        b.Mixes.Add([Song("new")], id);
        b.Meet();
        a.Meet();
        Assert.Equal(9001, a.Mixes.Get(id)!.Tracks.Count);
        Assert.Empty(a.Sync.PendingMixes(out _));

        // Parts seen before a restart, the playlist itself only after it: everything is fetched once more.
        var c = Open("c");
        var (_, records) = _hub.Since(0);
        c.Sync.Apply(records.Where(r => r.Collection == MixRecords.PartCollection));
        c.Sync.SetRevision(1);
        c.Start().Sync.Apply(records.Where(r => r.Collection != MixRecords.PartCollection));
        Assert.True(c.Sync.NeedsEverything);
        c.Sync.Apply(records);
        Assert.False(c.Sync.NeedsEverything);
        Assert.Equal(9001, c.Mixes.Get(id)!.Tracks.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHubThatStartedAgainGetsEverythingOnceMore(bool tellsItsId)
    {
        if (!tellsItsId) _hub.Id = null;
        var a = Open("a");
        var b = Open("b");
        var road = a.Mixes.Create("Road", List("1 2 3")).Id;
        var gone = a.Mixes.Create("Gone", List("9")).Id;
        var large = a.Mixes.Create("Everything", T.MakeTracks(9000, "s")).Id;
        a.Plays.Record(new PlayedTrack(Song("p"), _now));
        a.Plays.Record(new PlayedTrack(Song("q"), _now.AddHours(1)));
        a.Meet();
        b.Meet();
        Later();
        a.Mixes.Delete(gone);
        a.Plays.Forget([new PlayedTrack(Song("q"), _now.AddHours(1).AddSeconds(-60))]);
        a.Meet();
        Assert.Empty(a.Sync.PendingMixes(out _).Concat(a.Sync.PendingPlays()));
        var (plays, parts) = (_hub.Count("play"), _hub.Count(MixRecords.PartCollection));

        _hub.Reset();
        Later();
        // Both changed the playlist in the meantime: still merged, whatever the hub lost.
        a.Mixes.Add([Song("x")], road);
        Later();
        b.Mixes.Add([Song("y")], road);
        // Songless was closed between the catch-up and sending: the next start finds out again.
        var (since, all) = (a.Sync.Revision, _hub.Since(0));
        a.Sync.Answered(since, all.Revision, _hub.Id);
        a.Sync.SetRevision(all.Revision);
        a = a.Start();
        // A hub that doesn't tell its library's id has to be met before its revisions pass the old ones.
        if (!tellsItsId) b.Sync.SetRevision(b.Sync.Revision + 100);
        a.Meet();
        Assert.Equal(3, _hub.Count("mix"));
        Assert.Equal((plays, parts), (_hub.Count("play"), _hub.Count(MixRecords.PartCollection)));
        b.Meet();
        a.Meet();
        Assert.Equal("1 2 3 x y", a.Songs(road));
        Assert.Equal("1 2 3 x y", b.Songs(road));
        Assert.Null(b.Mixes.Get(gone));
        Assert.Single(b.Plays.Plays);
        Assert.Equal(9000, Open("c").Meet().Mixes.Get(large)!.Tracks.Count);
        Assert.Empty(a.Meet().Sync.PendingMixes(out _).Concat(a.Sync.PendingPlays()));
        Assert.Empty(b.Meet().Sync.PendingMixes(out _).Concat(b.Sync.PendingPlays()));
    }

    [Fact]
    public void ANewLibraryIsReadFromItsStartEvenWhenTheConnectionEndsFirst()
    {
        var a = Open("a");
        var b = Open("b");
        a.Mixes.Create("Before", List("1"));
        a.Meet();
        b.Meet();
        _hub.Reset();
        Later();
        var road = a.Mixes.Create("Road", List("2")).Id;
        a.Meet();
        // The hub says it is another library, further than the old one was; then the connection ends.
        Assert.True(b.Sync.Answered(b.Sync.Revision, _hub.Since(0).Revision, _hub.Id));
        b.Meet();
        Assert.Equal("2", b.Songs(road));
        // Closed instead: the state file still has the old library's place.
        var c = Open("c").Meet();
        _hub.Reset();
        a.Meet();
        Later();
        a.Mixes.Add([Song("3")], road);
        a.Meet();
        c.Sync.Answered(c.Sync.Revision, _hub.Since(0).Revision, _hub.Id);
        Assert.Equal("2 3", c.Start().Meet().Songs(road));
    }

    /// <summary>A change as an app from before parts sends it: without <c>base</c>, from the copy it has.</summary>
    private void PutFromOldApp(Mix mix) => _hub.Put("old", [SharedRecords.ForMix(mix)]);

    [Fact]
    public void AnAppFromBeforePartsDoesNotCutALargePlaylistShort()
    {
        var a = Open("a");
        var b = Open("b");
        var id = a.Mixes.Create("Everything", T.MakeTracks(900, "s")).Id;
        a.Meet();
        b.Meet();
        var onOldApp = a.Mixes.Get(id)!;
        Later();
        a.Mixes.Add(T.MakeTracks(9000, "s").Skip(900), id);
        a.Meet();
        b.Meet();
        Later();
        // It still has 900 songs and adds one.
        PutFromOldApp(onOldApp with { Tracks = [.. onOldApp.Tracks, Song("new")], Updated = _now });
        b.Start().Meet();
        a.Meet();
        b.Meet();
        foreach (var device in new[] { a, b })
        {
            Assert.Equal(9001, device.Mixes.Get(id)!.Tracks.Count);
            Assert.Empty(device.Sync.PendingMixes(out _));
        }
    }

    [Fact]
    public void AnAppFromBeforePartsDoesNotTakeTheCoverAway()
    {
        var a = Open("a");
        var b = Open("b");
        // Songs and cover fit only apart.
        var id = a.Mixes.Create("Photo", T.MakeTracks(1200, "s")).Id;
        var cover = new byte[300_000];
        Random.Shared.NextBytes(cover);
        a.Mixes.Edit(id, "Photo", "", cover);
        a.Meet();
        b.Meet();
        Assert.Equal(cover, b.Mixes.Get(id)!.Cover);
        Later();
        var without = a.Mixes.Get(id)! with { Cover = null, Updated = _now };
        PutFromOldApp(without with { Tracks = [.. without.Tracks, Song("new")] });
        a.Meet();
        b.Meet();
        var c = Open("c").Meet();
        foreach (var device in new[] { a, b, c })
        {
            Assert.Equal(1201, device.Mixes.Get(id)!.Tracks.Count);
            Assert.Equal(cover, device.Mixes.Get(id)!.Cover);
        }
    }

    [Fact]
    public void AClockDaysAheadDoesNotWinOverLaterChanges()
    {
        var a = Open("a");
        var b = Open("b");
        var id = a.Mixes.Create("Road", List("1 2")).Id;
        a.Meet();
        b.Meet();
        Later();
        // This device's clock is five days ahead while it changes the playlist.
        _ahead = 5 * 86_400;
        Later(_ahead);
        a.Mixes.Add([Song("3")], id);
        a.Meet();
        Later(-_ahead);
        _ahead = 0;
        Assert.Equal(_now, a.Mixes.Get(id)!.Updated);
        Assert.Empty(a.Sync.PendingMixes(out _));
        b.Meet();
        Later();
        b.Mixes.Add([Song("4")], id);
        Assert.Equal(_now, b.Mixes.Get(id)!.Updated);
        b.Meet();
        a.Meet();
        Assert.Equal("1 2 3 4", a.Songs(id));
    }

    [Fact]
    public void ARestoredBackupReachesTheOtherDevices()
    {
        var a = Open("a");
        var b = Open("b");
        var id = a.Mixes.Create("Road", List("1 2 3")).Id;
        var gone = a.Mixes.Create("Gone", List("4")).Id;
        var backup = a.Mixes.All.ToList();
        Later();
        a.Mixes.Remove(Song("1"), id);
        a.Mixes.Remove(Song("2"), id);
        a.Mixes.Delete(gone);
        a.Meet();
        b.Meet();
        Assert.Equal("3", b.Songs(id));
        Later();
        a.Mixes.Restore(backup);
        a.Meet();
        a.Meet();
        b.Meet();
        Assert.Equal("1 2 3", a.Songs(id));
        Assert.Equal("1 2 3", b.Songs(id));
        Assert.Equal("4", b.Songs(gone));
        Assert.Equal("3", string.Join(" ", Assert.Single(a.Mixes.Versions(id)).Mix.Tracks.Select(t => t.ProviderID)));
        // The same backup again changes nothing.
        var before = a.Mixes.Get(id)!.Updated;
        Later();
        a.Mixes.Restore(a.Mixes.All.ToList());
        Assert.Equal(before, a.Mixes.Get(id)!.Updated);
    }

    [Fact]
    public void PlaysTakenOutAreGoneEverywhereAndComeBackWithUndo()
    {
        var a = Open("a");
        var b = Open("b");
        foreach (var song in new[] { "1", "2", "3" })
        {
            a.Plays.Record(new PlayedTrack(Song(song), _now));
            Later(300);
        }
        a.Meet();
        b.Meet();
        Assert.Equal(3, b.Plays.Plays.Count);

        // One removed, then put back (Undo).
        var all = a.Plays.Plays.ToList();
        a.Plays.Forget([new PlayedTrack(all[1].Track, all[1].At)]);
        a.Meet();
        b.Meet();
        Assert.Equal(["1", "3"], b.Plays.Plays.Select(p => p.Track.ProviderID));
        b.Meet();
        a.Plays.Restore(all);
        a.Meet();
        b.Meet();
        Assert.Equal(["1", "2", "3"], b.Plays.Plays.Select(p => p.Track.ProviderID));

        // History and Statistics: everything up to now, also on a device that was away, and it stays away.
        var c = Open("c").Meet();
        Later();
        b.Plays.ForgetAll();
        b.Start().Meet();
        a.Meet();
        c.Meet();
        Assert.Empty(a.Plays.Plays);
        Assert.Empty(c.Plays.Plays);
        b.Start().Meet();
        Assert.Empty(b.Plays.Plays);
        Assert.Empty(b.Sync.PendingPlays());
        Later();
        c.Plays.Record(new PlayedTrack(Song("4"), _now));
        c.Meet();
        a.Meet();
        Assert.Equal("4", Assert.Single(a.Plays.Plays).Track.ProviderID);
    }
}
