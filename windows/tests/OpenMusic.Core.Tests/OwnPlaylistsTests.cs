using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.MixMergeTests;

namespace OpenMusic.Core.Tests;

/// <summary>The listener's own songs in playlists stay when a Songless that doesn't know them is in between
/// (docs/own-files.md, "Playlists and older versions"). The iPhone's twin reads the same Fixtures/own-playlists.json and
/// "ownSongs" in mix-merge.json.</summary>
public sealed class OwnPlaylistsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"own-playlists-{Guid.NewGuid():N}");
    private static readonly Guid Id = Guid.Parse("3C0D0000-0000-4000-8000-000000000001");
    private static string Key => SharedRecords.MixId(Id);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    internal static Track SongOf(string id) => id.StartsWith("local:", StringComparison.Ordinal)
        ? new Track { ProviderID = id[6..], Provider = ProviderId.Local, Title = id, Artists = [], Artwork = OwnCover.Of(id[6..]) } : Song(id);

    /// <summary>The id a fixture has for it.</summary>
    private static string Name(string id) => id.StartsWith("youtubeMusic:", StringComparison.Ordinal) ? id[13..] : id;
    private static string Real(string name) => name.Contains(':', StringComparison.Ordinal) ? name : "youtubeMusic:" + name;

    private static List<Track> Songs(JsonNode? list) => [.. list!.AsArray().Select(s => SongOf((string)s!))];
    private static List<string> Names(IEnumerable<Track> songs) => [.. songs.Select(s => Name(s.Id))];
    private static List<string> Texts(JsonNode? list) => [.. list!.AsArray().Select(s => (string)s!)];

    private static Dictionary<string, long> Gone(JsonNode? node) => ((JsonObject)node!).ToDictionary(p => p.Key, p => (long)p.Value!);

    private static string Said(IReadOnlyDictionary<string, long> gone) => string.Join(" ", gone.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}@{g.Value}"));
    private static string Said(IEnumerable<OwnMixSong> songs) => string.Join(" ", songs.Select(s => $"{s.Track.Id}<{(s.After is { } after ? Name(after) : "")}"));
    private static string SaidSongs(JsonNode? list) => string.Join(" ", list!.AsArray().Select(s => $"{(string)s!["song"]!}<{(string?)s["after"]}"));

    private static JsonArray Cases(string group, int least)
    {
        var cases = Fixture("own-playlists")[group]!.AsArray();
        Assert.True(cases.Count >= least, group);
        return cases;
    }

    [Fact]
    public void ChangesHereAsTheSharedCasesSay()
    {
        foreach (var c in Cases("changed", 9))
        {
            var own = OwnPlaylists.Changed(Texts(c!["before"]).Select(Real), Songs(c["after"]), Gone(c["gone"]), At((long)c["now"]!));
            var expect = c["expect"]!;
            Assert.True(SaidSongs(expect["songs"]) == Said(own.Songs), $"{c["name"]}: {Said(own.Songs)}");
            Assert.True(Said(Gone(expect["gone"])) == Said(own.Gone), $"{c["name"]}: {Said(own.Gone)}");
        }
    }

    [Fact]
    public void WhatGotLostComesBackAsTheSharedCasesSay()
    {
        foreach (var c in Cases("restored", 9))
        {
            var own = new OwnMix([.. c!["own"]!.AsArray().Select(o => new OwnMixSong(SongOf((string)o!["song"]!), (string?)o["after"] is { } after ? Real(after) : null))], Gone(c["gone"]));
            var songs = Songs(c["songs"]);
            var restored = OwnPlaylists.Restored(songs, own);
            Assert.True(Texts(c["expect"]!["songs"]).SequenceEqual(Names(restored)), $"{c["name"]}: {string.Join(" ", Names(restored))}");
            Assert.True((bool)c["expect"]!["changed"]! == !ReferenceEquals(restored, songs), (string)c["name"]!);
        }
    }

    [Fact]
    public void AtMostFiveHundredRemovalsAreKept()
    {
        static IEnumerable<(string Id, long At)> Range(JsonNode? list) => list!.AsArray().SelectMany(r =>
            Enumerable.Range(0, (int)r!["count"]!).Select(i => ($"{r["prefix"]}{(int)r["from"]! + i:D4}", ((long?)r["at"] ?? 0) + i * ((long?)r["step"] ?? 0))));
        foreach (var c in Cases("trims", 5))
        {
            var gone = Range(c!["gone"]).ToDictionary(g => g.Id, g => g.At);
            var removed = Range(c["removed"]).Select(r => r.Id).ToList();
            var now = (long)c["now"]!;
            var after = (string)c["by"]! == "changed" ? OwnPlaylists.Changed(removed, [], gone, At(now)) : OwnPlaylists.Arrived(gone, removed, now, []);
            Assert.True(Said(Range(c["expect"]).ToDictionary(g => g.Id, g => g.At)) == Said(after.Gone), (string)c["name"]!);
        }
    }

    [Fact]
    public void ARecordSaysWhatWasTakenOut()
    {
        foreach (var c in Cases("send", 4))
        {
            var sent = OwnPlaylists.ToSend(Gone(c!["gone"]), Songs(c["songs"]));
            Assert.True(c["expect"] is null ? sent is null : Texts(c["expect"]).SequenceEqual(sent!), (string)c["name"]!);
        }
    }

    [Fact]
    public void RecordsAreReadAndWrittenAsTheSharedCasesSay()
    {
        foreach (var c in Cases("wire", 4))
        {
            var name = (string)c!["name"]!;
            var data = (JsonObject)c["data"]!.DeepClone();
            var record = new SharedRecord(SharedRecords.MixCollection, Key, (long)data["updated"]!, Data: data);
            var inbox = new MixInbox();
            foreach (var part in Enumerable.Range(0, (int?)data["parts"] ?? 0))
                inbox.TakePart(new SharedRecord(MixRecords.PartCollection, $"{Key}/{part}", record.UpdatedAt, Data: new JsonObject { ["part"] = part, ["tracks"] = new JsonArray() }));
            var expect = c["gone"] is null ? [] : Texts(c["gone"]);
            var taken = inbox.Take(Id, record);
            if (taken.Outcome == MixInbox.Outcome.Mix) Assert.True(expect.SequenceEqual(taken.Gone), name);
            else Assert.True(data.ContainsKey("parts"), name);
            if (data["title"] is null || SharedRecords.MixFrom(Id, data) is not { } mix) continue;
            var written = (JsonObject)SharedRecords.ForMix(mix, (long?)data["base"] / 1000, expect.Count == 0 ? null : expect).Data!;
            Assert.True(expect.Count == 0 ? !written.ContainsKey("gone") : JsonNode.DeepEquals(c["gone"], written["gone"]), name);
            Assert.True(Names(mix.Tracks).SequenceEqual(Names(SharedRecords.MixFrom(Id, written)!.Tracks)), name);
        }
    }

    [Fact]
    public void APlaylistInPartsSaysItInItsManifest()
    {
        var mix = new Mix { Id = Id, Title = "Everything", Tracks = [.. T.MakeTracks(9000, "s"), SongOf("local:p1")], Created = At(1), Updated = At(5) };
        // As the hub hands them on.
        List<SharedRecord> records = [.. MixRecords.Pack(mix, gone: ["local:p2"])!.Select(r => r with { Data = JsonNode.Parse(SharedRecords.Text(r.Data!)) })];
        Assert.True(records.Count > 2);
        var manifest = (JsonObject)records[^1].Data!;
        Assert.Null(manifest["title"]);
        Assert.Equal("local:p2", (string)Assert.Single(manifest["gone"]!.AsArray())!);
        var inbox = new MixInbox();
        foreach (var part in records.SkipLast(1)) inbox.TakePart(part);
        var taken = inbox.Take(Id, records[^1]);
        Assert.Equal(["local:p2"], taken.Gone);
        Assert.Equal("local:p1", taken.Mix!.Tracks[^1].Id);
        Assert.False(((JsonObject)MixRecords.Pack(mix)![^1].Data!).ContainsKey("gone"));
    }

    [Fact]
    public void TheFileIsReadAndWrittenAsTheSharedCaseSays()
    {
        var c = Fixture("own-playlists")["file"]!;
        var (mixes, skipped) = OwnPlaylists.Decode(System.Text.Encoding.UTF8.GetBytes(c["file"]!.ToJsonString()));
        Assert.Equal(0, skipped);
        void Check(Dictionary<Guid, OwnMix> read)
        {
            foreach (var expect in c["expect"]!.AsArray())
            {
                var own = read[Guid.Parse((string)expect!["mix"]!)];
                Assert.Equal(expect["songs"]!.AsArray().Select(s => ((string)s!["song"]!, (string?)s["after"])), own.Songs.Select(s => (s.Track.Id, s.After)));
                Assert.Equal(Said(Gone(expect["gone"])), Said(own.Gone));
            }
        }
        Check(mixes);
        Assert.Equal("Testton 2", mixes.Values.First().Songs[0].Track.Title);
        Check(OwnPlaylists.Decode(System.Text.Encoding.UTF8.GetBytes(OwnPlaylists.Encode(mixes))).Mixes);

        // A part that can't be read costs only itself.
        var file = c["file"]!.DeepClone();
        file["mixes"]!["nonsense"] = 1;
        file["mixes"]![Key]!["songs"]!.AsArray().Add("nonsense");
        file["mixes"]![Key]!["gone"]!["local:x"] = "soon";
        (mixes, skipped) = OwnPlaylists.Decode(System.Text.Encoding.UTF8.GetBytes(file.ToJsonString()));
        Assert.Equal(3, skipped);
        Check(mixes);
    }

    [Fact]
    public void VersionsFromTheHubAsTheSharedCasesSay()
    {
        var cases = Fixture("mix-merge")["ownSongs"]!.AsArray();
        Assert.True(cases.Count >= 50);
        foreach (var c in cases)
        {
            var name = (string)c!["name"]!;
            var (local, remote, common) = (OwnMixOf(c["local"]), OwnMixOf(c["remote"])!, OwnMixOf(c["common"]));
            var goneThere = c["remote"]!["gone"] is { } there ? Texts(there) : [];
            var gone = Gone(c["gone"]);
            var (own, known, expect) = ((bool)c["own"]!, (long)c["known"]!, c["expect"]!);
            var unseen = Enum.Parse<MixMerge.Unseen>((string?)c["unseen"] ?? "nothing", ignoreCase: true);
            var arrival = local is null ? null : MixMerge.OwnArrivalOf(remote, goneThere, (long?)c["madeFrom"], own, local, known, common is null ? null : MixSnapshot.Of(common), gone, unseen);
            Assert.True(Texts(expect["missing"]).SequenceEqual(arrival?.Missing ?? []), name);
            Assert.True(Texts(expect["back"]).SequenceEqual(arrival?.Back ?? []), name);
            Assert.True((string)expect["arrival"]! == (arrival?.Step ?? MixMerge.OwnStep.Newest).ToString().ToLowerInvariant(), $"{name}: {arrival?.Step}");

            // The whole way, through the store.
            var store = new MixStore(null, () => At((long)c["now"]!));
            if (local is not null) store.Seed([local]);
            if (gone.Count > 0) store.ApplyRemote((local ?? remote) with { Updated = At(0) }, [.. gone.Keys]);
            if (arrival is { Step: MixMerge.OwnStep.Merge }) store.MergeRemote(remote, arrival.Base, goneThere);
            else
            {
                store.ApplyRemote(remote, goneThere);
                if (arrival is { Step: MixMerge.OwnStep.Insert }) store.InsertOwn(remote, arrival.Back);
            }
            var now = store.Get(Id)!;
            Assert.True(Texts(expect["songs"]).SequenceEqual(Names(now.Tracks)), $"{name}: {string.Join(" ", Names(now.Tracks))}");
            Assert.True((string)expect["title"]! == now.Title, name);
            // The store takes a merge that is just the other device's version, with nothing to tell the hub, as that version.
            var taken = arrival is { Step: MixMerge.OwnStep.Merge } && MixMerge.SameContent(now, remote) && now.Updated == remote.Updated;
            var version = SharedRecords.Version(taken ? MixMerge.Merge(arrival!.Base, local!, remote, At((long)c["now"]!)) : now);
            Assert.True(!taken || (OwnPlaylists.ToSend(store.GoneFrom(Id), now.Tracks) ?? []).All(goneThere.Contains), name);
            Assert.True((long)expect["version"]! == version, $"{name}: {version}");
            Assert.True(Gone(expect["gone"]).Keys.Order(StringComparer.Ordinal).SequenceEqual(store.GoneFrom(Id).Keys.Order(StringComparer.Ordinal)), $"{name}: {Said(store.GoneFrom(Id))}");
            Assert.True(Said(Gone(expect["gone"])) == Said(OwnPlaylists.Arrived(gone, goneThere, SharedRecords.Version(remote), now.Tracks).Gone), name);
            Assert.True((bool)expect["toHub"]! == version > Math.Max(known, SharedRecords.Version(remote)), name);
        }

        static Mix? OwnMixOf(JsonNode? node) => node is null ? null : new Mix
        {
            Id = Id, Title = (string)node["title"]!, Tracks = Songs(node["songs"]), Created = At(1), Updated = At((long)node["version"]!),
        };
    }

    // MARK: Devices and a hub from start to end, with the files as an app and an older one leave them

    private sealed class Hub
    {
        private readonly Dictionary<(string, string), (long Revision, SharedRecord Record)> _records = [];
        public long Revision { get; private set; }
        public string Library { get; private set; } = "library";

        /// <summary>Its library is lost: it starts again, as another one.</summary>
        public void StartAgain()
        {
            _records.Clear();
            Revision = 0;
            Library += "'";
        }

        public void Put(string device, SharedRecord record)
        {
            if (_records.TryGetValue((record.Collection, record.Id), out var old) && old.Record.UpdatedAt >= record.UpdatedAt) return;
            _records[(record.Collection, record.Id)] = (++Revision, record with { Data = record.Data?.DeepClone(), DeviceId = device });
        }

        public List<SharedRecord> Since(long revision) => [.. _records.Values.Where(v => v.Revision > revision).OrderBy(v => v.Revision).Select(v => v.Record)];
        public JsonObject Mix => (JsonObject)_records[(SharedRecords.MixCollection, Key)].Record.Data!;
        public long Version => _records[(SharedRecords.MixCollection, Key)].Record.UpdatedAt / 1000;
    }

    private sealed class Device(string folder, string name, Func<DateTimeOffset> clock)
    {
        private MixStore? _mixes;
        private LibrarySync? _sync;
        private string PathOf(string file) => Path.Combine(folder, name, file);
        private string MixesPath => PathOf("mixes.json");
        private string StatePath => PathOf("library.json");

        public MixStore Mixes
        {
            get
            {
                if (_mixes is not null) return _mixes;
                Directory.CreateDirectory(Path.Combine(folder, name));
                _mixes = new MixStore(MixesPath, clock);
                _sync = new LibrarySync(_mixes, new PlayLog(PathOf("play-log.json"), clock: clock), StatePath, startOver: _mixes.Problem is not null, deviceId: name);
                return _mixes;
            }
        }

        public LibrarySync Sync => Mixes is null ? null! : _sync!;

        /// <summary>Closed; the next step starts it again, with whatever the files are then.</summary>
        public void Close() => (_mixes, _sync) = (null, null);

        public void Edit(List<Track> songs, string? title)
        {
            if (Mixes.Get(Id) is null)
            {
                Mixes.Reinsert(new Mix { Id = Id, Title = title ?? "Mix", Tracks = songs, Created = clock(), Updated = clock().AddSeconds(-1) }, 0);
                return;
            }
            if (title is not null) Mixes.Rename(Id, title);
            Mixes.SetTracks(Id, songs);
        }

        /// <summary>HubService.CatchUpAsync, in one page.</summary>
        public void Meet(Hub hub)
        {
            var since = Sync.Revision;
            if (Sync.NeedsEverything) Assert.Empty(Sync.PendingMixes(out _));
            if (Sync.Answered(since, hub.Revision, hub.Library)) since = 0;
            Sync.Apply(hub.Since(since));
            if (Sync.NeedsEverything)
            {
                Sync.Answered(0, hub.Revision, hub.Library);
                Sync.Apply(hub.Since(0));
            }
            Sync.SetRevision(hub.Revision);
            Sync.CaughtUp();
            Sync.GiveUpOnParts();
            foreach (var batch in Sync.PendingMixes(out _))
            {
                foreach (var record in batch) hub.Put(name, record);
                Sync.Sent(batch);
            }
        }

        public Mix OnDisk => MixStore.Decode(File.ReadAllText(MixesPath)).Single(m => m.Id == Id);

        /// <summary>mixes.json is damaged, and so is its .bak.</summary>
        public void Lose()
        {
            Close();
            foreach (var file in new[] { MixesPath, MixesPath + ".bak" }) File.WriteAllText(file, "[{");
        }

        public void WriteMix(Mix mix) => File.WriteAllText(MixesPath, MixStore.Encode([mix]));

        public void State(Action<JsonObject> change)
        {
            Directory.CreateDirectory(Path.Combine(folder, name));
            var state = File.Exists(StatePath) ? (JsonObject)JsonNode.Parse(File.ReadAllText(StatePath))! : [];
            change(state);
            File.WriteAllText(StatePath, state.ToJsonString());
        }
    }

    [Fact]
    public void DevicesAndAHubFromStartToEnd()
    {
        var number = 0;
        foreach (var story in Cases("stories", 54))
        {
            var name = $"{story!["case"]} {story["name"]}";
            var folder = Path.Combine(_folder, $"{++number}");
            var now = At(1);
            var hub = new Hub();
            var devices = new Dictionary<string, Device>();
            foreach (var step in story["steps"]!.AsArray())
            {
                now = At((long)step!["at"]!);
                if (step["oldApp"] is { } app)
                {
                    var data = (JsonObject)hub.Mix.DeepClone();
                    var version = Math.Max(hub.Version + 1, now.ToUnixTimeSeconds());
                    data.Remove("gone");
                    data["base"] = hub.Version * 1000;
                    data["updated"] = version * 1000;
                    data["title"] = (string?)app["title"] ?? (string)data["title"]!;
                    data["tracks"] = new JsonArray([.. Songs(app["songs"]).Select(t => (JsonNode)SharedRecords.TrackNode(t))]);
                    hub.Put("old", new SharedRecord(SharedRecords.MixCollection, Key, version * 1000, Data: data));
                    continue;
                }
                if (step["newHub"] is not null)
                {
                    hub.StartAgain();
                    continue;
                }
                var key = (string)step["device"]!;
                if (!devices.TryGetValue(key, out var device)) devices[key] = device = new Device(folder, key, () => now);
                if (step["edit"] is { } edit) device.Edit(Songs(edit["songs"]), (string?)edit["title"]);
                else if (step["sync"] is not null) device.Meet(hub);
                else if (step["start"] is not null) _ = device.Mixes;
                else if (step["lose"] is not null) device.Lose();
                else if (step["delete"] is not null) device.Mixes.Delete(Id);
                else if (step["forget"] is not null)
                {
                    device.State(s => s.Remove("ownReadTo"));
                    device.Close();
                }
                else if (step["file"] is { } file)
                {
                    device.WriteMix(device.OnDisk with { Updated = At((long)file["version"]!), Tracks = Songs(file["songs"]) });
                    device.Close();
                }
                else if (step["oldVersion"] is { } old) OldVersion(device, key, hub, old, now);
                else Assert.Fail(step.ToJsonString());
            }

            var expect = story["expect"]!;
            var songs = Texts(expect["songs"]);
            foreach (var (key, device) in devices)
            {
                Assert.True(songs.SequenceEqual(Names(device.Mixes.Get(Id)!.Tracks)), $"{name}, {key}: {string.Join(" ", Names(device.Mixes.Get(Id)!.Tracks))}");
                Assert.True((string)expect["title"]! == device.Mixes.Get(Id)!.Title, $"{name}, {key}");
                Assert.True(Texts(expect["gone"]![key]).SequenceEqual(device.Mixes.GoneFrom(Id).Keys.Order(StringComparer.Ordinal)), $"{name}, {key}: {Said(device.Mixes.GoneFrom(Id))}");
                device.Close();
                Assert.True(songs.SequenceEqual(Names(device.Mixes.Get(Id)!.Tracks)), $"{name}, {key} after a restart");
            }
            if ((bool?)expect["hub"] == true)
                Assert.True(songs.SequenceEqual(hub.Mix["tracks"]!.AsArray().Select(t => Name($"{t!["provider"]}:{t["id"]}"))), $"{name}, hub");
        }
    }

    /// <summary>What an app that doesn't know own songs leaves behind: playlists without them, a state file without
    /// <c>ownReadTo</c>, and mixes-own.json as it was.</summary>
    private static void OldVersion(Device device, string name, Hub hub, JsonNode old, DateTimeOffset now)
    {
        var songs = Songs(old["songs"]);
        Assert.DoesNotContain(songs, s => s.IsOwn);
        device.State(s => s.Remove("ownReadTo"));
        Mix mix;
        void Knows(Mix there) => device.State(s =>
        {
            s["revision"] = hub.Revision;
            s["mixes"] = new JsonObject { [Key] = SharedRecords.Version(there) };
            s["library"] = hub.Library;
            s["bases"] = new JsonObject();
        });
        if ((bool?)old["reads"] == true)
        {
            var there = SharedRecords.MixFrom(Id, hub.Mix)!;
            mix = there with { Tracks = [.. there.Tracks.Where(t => !t.IsOwn)] };
            Knows(mix);
        }
        else mix = device.OnDisk;
        if ((bool?)old["changed"] == true) mix = mix with { Title = (string?)old["title"] ?? mix.Title, Updated = MixMerge.Later(mix.Updated, now) };
        mix = mix with { Tracks = songs };
        device.WriteMix(mix);
        if ((bool?)old["sends"] == true)
        {
            hub.Put(name, SharedRecords.ForMix(mix));
            Knows(mix);
        }
        device.Close();
    }

    // MARK: The files

    private MixStore Open(Func<DateTimeOffset>? clock = null)
    {
        Directory.CreateDirectory(_folder);
        return new MixStore(Path.Combine(_folder, "mixes.json"), clock);
    }

    private string OwnFile => Path.Combine(_folder, "mixes-own.json");

    [Fact]
    public void WithoutOwnSongsThereIsNoFile()
    {
        var now = DateTimeOffset.UtcNow;
        var mixes = Open(() => now);
        var id = mixes.Create("Road", [Song("a"), Song("b")]).Id;
        mixes.Remove(Song("a"), id);
        Assert.False(File.Exists(OwnFile));
        mixes.Add([SongOf("local:p1")], id);
        Assert.True(File.Exists(OwnFile));
        // It is written only when it changes.
        var written = File.ReadAllText(OwnFile);
        File.Delete(OwnFile);
        mixes.Rename(id, "Road Trip");
        Assert.False(File.Exists(OwnFile));
        mixes.Add([Song("c")], id);
        Assert.False(File.Exists(OwnFile));
        mixes.Add([SongOf("local:p2")], id);
        Assert.NotEqual(written, File.ReadAllText(OwnFile));
        // As long as the playlist can come back, so can they; then they go too.
        mixes.Delete(id);
        Assert.Contains("p2", File.ReadAllText(OwnFile), StringComparison.Ordinal);
        now = now.AddDays(31);
        mixes.Delete(mixes.Create("Other").Id);
        Assert.DoesNotContain("local", File.ReadAllText(OwnFile), StringComparison.Ordinal);
    }

    /// <summary>mixes-own.json is written first: stopped between the two, a song that was taken out is only still there, and
    /// one that was added is there.</summary>
    [Fact]
    public void StoppedBetweenTheTwoFilesNothingIsLost()
    {
        var mixes = Open();
        var id = mixes.Create("Road", [Song("a"), SongOf("local:p1")]).Id;
        var before = File.ReadAllText(Path.Combine(_folder, "mixes.json"));
        mixes.Remove(SongOf("local:p1"), id);
        File.WriteAllText(Path.Combine(_folder, "mixes.json"), before);
        mixes = Open();
        Assert.Equal(["a", "local:p1"], Names(mixes.Get(id)!.Tracks));
        Assert.Empty(mixes.GoneFrom(id));

        before = File.ReadAllText(Path.Combine(_folder, "mixes.json"));
        mixes.Add([SongOf("local:p2")], id);
        File.WriteAllText(Path.Combine(_folder, "mixes.json"), before);
        Assert.Equal(["a", "local:p1", "local:p2"], Names(Open().Get(id)!.Tracks));
    }

    [Fact]
    public void ADamagedFileCostsNoPlaylist()
    {
        var mixes = Open();
        var id = mixes.Create("Road", [Song("a"), SongOf("local:p1")]).Id;
        File.WriteAllText(OwnFile, "hello");
        File.Delete(OwnFile + ".bak");
        mixes = Open();
        Assert.Equal(["a", "local:p1"], Names(mixes.Get(id)!.Tracks));
        Assert.NotNull(mixes.OwnProblem);
        Assert.Null(mixes.Problem);
        // Written again from the playlists.
        Assert.Contains("p1", File.ReadAllText(OwnFile), StringComparison.Ordinal);
        Assert.Null(Open().OwnProblem);
    }

    [Fact]
    public void ADeletedPlaylistKeepsWhatIsKnownOfItsOwnSongs()
    {
        var mixes = Open();
        var mix = mixes.Create("Road", [Song("a"), SongOf("local:p1"), SongOf("local:p2")]);
        mixes.Remove(SongOf("local:p2"), mix.Id);
        Assert.Equal(["local:p2"], mixes.GoneFrom(mix.Id).Keys);
        var (deleted, index) = mixes.Delete(mix.Id)!.Value;
        Assert.Equal(["local:p2"], mixes.GoneFrom(mix.Id).Keys);
        mixes.Reinsert(deleted, index);
        Assert.Equal(["a", "local:p1"], Names(Open().Get(mix.Id)!.Tracks));

        // A version from before deleted it, and kept it without its own songs.
        mixes = Open();
        mixes.Delete(mix.Id);
        mixes.RestoreDeleted(Assert.Single(mixes.RecentlyDeleted) with { Mix = mix with { Tracks = [Song("a")] } });
        Assert.Equal(["a", "local:p1"], Names(mixes.Get(mix.Id)!.Tracks));
        Assert.Equal(["local:p2"], mixes.GoneFrom(mix.Id).Keys);

        // A backup's playlist is as the backup has it, and that takes no song away on the other devices.
        mixes.Delete(mix.Id);
        mixes.Restore([mix with { Tracks = [Song("a"), Song("b")] }]);
        Assert.Equal(["a", "b"], Names(mixes.Get(mix.Id)!.Tracks));
        Assert.Equal(["local:p2"], mixes.GoneFrom(mix.Id).Keys);
    }

    [Fact]
    public void AnOwnSongStaysAsThisDeviceHasIt()
    {
        var mixes = Open();
        var here = SongOf("local:p1") with { Title = "Here" };
        var mix = mixes.Create("Road", [here]);
        var there = mix with { Tracks = [here with { Title = "There" }, SongOf("local:p2")], Updated = mix.Updated.AddSeconds(5) };
        Assert.True(mixes.ApplyRemote(there));
        Assert.Equal(["Here", "local:p2"], mixes.Get(mix.Id)!.Tracks.Select(t => t.Title));
        mixes.MergeRemote(there with { Updated = there.Updated.AddSeconds(5) }, null);
        Assert.Equal("Here", mixes.Get(mix.Id)!.Tracks[0].Title);
    }

    [Fact]
    public void AnotherDevicesChangeIsNoRemovalHere()
    {
        var mixes = Open();
        var mix = mixes.Create("Road", [Song("a"), SongOf("local:p1")]);
        Assert.True(mixes.ApplyRemote(mix with { Tracks = [Song("a")], Updated = mix.Updated.AddSeconds(5) }));
        Assert.Empty(mixes.GoneFrom(mix.Id));
        mixes.Restore([mix]);
        Assert.Empty(mixes.GoneFrom(mix.Id));
    }
}
