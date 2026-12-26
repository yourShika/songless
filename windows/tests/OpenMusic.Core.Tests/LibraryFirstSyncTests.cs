using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using static OpenMusic.Core.Tests.MixMergeTests;

namespace OpenMusic.Core.Tests;

/// <summary>The first sync with a hub this device never met (a Songless Server after the hub at home): it gets everything it
/// doesn't have, also what another hub got before, and only once. The hub is the real <see cref="LibraryStore"/>.</summary>
public sealed class LibraryFirstSyncTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"first-sync-{Guid.NewGuid():N}");
    private DateTimeOffset _now = At(1_765_000_000);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private void Later(int seconds = 60) => _now = _now.AddSeconds(seconds);

    /// <summary>One library, as a hub serves it.</summary>
    /// <param name="namesItself">False: a hub from before, whose library has no id.</param>
    private sealed class Hub(LibraryFirstSyncTests test, string name, bool namesItself = true)
    {
        private LibraryStore _store = LibraryStore.Open(Path.Combine(test._folder, name), test._now.ToUnixTimeMilliseconds());

        /// <summary>Records in one page.</summary>
        public int Limit { get; init; } = 500;
        /// <summary>What devices sent, in their order.</summary>
        public List<SharedRecord> Got { get; } = [];
        public string? Library => namesItself ? _store.Id : null;

        /// <summary>Its library was lost: a new one, with another id.</summary>
        public void StartAgain() => _store = LibraryStore.Open(Path.Combine(test._folder, name + "-again"), test._now.ToUnixTimeMilliseconds());

        public LibrarySyncResult Since(long since) => _store.Since(since, Limit);

        public void Put(string device, IReadOnlyList<SharedRecord> records)
        {
            Got.AddRange(records);
            _store.Apply(records.Select(r => new LibraryRecord
            {
                Collection = r.Collection,
                Id = r.Id,
                UpdatedAt = r.UpdatedAt,
                Deleted = r.Deleted,
                Data = r.Data is { } data ? JsonDocument.Parse(SharedRecords.Text(data)).RootElement : null,
            }), device, test._now.ToUnixTimeMilliseconds());
        }
    }

    /// <summary>A device: one library, and one sync state per hub, as HubService keeps them.</summary>
    /// <param name="before">The same device in the run of the app before.</param>
    /// <param name="saveDelay">How long the app waits before it writes the play log.</param>
    private sealed class Device(LibraryFirstSyncTests test, string name, Device? before = null, TimeSpan saveDelay = default)
    {
        private readonly Dictionary<Hub, string> _states = before?._states ?? [];
        private string Place(string file) => Path.Combine(test._folder, name, file);
        public MixStore Mixes { get; } = new(Path.Combine(test._folder, name, "mixes.json"), () => test._now);
        public PlayLog Plays { get; } = new(Path.Combine(test._folder, name, "play-log.json"), saveDelay, clock: () => test._now);

        public LibrarySync Sync(Hub hub)
        {
            Directory.CreateDirectory(Path.Combine(test._folder, name));
            if (!_states.TryGetValue(hub, out var state)) _states[hub] = state = $"library-{_states.Count}.json";
            return new LibrarySync(Mixes, Plays, Place(state), deviceId: name);
        }

        /// <summary>The catch-up, page by page. Null <paramref name="pages"/>: all of it.</summary>
        public void Read(LibrarySync sync, Hub hub, int? pages = null)
        {
            var since = sync.Revision;
            for (var page = 0; page != pages; page++)
            {
                var result = hub.Since(since);
                if (sync.Answered(since, result.Revision, hub.Library))
                {
                    since = 0;
                    continue;
                }
                sync.Apply(result.Records.Select(r => new SharedRecord(r.Collection, r.Id, r.UpdatedAt, r.Deleted,
                    r.Data is { } data ? JsonNode.Parse(data.GetRawText()) : null, r.DeviceId)));
                since = result.Revision;
                if (result.More) continue;
                sync.SetRevision(since);
                sync.CaughtUp();
                return;
            }
        }

        /// <summary>Connects, gets what's new and sends what the hub lacks. Returns what it sent.</summary>
        public List<SharedRecord> Meet(Hub hub)
        {
            var sync = Sync(hub);
            Read(sync, hub);
            var sent = new List<SharedRecord>();
            foreach (var batch in sync.PendingMixes(out _).Concat(sync.PendingPlays()))
            {
                hub.Put(name, batch);
                sync.Sent(batch);
                sent.AddRange(batch);
            }
            sync.Close();
            return sent;
        }

        public void Listen(string song)
        {
            test.Later(200);
            Plays.Record(new PlayedTrack(Song(song), test._now));
        }

        public PlayLog.Play Play(string song) => Plays.Plays.Single(p => p.Track.ProviderID == song);

        public string Heard => string.Join(" ", Plays.Plays.Select(p => p.Track.ProviderID).Order(StringComparer.Ordinal));
        public string Playlists => string.Join(", ", Mixes.All.Select(m => $"{m.Title}: {string.Join(" ", m.Tracks.Select(t => t.ProviderID))}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AHubNeverMetGetsWhatAnotherOneHas()
    {
        var home = new Hub(this, "home");
        var server = new Hub(this, "server");
        var a = new Device(this, "a");
        a.Listen("old");
        a.Plays.ForgetAll();
        foreach (var song in new[] { "1", "2", "3" }) a.Listen(song);
        Later();
        a.Plays.Forget([new PlayedTrack(Song("2"), a.Play("2").At)]);
        a.Mixes.Create("Road", [Song("1"), Song("3")]);
        a.Meet(home);
        Assert.Empty(a.Plays.Unsynced);
        Assert.Empty(a.Plays.Removals.Unsynced);
        Assert.Null(a.Plays.Removals.UnsyncedClear);

        var sent = a.Meet(server);
        Assert.Equal(2, sent.Count(r => r.Collection == SharedRecords.PlayCollection && !r.Deleted && r.Id != SharedRecords.PlaysClearedId));
        Assert.Single(sent, r => r.Collection == SharedRecords.PlayCollection && r.Deleted);
        Assert.Single(sent, r => r.Id == SharedRecords.PlaysClearedId);
        Assert.Single(sent, r => r.Collection == SharedRecords.MixCollection);

        // Not a second time, and the hub at home isn't asked to take anything again either.
        Assert.Empty(a.Meet(server));
        Assert.Empty(a.Meet(home));

        // Everything arrives at a device that only knows the server.
        var b = new Device(this, "b");
        b.Meet(server);
        Assert.Equal(("1 3", "Road: 1 3"), (b.Heard, b.Playlists));
        Assert.Equal(a.Plays.Removals.Cleared, b.Plays.Removals.Cleared);
    }

    [Fact]
    public void TwoLibrariesBecomeOne()
    {
        var (homeOfA, homeOfB, server) = (new Hub(this, "home-a"), new Hub(this, "home-b"), new Hub(this, "server"));
        var (a, b) = (new Device(this, "a"), new Device(this, "b"));
        a.Listen("both");
        b.Plays.Merge([new PlayedTrack(Song("both"), a.Plays.Plays[0].At)]);
        a.Listen("a1");
        b.Listen("b1");
        b.Listen("b2");
        a.Mixes.Create("Road", [Song("1"), Song("2")]);
        b.Mixes.Create("Home", [Song("3")]);
        a.Meet(homeOfA);
        b.Meet(homeOfB);

        a.Meet(server);
        var sent = b.Meet(server);
        Assert.DoesNotContain(sent, r => r.Id == b.Play("both").Id);    // it came from the server already
        a.Meet(server);
        Assert.Equal("a1 b1 b2 both", a.Heard);
        Assert.Equal(a.Heard, b.Heard);
        Assert.Equal("Home: 3, Road: 1 2", a.Playlists);
        Assert.Equal(a.Playlists, b.Playlists);
        Assert.Empty(a.Meet(server));
        Assert.Empty(b.Meet(server));
    }

    [Fact]
    public void WhatWasTakenOutHereGoesToAServerThatStillHasIt()
    {
        var (home, server) = (new Hub(this, "home"), new Hub(this, "server"));
        var (a, b) = (new Device(this, "a"), new Device(this, "b"));
        a.Listen("1");
        a.Listen("2");
        a.Listen("3");
        a.Meet(home);
        b.Meet(home);
        b.Meet(server);                        // the server has all three
        Later();
        a.Plays.Forget([new PlayedTrack(Song("2"), a.Play("2").At)]);
        a.Meet(home);                          // only the hub at home knows of the removal
        Assert.Contains(a.Meet(server), r => r.Deleted && r.Collection == SharedRecords.PlayCollection);
        Assert.Equal("1 3", a.Heard);
        b.Meet(server);
        Assert.Equal("1 3", b.Heard);
    }

    [Fact]
    public void AClearLaterThanTheServersGoesThereToo()
    {
        var (home, server) = (new Hub(this, "home"), new Hub(this, "server"));
        var (a, b) = (new Device(this, "a"), new Device(this, "b"));
        b.Listen("old");
        b.Plays.ForgetAll();
        b.Listen("1");
        b.Meet(server);                        // the server knows an earlier clear
        b.Meet(home);
        a.Meet(home);
        Assert.Equal("1", a.Heard);
        Later();
        a.Plays.ForgetAll();
        a.Meet(home);
        Assert.Contains(a.Meet(server), r => r.Id == SharedRecords.PlaysClearedId);
        b.Meet(server);
        Assert.Equal("", b.Heard);
    }

    [Fact]
    public void AFirstSyncThatBreaksOffBeginsAgain()
    {
        var (home, server) = (new Hub(this, "home"), new Hub(this, "server") { Limit = 2 });
        var (a, b) = (new Device(this, "a"), new Device(this, "b"));
        foreach (var song in new[] { "b1", "b2", "b3", "b4", "b5" }) b.Listen(song);
        b.Meet(server);
        a.Listen("a1");
        a.Meet(home);

        var sync = a.Sync(server);
        a.Read(sync, server, pages: 1);        // the connection ends after a page
        sync.Close();
        Assert.Empty(a.Plays.Unsynced);
        var sent = a.Meet(server);
        Assert.Equal(a.Play("a1").Id, Assert.Single(sent).Id);
        Assert.Equal("a1 b1 b2 b3 b4 b5", a.Heard);
    }

    [Fact]
    public void ClosedRightAfterTheFirstCatchUpTheHubStillGetsThePlays()
    {
        var (home, server) = (new Hub(this, "home"), new Hub(this, "server"));
        var a = new Device(this, "a");
        a.Listen("1");
        a.Listen("2");
        a.Meet(home);

        // As the app: the play log is written a moment later. It ends before that, and before anything was sent.
        var open = new Device(this, "a", a, TimeSpan.FromHours(1));
        var sync = open.Sync(server);
        open.Read(sync, server);
        Assert.Equal(2, open.Plays.Unsynced.Count);

        var next = new Device(this, "a", a);
        Assert.Equal(2, next.Plays.Unsynced.Count);
        Assert.Equal(2, next.Meet(server).Count);
    }

    [Fact]
    public void AHubWhoseLibraryHasNoIdIsReadInPagesToo()
    {
        var (home, server) = (new Hub(this, "home"), new Hub(this, "server", namesItself: false) { Limit = 2 });
        var (a, b) = (new Device(this, "a"), new Device(this, "b"));
        foreach (var song in new[] { "1", "2", "3", "4", "5" }) b.Listen(song);
        b.Meet(server);
        b.Meet(home);
        a.Meet(home);
        a.Listen("a1");
        a.Meet(home);
        Assert.Equal(a.Play("a1").Id, Assert.Single(a.Meet(server)).Id);
        Assert.Empty(a.Meet(server));
    }

    [Fact]
    public void ANewLibraryOnAKnownHubGetsEverythingAsBefore()
    {
        var server = new Hub(this, "server");
        var a = new Device(this, "a");
        a.Listen("1");
        a.Listen("2");
        a.Mixes.Create("Road", [Song("1")]);
        Assert.Equal(3, a.Meet(server).Count);
        server.StartAgain();
        Assert.Equal(3, a.Meet(server).Count);
        Assert.Empty(a.Meet(server));
    }

    [Fact]
    public void TheCasesAreTheIPhones()
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "server-sign-in.json")))!;
        var cases = fixture["firstSync"]!.AsArray();
        Assert.Equal(4, cases.Count);
        foreach (var it in cases)
            Assert.Equal((bool)it!["begins"]!, LibrarySync.IsFirst((long)it["revision"]!, (string?)it["library"]));
    }
}
