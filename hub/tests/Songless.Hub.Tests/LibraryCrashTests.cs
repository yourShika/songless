using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Songless.Hub.Client;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>What a hub confirmed is still there when it was killed before it wrote library.json (library.log). How the apps' own
/// syncing fares is in OpenMusic.Core.Tests (LibraryRestoreTests).</summary>
public sealed class LibraryCrashTests : IDisposable
{
    private const long Now = 1_765_000_000_000;
    private readonly TempFolder _folder = new();

    private string Library => _folder[LibraryStore.FileName];
    private string Log => _folder[LibraryStore.LogFile];

    public void Dispose() => _folder.Dispose();

    private static LibraryRecord Record(string id, long updatedAt, string? data = "{}", string collection = "folder") =>
        new() { Collection = collection, Id = id, UpdatedAt = updatedAt, Deleted = data is null, Data = data is null ? null : JsonElement.Parse(data) };

    /// <summary>As the engine does a put.</summary>
    private static void Put(LibraryStore library, params LibraryRecord[] records) => library.WriteDown(library.Apply(records, "d", Now));

    private static string Text(LibraryStore library) =>
        $"{library.Id} {library.Revision} {library.Bytes} {JsonSerializer.Serialize(library.Since(0, 500), HubProtocol.Json)}";

    private LibraryStore Open() => LibraryStore.Open(_folder.Path, Now);

    private LibraryStore Saved(params LibraryRecord[] records)
    {
        var library = Open();
        library.Apply(records, "d", Now);
        library.Save();
        return library;
    }

    // ---- what a killed hub has

    [Fact]
    public void Everything_it_took_is_there_again()
    {
        var library = Saved(Record("a", 1000), Record("b", 1000), Record("song@5", 5_000, collection: "play"), Record("song@9", 9_000, collection: "play"));
        Put(library, Record("a", 2000, "{ \"name\":\n \"ä \\ud83d\\ude00\" }"), Record("c", 1000, "[1, 2]"));
        Put(library, Record("b", 3000, null));
        Put(library, Record("a", 4000, """{"name":"last"}"""), Record("a", 5000, """{"name":"really last"}"""));
        // Drops the first play here and keeps the second.
        Put(library, Record(LibraryRecords.ClearedId, 6_000, """{"before":6000}""", LibraryRecords.Plays));
        Assert.Equal(5, library.Count);

        var again = Open();
        Assert.Equal(Text(library), Text(again));
        // A cleared play stays out, and the next change gets a number of its own.
        Assert.Empty(again.Apply([Record("song@5", 5_000, collection: "play")], "d", Now));
        Assert.Equal(library.Revision + 1, Assert.Single(again.Apply([Record("d", 1000)], "d", Now)).Revision);
    }

    /// <summary>Killed while it wrote the log: all that was whole counts, nobody was told of the rest.</summary>
    [Fact]
    public void A_log_that_broke_off_counts_up_to_there()
    {
        var library = Saved(Record("a", 1000));
        Put(library, Record("b", 2000, """{"n":[1,{"m":"}{"}]}"""));
        var first = File.ReadAllBytes(Log);
        Put(library, Record("c", 3000));
        var both = File.ReadAllBytes(Log);
        var start = Encoding.UTF8.GetString(both).IndexOf("""{"collection""", StringComparison.Ordinal);

        for (var length = start; length <= both.Length; length++)
        {
            // Zeros, as a power cut leaves them.
            foreach (var tail in new[] { 0, 7 })
            {
                File.WriteAllBytes(Log, [.. both[..length], .. new byte[tail]]);
                var again = Open();
                Assert.Equal((library.Id, length < first.Length ? 1 : length < both.Length ? 2 : 3), (again.Id, again.Count));
                Assert.Equal(again.Count, again.Revision);
                // It goes on behind what counts, also when library.json can't be written now.
                Put(again, Record("e", 4000));
                Assert.Equal(Text(again), Text(Open()));
            }
        }
        // Not even its beginning is whole.
        for (var length = 0; length < start; length++)
        {
            File.WriteAllBytes(Log, both[..length]);
            var again = Open();
            Assert.NotEqual(library.Id, again.Id);
            Assert.Equal(1, again.Count);
        }
    }

