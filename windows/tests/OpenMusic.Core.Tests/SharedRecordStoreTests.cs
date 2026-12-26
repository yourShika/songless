using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenMusic.Core.Library;
using OpenMusic.Core.Threading;

namespace OpenMusic.Core.Tests;

/// <summary>Small records every device shares (<see cref="SharedRecordStore"/>): the cases in Tests/SonglessLogicTests/
/// Fixtures/shared-records.json, which the Swift twin runs too (Tests/SonglessHubKitTests/SharedRecordsTests.swift), and
/// what is Windows' own (files, events, speed).</summary>
public sealed partial class SharedRecordStoreTests : IDisposable
{
    internal sealed record TestRecord
    {
        public required string Name { get; init; }
        public double? Level { get; init; }
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(TestRecord))]
    private sealed partial class TestJson : JsonSerializerContext;

    private static readonly SharedSpec<TestRecord> Test = new("test", TestJson.Default.TestRecord, 3);
    private static readonly SharedSpec<TestRecord> Full = new("full", TestJson.Default.TestRecord, 2, WhenFull.Refuse);
    private static readonly SharedSpec<TestRecord> Auto = new("auto", TestJson.Default.TestRecord, 10, IsAutomatic: true);
    private static readonly SharedSpec[] Specs = [Test, Full, Auto];
    private const long StartTime = 1_773_518_400_000;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"shared-records-{Guid.NewGuid():N}");

    /// <summary>Every store of this test. Each reads its files in the background from its start on, also the collections a
    /// test never looks at.</summary>
    private readonly List<SharedRecordStore> _stores = [];

    private SharedRecordStore Opened(SharedRecordStore store)
    {
        _stores.Add(store);
        return store;
    }

    /// <summary>Windows doesn't delete a file that is still being read.</summary>
    private static void AwaitReading(SharedRecordStore store) => _ = store.Problems;

    public void Dispose()
    {
        foreach (var store in _stores) AwaitReading(store);
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // MARK: A hub and devices

    /// <summary>As the real hub keeps them (hub/src/Songless.Hub/Storage/LibraryStore.cs), two records a page.</summary>
    private sealed class Hub(string id)
    {
        private readonly Dictionary<(string, string), (long Revision, SharedRecord Record)> _records = [];
        private long _revision;

        public string Id => id;
        public int Fetches { get; private set; }

        /// <summary>What a device sends. A message that is too large ends the connection.</summary>
        public void Take(IReadOnlyList<SharedRecord> records)
        {
            var bytes = 60 + records.Sum(r => Encoding.UTF8.GetByteCount($$"""{"collection":"{{r.Collection}}","id":"{{r.Id}}","updatedAt":{{r.UpdatedAt}},"deleted":false,"data":{{(r.Data is { } data ? SharedRecords.Text(data) : "")}}},"""));
            if (bytes > 1024 * 1024) throw new IOException($"message too large: {bytes}");
            Put(records);
        }

        public void Put(IEnumerable<SharedRecord> records)
        {
            foreach (var r in records)
            {
                var key = (r.Collection, r.Id);
                if (_records.TryGetValue(key, out var old)
                    && !(r.UpdatedAt > old.Record.UpdatedAt || (r.UpdatedAt == old.Record.UpdatedAt && r.Deleted && !old.Record.Deleted))) continue;
                _records[key] = (++_revision, r with { Data = r.Data?.DeepClone() });
            }
        }

        public SharedPage Since(long asked)
        {
            Fetches++;
            var since = asked > _revision ? 0 : asked;
            var newer = _records.Values.Where(v => v.Revision > since).OrderBy(v => v.Revision).ToList();
            var page = newer.Take(2).ToList();
            return new SharedPage(page.Count > 0 ? page[^1].Revision : since, newer.Count > page.Count, [.. page.Select(v => v.Record)]);
        }

        public void Reset()
        {
            _records.Clear();
            _revision = 0;
        }

        public Dictionary<string, string> Live(string collection) => _records.Values.Where(v => v.Record.Collection == collection && !v.Record.Deleted)
            .ToDictionary(v => v.Record.Id, v => SharedLedger.Canonical(v.Record.Data) ?? v.Record.Data!.ToJsonString());
    }

    private sealed class World(string folder, Func<SharedRecordStore, SharedRecordStore> opened)
    {
        public SharedRecordStore Opened(SharedRecordStore store) => opened(store);
        private readonly Dictionary<string, Hub> _hubs = [];
        private readonly Dictionary<string, Device> _devices = [];
        public string Folder => folder;
        public long Now { get; set; } = StartTime;
        public Hub Hub { get; private set; } = null!;
        public bool HubHasLibrary { get; set; } = true;

        public World With(string hub)
        {
            Hub = _hubs.TryGetValue(hub, out var known) ? known : _hubs[hub] = new Hub(hub);
            return this;
        }

        public Device Device(string name) => _devices.TryGetValue(name, out var device) ? device : _devices[name] = new Device(name, this);
    }

    /// <summary>The device as it runs: the real <see cref="LibrarySync"/>, and what HubService does around it.</summary>
    private sealed class Device
    {
        private readonly string _name;
        private readonly World _world;
        private readonly Dictionary<string, LibrarySync> _syncs = [];
        public long Ahead { get; set; }
        public bool IsPrivate { get; set; }
        public bool Shares { get; set; } = true;
        public bool Knows { get; set; } = true;
        public SharedRecordStore Store { get; private set; } = null!;
        public Dictionary<string, IReadOnlyDictionary<string, string>> Saved { get; set; } = [];

        public Device(string name, World world)
        {
            _name = name;
            _world = world;
            Open();
        }

        public string Folder => Path.Combine(_world.Folder, _name);

        public void Open()
        {
            foreach (var sync in _syncs.Values) sync.Close();
            _syncs.Clear();
            Store = _world.Opened(new SharedRecordStore(Path.Combine(Folder, "shared"), Specs, () => _world.Now + Ahead, _ => TimeSpan.FromHours(1)) { IsPrivate = () => IsPrivate });
        }

        public void Restart()
        {
            Store.Flush();
            Open();
        }

        public SharedCollection<TestRecord> Collection(string name) => Store.Get(name switch { "full" => Full, "auto" => Auto, _ => Test });

        /// <summary>Returns how many records the hub took, and how often it was asked.</summary>
        /// <param name="breaksOffAfter">The connection ends when this many pages of the first reading came.</param>
        public async Task<(int Sent, int Fetched)> SyncAsync(int? breaksOffAfter = null)
        {
            if (!_world.HubHasLibrary || !Shares) return (0, 0);
            var hub = _world.Hub;
            var key = hub.Id + Knows;
            if (!_syncs.TryGetValue(key, out var sync))
            {
                Store.Flush(); // the state file is written when the records are
                foreach (var other in _syncs.Values) other.Close();
                _syncs.Clear();
                sync = _syncs[key] = new LibrarySync(new MixStore(null), new PlayLog(null), Path.Combine(Folder, $"hub-{hub.Id}.json"), deviceId: _name,
                    shared: Knows ? Store : null, hubId: Knows ? hub.Id : null);
            }
            var before = hub.Fetches;
            var behind = sync.AdoptShared();
            while (true)
            {
                var since = sync.Revision;
                var page = hub.Since(since);
                sync.Answered(since, page.Revision);
                sync.Apply(page.Records);
                sync.SetRevision(page.Revision);
                if (!page.More) break;
            }
            sync.CaughtUp();
            if (behind)
            {
                var left = breaksOffAfter ?? int.MaxValue;
                try
                {
                    await sync.ReadSharedAsync(since => left-- > 0 ? Task.FromResult(hub.Since(since)) : throw new IOException("disconnected"));
                }
                catch (IOException) when (breaksOffAfter is not null)
                {
                }
            }
            var sent = await sync.SendSharedAsync(() => _world.Now, records =>
            {
                hub.Take(records);
                return Task.FromResult(records);
            });
            return (sent, hub.Fetches - before);
        }
    }

    // MARK: A slow line

    [Fact]
    public async Task ASlowLineGetsSmallerPutsAndTheirSizeFollowsIt()
    {
        var store = Opened(new SharedRecordStore(null, [Auto], () => StartTime));
        store.Adopt("hub", seen: 0);
        for (var i = 0; i < 9; i++) store.Get(Auto).Set($"r{i}", new TestRecord { Name = new string('x', 4000) });
        var carries = new Queue<int>([10_000, 10_000, 100]);
        var puts = new List<int>();
        var sent = await store.SendAsync(() => StartTime, records =>
        {
            puts.Add(records.Count);
            return Task.FromResult(records);
        }, () => carries.TryDequeue(out var bytes) ? bytes : 700 * 1024);
        Assert.Equal(9, sent);
        Assert.Equal([2, 2, 1, 4], puts);
    }

    [Fact]
    public void PartsOfAPutAreMadeWhenTheirTurnComes()
    {
        SharedRecord Record(int n, int bytes) => new("play", $"r{n}", 1, Data: new JsonObject { ["a"] = new string('x', bytes) });
        List<IReadOnlyList<SharedRecord>> puts = [[.. Enumerable.Range(0, 7).Select(n => Record(n, n == 2 ? 50_000 : 1000))], [Record(7, 10)]];
        // Whole ones on a line that takes them, not even copied.
        Assert.Equal(puts, LibrarySync.Parts(puts, () => LibrarySync.BytesPerPut));

        var carries = 3000;
        var parts = new List<string[]>();
        foreach (var part in LibrarySync.Parts(puts, () => carries))
        {
            parts.Add([.. part.Select(r => r.Id)]);
            // The big one went alone; from then on the line is fast.
            if (part.Count == 1) carries = LibrarySync.BytesPerPut;
        }
        Assert.Equal<string[]>([["r0", "r1"], ["r2"], ["r3", "r4", "r5", "r6"], ["r7"]], parts);
    }

    // MARK: The shared cases

    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (var one in Fixture()) data.Add((string)one!["name"]!);
        return data;
    }

    private static JsonArray Fixture() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "shared-records.json")))!["cases"]!.AsArray();

    [Theory, MemberData(nameof(Cases))]
    public async Task TheSharedCasesComeOutAsOnTheIPhone(string name)
    {
        var steps = Fixture().Single(c => (string)c!["name"]! == name)!["steps"]!.AsArray();
        var world = new World(_folder, Opened).With("first");
        for (var i = 0; i < steps.Count; i++)
        {
            try
            {
                await RunAsync(steps[i]!.AsObject(), world);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"step {i + 1}, {steps[i]!.ToJsonString()[..Math.Min(200, steps[i]!.ToJsonString().Length)]}: {e.Message}", e);
            }
        }
    }

    private static string Text(Dictionary<string, string> records) =>
        string.Join("\n", records.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value}"));

    private static async Task RunAsync(JsonObject step, World world)
    {
        var collection = (string?)step["in"] ?? "test";
        if ((string?)step["expect"] is { } who)
        {
            var wanted = step["records"]!.AsObject().ToDictionary(p => p.Key, p => SharedLedger.Canonical(p.Value)!);
            var records = who == "hub" ? world.Hub.Live(collection)
                : world.Device(who).Collection(collection).Ledger.Records.ToDictionary(p => p.Key, p => p.Value.Json);
            Assert.Equal(Text(wanted), Text(records));
            if (who == "hub") return;
            var typed = world.Device(who).Collection(collection);
            var readable = step["readable"] is JsonArray some ? some.Select(id => (string)id!).ToHashSet() : [.. records.Keys];
            Assert.True(readable.SetEquals(typed.All.Keys));
            Assert.All(records.Keys, id => Assert.Equal(readable.Contains(id), typed.Get(id) is not null));
            Assert.Equal(records.Count, typed.Count);
            return;
        }
        if ((string?)step["on"] is not { } name)
        {
            switch ((string?)step["do"])
            {
                case "wait": world.Now += (long)step["ms"]!; break;
                case "hubReset": world.Hub.Reset(); break;
                case "hubLibrary": world.HubHasLibrary = (bool)step["is"]!; break;
                case "hub": world.With((string)step["hub"]!); break;
                case "hubPut":
                    world.Hub.Put([new SharedRecord(collection, (string)step["id"]!, (long?)step["exactly"] ?? StartTime + (long)step["at"]!, (bool?)step["deleted"] == true, step["data"]?.DeepClone())]);
                    break;
                default: throw new InvalidOperationException("unknown step");
            }
            return;
        }
        var device = world.Device(name);
        switch ((string?)step["do"])
        {
            case "set":
                var id = (string?)step["id"] ?? new string('i', (int)step["idLength"]!);
                var value = step["nameLength"] is { } length ? new TestRecord { Name = new string(((string?)step["letter"] ?? "n")[0], (int)length) }
                    : step["data"].Deserialize(TestJson.Default.TestRecord)!;
                var result = device.Collection(collection).Set(id, value, byHand: (bool?)step["byHand"] == true);
                if ((string?)step["gives"] is { } gives) Assert.Equal(gives, result.ToString().ToLowerInvariant());
                break;
            case "remove": Assert.True(device.Collection(collection).Remove((string)step["id"]!)); break;
            case "sync":
                var (sent, fetched) = await device.SyncAsync((int?)step["breaksOffAfter"]);
                if (step["sent"] is { } s) Assert.Equal((int)s, sent);
                if (step["fetched"] is { } f) Assert.Equal((int)f, fetched);
                break;
            case "restart": device.Restart(); break;
            case "crash": device.Open(); break;
            case "ahead": device.Ahead = (long)step["ms"]!; break;
            case "private": device.IsPrivate = (bool)step["is"]!; break;
            case "share": device.Shares = (bool)step["is"]!; break;
            case "knows": device.Knows = (bool)step["is"]!; break;
            case "backup": device.Saved = device.Store.Backup(); break;
            case "restore": Assert.Equal((int)step["changes"]!, device.Store.Restore(device.Saved)); break;
            case "damage":
                device.Store.Flush();
                AwaitReading(device.Store);
                File.WriteAllText(Path.Combine(device.Folder, "shared", "test.json"), "{ \"records\": ");
                File.Delete(Path.Combine(device.Folder, "shared", "test.json.bak"));
                device.Open();
                Assert.Single(device.Store.Problems);
                break;
            default: throw new InvalidOperationException("unknown step");
        }
    }

    // MARK: Events, saving

    /// <summary>Saved after an hour (only by Flush), unless the test runs as the UI thread does.</summary>
    private SharedRecordStore Store(bool saved = true, double delay = 3600, SharedSpec[]? specs = null) =>
        Opened(new(saved ? _folder : null, specs ?? Specs, () => StartTime, _ => TimeSpan.FromSeconds(delay)));

    private string FileOf(string collection) => Path.Combine(_folder, collection + ".json");

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public void AChangeIsToldOnceWithItsRecords()
    {
        var store = Store(saved: false);
        var test = store.Get(Test);
        var changes = new List<string>();
        var local = 0;
        test.Changed += c => changes.Add($"{string.Join(",", c.Ids.Order())} {c.IsRemote}");
        store.LocalChanged += () => local++;
        test.Set([KeyValuePair.Create("a", new TestRecord { Name = "a" }), KeyValuePair.Create("b", new TestRecord { Name = "b" })]);
        test.Set("a", new TestRecord { Name = "a" });
        test.Remove(["b", "gone"]);
        Assert.Equal(["a,b False", "b False"], changes);
        Assert.Equal(2, local);
        // From the hub: told, not sent on.
        store.Apply([new("test", "c", StartTime, Data: new JsonObject { ["name"] = "c" }), new("unknown", "c", StartTime, Data: new JsonObject())]);
        Assert.Equal("c True", changes[^1]);
        Assert.Equal(2, local);
        test.Remove("c");
        Assert.Equal(["a"], test.All.Keys);
        Assert.Equal(StartTime + 1, test.RemovedAt("c"));
    }

    [Fact]
    public void ChangesInARowAreWrittenTogetherAndOffTheMainThread() => MainThreadContext.Run(async () =>
    {
        var store = Store(delay: 0.1);
        var test = store.Get(Test);
        var saved = false;
        var thread = 0;
        for (var i = 0; i < 100; i++) test.Set("a", new TestRecord { Name = $"{i}" });
        store.WhenSaved(() => (saved, thread) = (true, Environment.CurrentManagedThreadId));
        Assert.False(File.Exists(FileOf("test")) || saved);
        await Until(() => saved);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        // One write: there was no earlier version to keep.
        Assert.True(File.Exists(FileOf("test")) && !File.Exists(FileOf("test") + ".bak"));
        var now = false;
        store.WhenSaved(() => now = true); // nothing to write: at once
        Assert.True(now);
        Assert.Equal("99", Store().Get(Test).Get("a")!.Name);
    });

    [Fact]
    public void WhatCouldntBeWrittenIsWrittenLater() => MainThreadContext.Run(async () =>
    {
        var store = Store(delay: 0.01);
        var test = store.Get(Test);
        var failures = 0;
        var saved = false;
        store.SaveError += _ => failures++;
        Directory.CreateDirectory(FileOf("test") + ".tmp"); // nothing can be written there
        test.Set("a", new TestRecord { Name = "x" });
        store.WhenSaved(() => saved = true);
        await Until(() => failures > 0);
        Assert.False(saved);
        Directory.Delete(FileOf("test") + ".tmp");
        test.Set("a", new TestRecord { Name = "y" });
        store.Flush(); // the app closes: doesn't wait for the next try
        Assert.True(saved);
        Assert.Equal("y", Store().Get(Test).Get("a")!.Name);
    });

    [Fact]
    public void AWriteThatFailsWhileTheAppClosesIsWrittenLater() => MainThreadContext.Run(async () =>
    {
        var store = Opened(new SharedRecordStore(_folder, Specs, () => StartTime, _ => TimeSpan.FromHours(1), TimeSpan.FromSeconds(0.05)));
        var saved = false;
        Directory.CreateDirectory(FileOf("test") + ".tmp"); // nothing can be written there
        store.Get(Test).Set("a", new TestRecord { Name = "x" });
        store.WhenSaved(() => saved = true);
        var write = store.SaveAsync();
        store.Flush(); // the write is still on its way, and fails
        Assert.False(saved);
        Directory.Delete(FileOf("test") + ".tmp");
        await Until(() => saved);
        await write;
        Assert.Equal("x", Store().Get(Test).Get("a")!.Name);
    });

    [Fact]
    public void WhatWaitsForALaterWriteWaitsForAFailedOneToo() => MainThreadContext.Run(async () =>
    {
        var store = Opened(new SharedRecordStore(_folder, Specs, () => StartTime, _ => TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
        var saved = false;
        Directory.CreateDirectory(FileOf("test") + ".tmp");
        store.Get(Test).Set("a", new TestRecord { Name = "x" });
        var first = store.SaveAsync();
        store.Get(Auto).Set("b", new TestRecord { Name = "y" });
        store.WhenSaved(() => saved = true);
        var second = store.SaveAsync();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(File.Exists(FileOf("auto")) && !saved);
        Directory.Delete(FileOf("test") + ".tmp");
        store.Flush();
        Assert.True(saved && File.Exists(FileOf("test")));
    });

    /// <summary>An update that knows new collections reads the hub's whole library once. However often that breaks off,
    /// playlists go both ways first (the order of HubService.CatchUpAsync).</summary>
    [Fact]
    public async Task PlaylistsSyncWhileTheFirstReadingFails()
    {
        var hub = new Hub("h");
        hub.Put([new SharedRecord("test", "old", StartTime, Data: new JsonObject { ["name"] = "old" })]);
        var mixes = new MixStore(null);
        var state = Path.Combine(_folder, "hub.json");
        var before = new LibrarySync(mixes, new PlayLog(null), state);
        before.SetRevision(hub.Since(0).Revision);

        var store = Store();
        var sync = new LibrarySync(mixes, new PlayLog(null), state, shared: store, hubId: "h");
        for (var i = 0; i < 3; i++)
        {
            var there = new MixStore(null);
            there.Create($"There {i}");
            hub.Take([.. new LibrarySync(there, new PlayLog(null), null).PendingMixes(out _).SelectMany(b => b)]);
            mixes.Create($"Here {i}");

            Assert.True(sync.AdoptShared());
            var page = hub.Since(sync.Revision);
            sync.Apply(page.Records);
            sync.SetRevision(page.Revision);
            foreach (var batch in sync.PendingMixes(out _))
            {
                hub.Take(batch);
                sync.Sent(batch);
            }
            await Assert.ThrowsAsync<IOException>(() => sync.ReadSharedAsync(_ => throw new IOException("disconnected")));
            Assert.Contains(mixes.All, m => m.Title == $"There {i}");
            Assert.Contains(hub.Live("mix").Values, json => json.Contains($"Here {i}", StringComparison.Ordinal));
        }
        Assert.Equal(0, store.Get(Test).Count);
        await sync.ReadSharedAsync(since => Task.FromResult(hub.Since(since)));
        Assert.Equal("old", store.Get(Test).Get("old")!.Name);
        Assert.False(sync.AdoptShared());
        store.Flush();
    }

    [Fact]
    public void AFileThatCouldntBeOpenedIsLeftAlone()
    {
        var first = Store();
        first.Get(Test).Set("a", new TestRecord { Name = "a" });
        first.Flush();
        var before = File.ReadAllText(FileOf("test"));
        var saved = false;
        SharedRecordStore store;
        using (new FileStream(FileOf("test"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store = Store();
            Assert.True(Assert.Single(store.Problems).SavesBlocked);
        }
        store.Apply([new("test", "c", StartTime, Data: new JsonObject { ["name"] = "c" })]);
        store.WhenSaved(() => saved = true);
        Assert.Equal("c", store.Get(Test).Get("c")!.Name);
        store.Flush();
        // The hub's revision isn't kept, so the next start fetches the record again.
        Assert.False(saved);
        Assert.Equal(before, File.ReadAllText(FileOf("test")));
    }

    [Fact]
    public void TheFileIsTheSameOnBothApps()
    {
        // As Swift writes it: numbers may be doubles, unknown fields stay.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FileOf("test"), """
            {"hub":"h","pending":{"b":5,"lost":1},"records":{"a":{"at":10.0,"data":{"level":2.0,"name":"ä\/b","newer":[1.5]}},"bad":{"at":"x"}},"removed":{"b":20},"version":1}
            """);
        var store = Store(specs: [Test]);
        var test = store.Get(Test);
        Assert.Equal(new TestRecord { Name = "ä/b", Level = 2 }, test.Get("a"));
        Assert.True(Assert.Single(store.Problems).PartlyRead);
        Assert.Equal((20L, 10L), (test.RemovedAt("b"), test.ChangedAt("a")));
        // After a problem everything is compared with the hub again.
        Assert.Null(test.Ledger.Hub);
        store.Flush();
        var written = JsonNode.Parse(File.ReadAllText(FileOf("test")))!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"version":1,"records":{"a":{"at":10,"data":{"level":2,"name":"ä/b","newer":[1.5]}}},"removed":{"b":20},"pending":{}}"""), written), written.ToJsonString());
    }

    /// <summary>What another app or a damaged disk left in a file.</summary>
    [Fact]
    public void NumbersThatCantBeTimesAreLeftOutOfAFile()
    {
        var (ledger, skipped) = SharedLedger.Decode(Encoding.UTF8.GetBytes("""
            {"version":1,"hub":"h","missing":{"from":2,"to":6},"records":{"a":{"at":10.0,"data":{"name":"a"}},"b":{"at":9223372036854775807,"data":{"name":"b"}}},
             "removed":{"c":20,"d":1e19,"e":"x"},"pending":{"a":5,"c":9223372036854775807}}
            """));
        Assert.Equal(1, skipped);
        Assert.Equal(10, Assert.Single(ledger.Records).Value.At);
        Assert.Equal(KeyValuePair.Create("c", 20L), Assert.Single(ledger.Removals));
        Assert.Equal(KeyValuePair.Create("a", 5L), Assert.Single(ledger.Pending));
        Assert.Equal((2L, 6L), ledger.Missing);
        Assert.Equal((2L, 6L), SharedLedger.Decode(ledger.Copy().Encode()).Ledger.Missing);
    }

    // MARK: Speed

    [Fact]
    public void FiveThousandRecordsDontHoldUpTheUIThread()
    {
        var spec = new SharedSpec<TestRecord>("many", TestJson.Default.TestRecord, 5000);
        var first = Store(delay: 3600, specs: [spec]);
        first.Get(spec).Set(Enumerable.Range(0, 5000).Select(i => KeyValuePair.Create($"youtubeMusic:{i}", new TestRecord { Name = $"Song {i}", Level = i })));
        first.Flush();
        var store = Store(delay: 3600, specs: [spec]);
        var many = store.Get(spec);
        Assert.Equal(5000, many.Count);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(5000, many.All.Count);
        for (var i = 0; i < 100; i++) many.Set($"youtubeMusic:{i}", new TestRecord { Name = "changed" });
        store.Adopt("h", seen: 0);
        Assert.Equal(SharedRecordStore.RecordsPerPut, store.Pending(StartTime).Count);
        // Generous: a busy test machine. A change must not copy or write the whole collection.
        Assert.True(clock.ElapsedMilliseconds < 1000, $"{clock.ElapsedMilliseconds} ms");
    }
}
