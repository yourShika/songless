using System.Text.Json;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using Songless.Hub;
using Songless.Hub.Client;
using Songless.Hub.Protocol;
using static OpenMusic.Core.Tests.MixMergeTests;

namespace OpenMusic.Core.Tests;

/// <summary>A hub's backup as an undo (hub/PROTOCOL.md 7a): what somebody did to the library since is undone on the listener's
/// devices too, although they took it. And a hub that is killed: what it confirmed isn't undone. The hub, its client, its backup
/// and the restore are the real ones, over loopback.</summary>
public sealed class LibraryRestoreTests : IAsyncLifetime
{
    private const long Year3000 = 32_503_680_000;
    private const string From = "youtubeMusic:1", Into = "youtubeMusic:2";
    private static readonly TransitionChoice Echo = new() { Style = TransitionStyle.Echo, Beats = 4, OutShift = -2 };
    private static readonly TransitionChoice Cut = new() { Style = TransitionStyle.Cut, Beats = 8 };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"restore-{Guid.NewGuid():N}");
    /// <summary>Unix seconds, for the hub and every device whose clock is right.</summary>
    private long _now = 1_765_000_000;
    private SonglessHub _hub = null!;

    private string Data => Path.Combine(_folder, "hub");
    private string Backups => Path.Combine(_folder, "backups");

    public async Task InitializeAsync() => _hub = await StartHubAsync();

    public async Task DisposeAsync()
    {
        await _hub.DisposeAsync();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private sealed class HubTime(LibraryRestoreTests test) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => At(Volatile.Read(ref test._now));
    }

    private Task<SonglessHub> StartHubAsync() => SonglessHub.StartAsync(new HubOptions
    {
        DataDirectory = Data, BackupDirectory = Backups, Port = 0, BindAddress = "127.0.0.1", Mdns = false, Party = false, PairingCodeWhenEmpty = false,
        TimeProvider = new HubTime(this),
    });

    private void Later(int seconds = 60) => Volatile.Write(ref _now, _now + seconds);

    /// <summary>A device with its stores, put together and synced as HubService does it.</summary>
    private sealed class Device(LibraryRestoreTests test, string name)
    {
        private readonly TransitionSyncState _transitions = new();
        private HubCredentials _credentials = null!;
        private LibrarySync _sync = null!;
        /// <summary>What its clock says instead of the right time.</summary>
        public long? Clock { get; set; }
        public MixStore Mixes { get; private set; } = null!;
        public PlayLog Plays { get; private set; } = null!;
        public FlowSettings Flow { get; } = new();
        public string Id => _credentials.DeviceId;
        public long Revision => _sync.Revision;

        private DateTimeOffset Now() => At(Clock ?? test._now);
        private string Place(string file) => Path.Combine(test._folder, name, file);

        public async Task<Device> JoinAsync()
        {
            _credentials = await HubPairing.PairAsync(test._hub.LocalUrl, test._hub.CreatePairingCode().Code, new DeviceInfo { Name = name, Kind = DeviceKinds.Pc });
            return Start();
        }

        /// <summary>The app starts (again).</summary>
        public Device Start()
        {
            Directory.CreateDirectory(Path.Combine(test._folder, name));
            Mixes = new(Place("mixes.json"), Now);
            Plays = new(Place("play-log.json"), clock: Now);
            var ledger = new TransitionLedger(_transitions, () => Now().ToUnixTimeMilliseconds());
            ledger.Observe(Flow);
            Flow.Changed = () => ledger.Observe(Flow);
            _sync = new(Mixes, Plays, Place("library.json"), transitions: ledger, flow: Flow, deviceId: _credentials.DeviceId);
            return this;
        }

        /// <summary>Connects, gets what's new and sends what the hub lacks. Returns how many records it sent.</summary>
        /// <param name="corrects">False: it sends its playlists with whatever date its clock gave them, as no app of ours does.</param>
        public async Task<int> MeetAsync(bool corrects = true)
        {
            await using var client = new HubClient(_credentials with { HubUrl = test._hub.LocalUrl });
            client.Start();
            await client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var since = _sync.Revision;
            var everything = false;
            while (true)
            {
                var page = await client.LibrarySyncAsync(since);
                if (_sync.Answered(since, page.Revision, page.Library))
                {
                    since = 0;
                    continue;
                }
                _sync.Apply(page.Records.Select(r => new SharedRecord(r.Collection, r.Id, r.UpdatedAt, r.Deleted,
                    r.Data is { } data ? JsonNode.Parse(data.GetRawText()) : null, r.DeviceId)));
                since = page.Revision;
                if (!everything || !page.More) _sync.SetRevision(since);
                if (page.More) continue;
                if (!_sync.NeedsEverything || everything) break;
                everything = true;
                since = 0;
            }
            _sync.CaughtUp();
            Assert.Equal(0, _sync.GiveUpOnParts());

            var sent = 0;
            foreach (var batch in _sync.PendingMixes(out _, corrects ? client.ServerNow / 1000 : null).Concat(_sync.PendingPlays()).Concat(_sync.PendingTransitions()))
            {
                await client.LibraryPutAsync([.. batch.Select(r => new LibraryRecord
                {
                    Collection = r.Collection, Id = r.Id, UpdatedAt = r.UpdatedAt, Deleted = r.Deleted,
                    Data = r.Data is { } data ? JsonElement.Parse(SharedRecords.Text(data)) : null,
                })]);
                _sync.Sent(batch);
                sent += batch.Count;
            }
            return sent;
        }

        public IEnumerable<string> Songs(Guid id) => Mixes.Get(id)!.Tracks.Select(t => t.ProviderID);
        /// <summary>All it has, to compare devices.</summary>
        public string Has => string.Join('\n', Mixes.All.Select(m => $"{m.Title}: {string.Join(',', m.Tracks.Select(t => t.ProviderID))}")
            .Concat(Plays.Plays.Select(p => $"{p.Track.Id}@{p.Second}")).Append($"{Flow.TransitionBetween(From, Into)}").Order(StringComparer.Ordinal));
        public IEnumerable<string> Titles => Mixes.All.Select(m => m.Title).Order(StringComparer.Ordinal);
    }

    /// <summary>What <c>songless-hub restore</c> does while the hub is stopped.</summary>
    private async Task RestoreAsync(string backup)
    {
        await _hub.DisposeAsync();
        Assert.False(HubRestore.Run(Data, backup, all: false, new HubTime(this)).Everything);
        _hub = await StartHubAsync();
    }

    /// <summary>The hub is stopped and starts again: all it has is in library.json then.</summary>
    private async Task RestartAsync()
    {
        await _hub.DisposeAsync();
        Later(3600);
        _hub = await StartHubAsync();
    }

    /// <summary>The hub is killed and starts again: with what is on the disk at this moment.</summary>
    /// <param name="logGone">Its log couldn't be written (a full disk).</param>
    private async Task KillAsync(bool logGone)
    {
        var files = new[] { "hub.json", "hub.secret", "library.json", "library.log" }.Select(f => Path.Combine(Data, f)).Where(File.Exists).ToDictionary(f => f, File.ReadAllBytes);
        if (logGone) files[Path.Combine(Data, "library.log")] = [];
        await _hub.DisposeAsync();
        Directory.Delete(Data, recursive: true);
        Directory.CreateDirectory(Data);
        foreach (var (file, bytes) in files) File.WriteAllBytes(file, bytes);
        _hub = await StartHubAsync();
    }

    /// <summary>Only one device was there when the hub was killed. It counts everything as sent.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatAKilledHubConfirmedIsntLost(bool logGone)
    {
        var a = await new Device(this, "a").JoinAsync();
        a.Mixes.Create("Before", [Song("0")]);
        await a.MeetAsync();
        await RestartAsync();
        a.Mixes.Create("Sent", [Song("1")]);
        a.Plays.Record(new PlayedTrack(Song("2"), At(_now)));
        a.Flow.SetTransition(Echo, From, Into);
        Assert.Equal(3, await a.MeetAsync());

        await KillAsync(logGone);
        // Nobody notices, or this device sends it once more.
        Assert.Equal(logGone ? 3 : 0, await a.MeetAsync());
        Assert.Equal(0, await a.MeetAsync());
        var b = await new Device(this, "b").JoinAsync();
        await b.MeetAsync();
        Assert.Equal(["Before", "Sent"], b.Titles);
        Assert.Single(b.Plays.Plays);
        Assert.Equal(Echo, b.Flow.TransitionBetween(From, Into));
    }

    /// <summary>One that was away comes back first, with changes of its own: they get numbers the others haven't seen, and what had been
    /// deleted doesn't come back with it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeviceThatComesBackFirstToAKilledHubTakesNothingAway(bool logGone)
    {
        var (a, b, c) = (await new Device(this, "a").JoinAsync(), await new Device(this, "b").JoinAsync(), await new Device(this, "c").JoinAsync());
        a.Mixes.Create("Stays", [Song("1")]);
        var goes = a.Mixes.Create("Goes", [Song("2")]).Id;
        foreach (var n in new[] { 3, 4 }) a.Plays.Record(new PlayedTrack(Song($"{n}"), At(_now + 100 * n)));
        a.Flow.SetTransition(Echo, From, Into);
        await a.MeetAsync();
        await b.MeetAsync();
        await c.MeetAsync();
        Assert.Equal(a.Has, c.Has);
        await RestartAsync();

        a.Mixes.Create("New", [Song("5")]);
        a.Mixes.Delete(goes);
        a.Plays.Forget(a.Plays.Plays.Where(p => p.Track.ProviderID == "3").Select(p => new PlayedTrack(p.Track, p.At)));
        a.Flow.SetTransition(null, From, Into);
        Assert.Equal(4, await a.MeetAsync());
        await b.MeetAsync();
        Assert.Equal(a.Has, b.Has);

        await KillAsync(logGone);
        c.Mixes.Create("From C", [Song("6")]);
        foreach (var n in Enumerable.Range(1, 6)) c.Plays.Record(new PlayedTrack(Song("7"), At(_now - 200 * n)));
        await c.MeetAsync();
        foreach (var device in new[] { b, a, c, b }) await device.MeetAsync();
        foreach (var device in new[] { a, b, c })
        {
            Assert.Equal(["From C", "New", "Stays"], device.Titles);
            Assert.Equal(["4", "7", "7", "7", "7", "7", "7"], device.Plays.Plays.Select(p => p.Track.ProviderID).Order(StringComparer.Ordinal));
            Assert.Null(device.Flow.TransitionBetween(From, Into));
            Assert.Equal(0, await device.MeetAsync());
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ABackupOfTheHubUndoesWhatAThirdDeviceDid(bool deletes, bool inTheYear3000)
    {
        var (a, b, c) = (await new Device(this, "a").JoinAsync(), await new Device(this, "b").JoinAsync(), await new Device(this, "c").JoinAsync());
        var road = a.Mixes.Create("Road", [Song("1"), Song("2"), Song("3")]).Id;
        var everything = a.Mixes.Create("Everything", T.MakeTracks(9000, "s")).Id;
        var cover = new byte[300_000];
        new Random(1).NextBytes(cover);
        a.Mixes.Edit(everything, "Everything", "", cover);
        a.Flow.SetTransition(Echo, From, Into);
        // Its songs in more than one part, and the cover.
        Assert.InRange(await a.MeetAsync(), 6, 20);
        await b.MeetAsync();
        await c.MeetAsync();
        var songs = a.Songs(everything).ToList();

        void IsAsBefore(Device device)
        {
            Assert.Equal(["1", "2", "3"], device.Songs(road));
            Assert.Equal(songs, device.Songs(everything));
            Assert.Equal(cover, device.Mixes.Get(everything)!.Cover);
            Assert.Equal(Echo, device.Flow.TransitionBetween(From, Into));
        }
        IsAsBefore(b);
        IsAsBefore(c);
        _hub.BackUpIfDue();
        var backup = Assert.Single(Directory.EnumerateFiles(Backups));

        Later(3600);
        if (inTheYear3000) c.Clock = Year3000;
        if (deletes)
        {
            c.Mixes.Delete(road);
            c.Mixes.Delete(everything);
            c.Flow.SetTransition(null, From, Into);
        }
        else
        {
            // The small one becomes large, the large one shorter.
            c.Mixes.SetTracks(road, T.MakeTracks(4000, "theirs"));
            c.Mixes.Rename(road, "Theirs");
            c.Mixes.SetTracks(everything, c.Mixes.Get(everything)!.Tracks.Take(8000));
            c.Flow.SetTransition(Cut, From, Into);
        }
        await c.MeetAsync(corrects: false);
        a.Mixes.Create("New", [Song("4")]);
        foreach (var device in new[] { a, b, a })
        {
            await device.MeetAsync();
            if (deletes)
            {
                Assert.DoesNotContain(device.Mixes.All, m => m.Id == road || m.Id == everything);
                Assert.Null(device.Flow.TransitionBetween(From, Into));
            }
            else
            {
                Assert.Equal("Theirs", device.Mixes.Get(road)!.Title);
                Assert.Equal(c.Songs(road), device.Songs(road));
                Assert.Equal(songs.Take(8000), device.Songs(everything));
                Assert.Equal(Cut, device.Flow.TransitionBetween(From, Into));
            }
        }

        Assert.True(_hub.RemoveDevice(c.Id));
        await RestoreAsync(backup);
        // One of them is busy before the other is back: the numbers of the restored library have grown past the ones that one saw.
        foreach (var song in Enumerable.Range(0, 60))
        {
            Later(1);
            a.Plays.Record(new PlayedTrack(Song($"p{song}"), At(_now)));
        }
        await a.MeetAsync();
        await a.MeetAsync();
        Assert.True(a.Revision > b.Revision);
        await b.MeetAsync();
        for (var round = 0; round < 3; round++)
        {
            foreach (var device in new[] { a, b })
            {
                IsAsBefore(device);
                // What came since the backup stays.
                Assert.Equal(["Everything", "New", "Road"], device.Titles);
                Assert.Equal(60, device.Plays.Plays.Count);
            }
            Later();
            Assert.Equal((0, 0), (await a.MeetAsync(), await b.MeetAsync()));
            a.Start();
            b.Start();
        }

        // And it can be changed again, in both directions.
        b.Mixes.Add([Song("5")], road);
        b.Flow.SetTransition(null, From, Into);
        await b.MeetAsync();
        await a.MeetAsync();
        Assert.Equal(["1", "2", "3", "5"], a.Songs(road));
        Assert.Null(a.Flow.TransitionBetween(From, Into));
        Later();
        a.Mixes.Delete(everything);
        await a.MeetAsync();
        await b.MeetAsync();
        Assert.Equal(["New", "Road"], b.Titles);
    }
}