    // ---- the log's life

    [Fact]
    public async Task The_log_lives_from_the_first_change_until_the_library_is_saved()
    {
        using var hub = new EngineHarness();
        var (json, log) = (Path.Combine(hub.Directory, LibraryStore.FileName), Path.Combine(hub.Directory, LibraryStore.LogFile));
        // From the start on, so a hub that is killed over and over has one id.
        var id = LibraryStore.Read(json).Id;
        var phone = await hub.ConnectAsync();
        async Task<long> PutAsync(string name, long updatedAt)
        {
            phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Record(name, updatedAt)] }, name);
            return (await phone.ReplyAsync(name)).Data<LibraryPutResult>().Revision;
        }
        for (var round = 1; round <= 2; round++)
        {
            Assert.False(File.Exists(log));
            Assert.Equal(round, await PutAsync($"r{round}", hub.Time.NowMs));
            Assert.True(File.Exists(log));
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(log));
            var before = new FileInfo(log).Length;
            Assert.Equal(round, await PutAsync("r1", 1)); // older than what is here: nothing to write
            Assert.Equal(before, new FileInfo(log).Length);
            hub.Engine.Sweep();
            Assert.True(File.Exists(log));
            hub.Time.Advance(TimeSpan.FromSeconds(5));
            hub.Engine.Sweep();
        }
        Assert.False(File.Exists(log));
        var saved = LibraryStore.Read(json);
        Assert.Equal((id, 2L, 2), (saved.Id, saved.Revision, saved.Records.Count));
    }

    [Fact]
    public async Task A_hub_killed_over_and_over_keeps_its_library()
    {
        using var hub = new EngineHarness();
        var log = Path.Combine(hub.Directory, LibraryStore.LogFile);
        var (id, token) = hub.Pair();
        string? library = null;
        for (var round = 1; round <= 5; round++)
        {
            // Killed: a new one on the same folder, without a word to the old.
            var engine = new HubEngine(HubStore.Open(hub.Directory, null), hub.Options, NullLogger.Instance);
            Assert.False(File.Exists(log));
            var peer = new FakePeer();
            var phone = new FakeDevice(engine, engine.Open(peer, "x"), peer, id);
            phone.Send(MessageTypes.Hello, new HelloData { Token = token, Protocol = HubProtocol.Version }, "h");
            await phone.NextAsync(MessageTypes.Welcome);
            phone.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = round - 1 }, "s");
            var synced = (await phone.ReplyAsync("s")).Data<LibrarySyncResult>();
            Assert.Equal(library ??= synced.Library, synced.Library);
            Assert.Equal(round - 1, synced.Revision);
            Assert.Empty(synced.Records);
            phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Record($"r{round}", Now)] }, "p");
            Assert.Equal(round, (await phone.ReplyAsync("p")).Data<LibraryPutResult>().Revision);
        }
    }

    /// <summary>Killed between writing library.json and deleting the log: all of it is there, so no device has to compare.</summary>
    [Fact]
    public void A_log_the_library_already_has_changes_nothing()
    {
        var library = Saved(Record("a", 1000));
        Put(library, Record("b", 1000), Record("a", 2000, null));
        var log = File.ReadAllBytes(Log);
        library.Save();
        File.WriteAllBytes(Log, log);

        // Killed again before the start got to save, and again after that save, before it deleted the log.
        Assert.Equal(Text(library), Text(Open()));
        var again = Open();
        again.Save();
        File.WriteAllBytes(Log, log);
        again = Open();
        Assert.Equal(Text(library), Text(again));
        // The next change starts a log of its own.
        Put(again, Record("c", 1000));
        Assert.Equal(Text(again), Text(Open()));
        Assert.Equal(library.Id, again.Id);

        // A hub that knows no log wrote library.json since: what is in the log may be missing there.
        var file = LibraryStore.Read(Library);
        file.Records.Add(new StoredRecord { Collection = "folder", Id = "x", UpdatedAt = 1000, Revision = ++file.Revision });
        file.Log = null;
        LibraryStore.Write(Library, file);
        Assert.NotEqual(library.Id, Open().Id);
    }

    // ---- when it can't be told what was confirmed

    /// <summary>Another library.json than the log goes with: an old copy put back by hand, or a hub that knows no log wrote it since.</summary>
    [Fact]
    public void A_log_of_another_library_starts_it_again()
    {
        var library = Saved(Record("a", 1000));
        var old = File.ReadAllBytes(Library);
        Put(library, Record("b", 1000));
        library.Save();
        Put(library, Record("c", 1000));
        var log = File.ReadAllBytes(Log);

        File.WriteAllBytes(Library, old);
        var again = Open();
        Assert.Equal(1, again.Count);
        Assert.NotEqual(library.Id, again.Id);
        // Once: from then on it is this one.
        again.Save();
        Assert.False(File.Exists(Log));
        Assert.Equal(again.Id, Open().Id);

        // library.json is gone, or was damaged.
        foreach (var damaged in new[] { false, true })
        {
            File.Delete(Library);
            if (damaged) File.WriteAllText(Library, "{");
            File.WriteAllBytes(Log, log);
            var empty = Open();
            Assert.Equal(0, empty.Count);
            Assert.NotEqual(library.Id, empty.Id);
            Assert.True(empty.Dirty);
        }
    }

    /// <summary>The disk is full, or somebody holds the file: the hub goes on, and if it is killed then, the devices compare.</summary>
    [Fact]
    public void A_log_that_couldnt_be_written_isnt_taken_for_whole()
    {
        var library = Saved(Record("a", 1000));
        Put(library, Record("b", 1000));
        using (new FileStream(Log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Put(library, Record("c", 1000)));
        Put(library, Record("d", 1000));
        Assert.Equal(0, new FileInfo(Log).Length);
        var again = Open();
        Assert.NotEqual(library.Id, again.Id);

        // As soon as it is saved the log is good again.
        library.Save();
        Put(library, Record("e", 1000));
        Assert.Equal(Text(library), Text(Open()));
        Assert.Equal(5, library.Count);
    }

    [Fact]
    public async Task A_hub_that_cant_write_its_log_goes_on()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        using (new FileStream(Path.Combine(hub.Directory, LibraryStore.LogFile), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Record("a", Now)] }, "p");
            Assert.Equal(1, (await phone.ReplyAsync("p")).Data<LibraryPutResult>().Applied);
        }
        Assert.Contains(hub.Log.Lines, l => l.StartsWith("Couldn't write library.log", StringComparison.Ordinal));
        hub.Restart();
        Assert.Equal("a", Assert.Single(LibraryStore.Read(Path.Combine(hub.Directory, LibraryStore.FileName)).Records).Id);
    }

    /// <summary>Somebody holds the log just for one put, so it can't even be emptied, and looks whole: library.json has the put.</summary>
    [Fact]
    public async Task A_put_the_log_couldnt_take_is_there_after_a_kill()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        async Task PutAsync(string name)
        {
            phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Record(name, Now)] }, name);
            Assert.Equal(1, (await phone.ReplyAsync(name)).Data<LibraryPutResult>().Applied);
        }
        await PutAsync("a");
        var id = LibraryStore.Read(Path.Combine(hub.Directory, LibraryStore.FileName)).Id;
        using (new FileStream(Path.Combine(hub.Directory, LibraryStore.LogFile), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await PutAsync("b");
            await PutAsync("c");
        }
        var killed = LibraryStore.Open(hub.Directory, Now);
        Assert.Equal((id, 3L, 3), (killed.Id, killed.Revision, killed.Count));

        // And the log takes the next one again.
        await PutAsync("d");
        Assert.Equal(3, LibraryStore.Read(Path.Combine(hub.Directory, LibraryStore.FileName)).Records.Count);
        killed = LibraryStore.Open(hub.Directory, Now);
        Assert.Equal((id, 4L, 4), (killed.Id, killed.Revision, killed.Count));
    }

    // ---- with the rest

    /// <summary>Restoring over a killed hub: its log doesn't come on top of the backup, and the backup wins over what is in it.</summary>
    [Fact]
    public void A_restore_takes_the_log_away()
    {
        var time = new ManualTime(DateTimeOffset.FromUnixTimeMilliseconds(Now));
        var options = new HubOptions { DataDirectory = _folder.Path, TimeProvider = time, PairingCodeWhenEmpty = false, Mdns = false };
        new HubEngine(HubStore.Open(_folder.Path, "Test Hub"), options, NullLogger.Instance).Shutdown();
        var library = Saved(Record("a", 1000, """{"name":"mine"}"""));
        var backup = new HubBackups(_folder.Path, _folder["backups"], 14, time, NullLogger.Instance).Make();
        // From a clock that is a little ahead.
        const long ahead = Now + 5 * 60_000;
        Put(library, Record("a", ahead, null), Record("b", Now));

        var result = HubRestore.Run(_folder.Path, backup, all: false, time);
        Assert.False(File.Exists(Log));
        Assert.Equal([LibraryStore.FileName, LibraryStore.LogFile], Directory.EnumerateFiles(result.Replaced!).Select(Path.GetFileName).Order());
        var restored = Open();
        Assert.Equal("a", Assert.Single(restored.Since(0, 10).Records).Id);
        Assert.Empty(restored.Apply([Record("a", ahead, null)], "d", Now));
    }

    /// <summary>The real program, killed the hard way right after it said ok.</summary>
    [Fact]
    public async Task The_program_killed_right_after_a_put_has_it()
    {
        string[] run = ["run", "--data", _folder.Path, "--bind", "127.0.0.1", "--port", "0", "--no-mdns", "--no-party"];
        var credentials = (HubCredentials?)null;
        string? library = null;
        for (var round = 1; round <= 3; round++)
        {
            File.Delete(_folder[HubStore.RuntimeFile]);
            using var hub = HubProcess.Start(run);
            hub.OutputDataReceived += (_, _) => { };
            hub.ErrorDataReceived += (_, _) => { };
            hub.BeginOutputReadLine();
            hub.BeginErrorReadLine();
            try
            {
                SonglessHub.RuntimeInfo? running = null;
                for (var i = 0; i < 300 && (running = SonglessHub.ReadRuntimeInfo(_folder.Path)) is null; i++) await Task.Delay(100);
                var url = new Uri($"http://127.0.0.1:{running!.Port}");
                if (credentials is null)
                {
                    var (_, said) = await HubProcess.RunAsync(null, "pair", "--data", _folder.Path);
                    // With the zone of the machine the hub runs on.
                    var pair = Regex.Match(said, @"Pairing code: (.+?)   .*valid until \d\d:\d\d:\d\d [+-]\d\d:\d\d\)");
                    Assert.True(pair.Success, said);
                    credentials = await HubPairing.PairAsync(url, pair.Groups[1].Value, new DeviceInfo { Name = "Phone", Kind = DeviceKinds.IPhone });
                    (_, said) = await HubProcess.RunAsync(null, "devices", "--data", _folder.Path);
                    Assert.Matches(@"\(last seen \d{4}-\d\d-\d\d \d\d:\d\d [+-]\d\d:\d\d\)", said);
                }
                await using var client = new HubClient(credentials with { HubUrl = url }, new HubClientOptions());
                client.Start();
                await client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(20));
                var page = await client.LibrarySyncAsync(0);
                Assert.Equal(Enumerable.Range(1, round - 1).Select(n => $"r{n}"), page.Records.Select(r => r.Id));
                Assert.Equal(library ??= page.Library, page.Library);
                Assert.Equal(round, (await client.LibraryPutAsync([Record($"r{round}", Now)])).Revision);
            }
            finally
            {
                hub.Kill(entireProcessTree: true);
                await hub.WaitForExitAsync();
            }
        }
    }
}
