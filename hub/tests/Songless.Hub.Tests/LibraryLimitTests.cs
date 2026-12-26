using System.Text;
using System.Text.Json;
using Songless.Hub.Client;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>How large the shared library gets, and how far ahead a record may be dated (PROTOCOL.md section 7a).</summary>
public class LibraryLimitTests
{
    private const long Now = 1_800_000_000_000, Year3000 = 32_503_680_000_000;

    private static JsonElement Json(string text) => JsonElement.Parse(Encoding.UTF8.GetBytes(text));
    private static LibraryRecord Record(string id, long updatedAt, string? data, string collection = "folder") =>
        new() { Collection = collection, Id = id, UpdatedAt = updatedAt, Deleted = data is null, Data = data is null ? null : Json(data) };

    // ---- dates

    [Fact]
    public void Dates_far_ahead_are_limited()
    {
        using var folder = new TempFolder();
        var library = LibraryStore.Open(folder.Path, Now);
        const long latest = Now + LibraryStore.MaxAhead;
        var applied = library.Apply(
        [
            Record("p", Year3000, $$"""{"title":"A","updated":{{Year3000}},"base":5}""", "mix"), Record("q", Year3000, null, "mix"),
            Record("inside", Now, $$"""{"title":"B","updated":{{Year3000}}.0}""", "mix"), Record("s", Year3000, """{"x":1}"""),
            Record("play", Year3000, """{"track":{"id":"x"}}""", "play"), Record("soon", Now + 9 * 60_000, $$"""{"updated":{{Now + 9 * 60_000}}}""", "mix"),
        ], "d", Now);
        Assert.Equal([latest, latest, Now, latest, Year3000, Now + 9 * 60_000], applied.Select(r => r.UpdatedAt));
        Assert.Equal((latest, 5, "A"), (applied[0].Data!.Value.GetProperty("updated").GetInt64(), applied[0].Data!.Value.GetProperty("base").GetInt64(), applied[0].Data!.Value.GetProperty("title").GetString()));
        Assert.Equal(Now, applied[2].Data!.Value.GetProperty("updated").GetInt64());
        Assert.Equal(Now + 9 * 60_000, applied[5].Data!.Value.GetProperty("updated").GetInt64());
        // So the owner's next change wins again soon, and a repeat changes nothing.
        Assert.Empty(library.Apply([Record("q", Year3000, null, "mix")], "d", Now));
        Assert.Single(library.Apply([Record("q", latest + 1000, """{"title":"back"}""", "mix")], "d", latest + 1000));
    }

    [Fact]
    public void A_version_from_before_the_limit_can_still_be_changed()
    {
        using var folder = new TempFolder();
        LibraryStore.Write(folder[LibraryStore.FileName], new LibraryFile
        {
            Id = "x", Revision = 1, Records = [StoredRecord.From(Record("p", Year3000, """{"title":"A"}""", "mix") with { Revision = 1 })],
        });
        var library = LibraryStore.Open(folder.Path, Now);
        Assert.Empty(library.Apply([Record("p", Now, """{"title":"B"}""", "mix")], "d", Now));
        // A device dates its change after the version it has.
        var change = Assert.Single(library.Apply([Record("p", Year3000 + 1000, $$"""{"title":"B","updated":{{Year3000 + 1000}}}""", "mix")], "d", Now));
        Assert.Equal((Year3000 + 1000, Year3000 + 1000), (change.UpdatedAt, change.Data!.Value.GetProperty("updated").GetInt64()));
        Assert.Equal(Year3000 + 2000, Assert.Single(library.Apply([Record("p", Year3000 * 2, null, "mix")], "d", Now)).UpdatedAt);
    }

    // ---- what can't be sent again

    [Theory]
    [InlineData("""{"t":"\ud83d"}""")]
    [InlineData("""{"t":"\uDE00 x"}""")]
    [InlineData("""{"\ud83d":1}""")]
    [InlineData("""[{"a":["\ud83d\ud83d"]}]""")]
    public async Task Half_a_character_is_refused(string data)
    {
        using var hub = new EngineHarness(o => o.InternetUrl = new Uri("https://songless.example.org"));
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(HubDoor.Internet, id, token);
        async Task<Envelope> Put(string text)
        {
            hub.Engine.Handle(phone.Session, $$$"""{"type":"library.put","id":"p","data":{"records":[{"collection":"mix","id":"x","updatedAt":5,"data":{{{text}}}}]}}""");
            return await phone.ReplyAsync("p");
        }
        Assert.Equal(ErrorCodes.BadRequest, (await Put(data)).Data<ErrorData>().Code);
        // A whole one goes, escaped or not, and what is stored gets out again.
        Assert.Equal(1, (await Put("""{"t":"\ud83d\ude00 😀 \u00e4","\u0061":"\\ud83d"}""")).Data<LibraryPutResult>().Applied);
        phone.Send(MessageTypes.LibrarySync, new LibrarySyncData(), "s");
        var record = Assert.Single((await phone.ReplyAsync("s")).Data<LibrarySyncResult>().Records);
        Assert.Equal("😀 😀 ä", record.Data!.Value.GetProperty("t").GetString());
        Assert.Equal("\\ud83d", record.Data!.Value.GetProperty("a").GetString());
    }

    /// <summary>A file that has one already doesn't end every device's sync.</summary>
    [Fact]
    public async Task A_stored_record_that_cant_be_sent_is_left_out()
    {
        using var hub = new EngineHarness();
        hub.Engine.Shutdown();
        LibraryStore.Write(Path.Combine(hub.Directory, LibraryStore.FileName), new LibraryFile
        {
            Id = "x", Revision = 3,
            Records = [.. new[] { """{"a":1}""", """{"t":"\ud83d"}""", """{"b":2}""" }.Select((data, i) => StoredRecord.From(Record($"r{i}", Now, data) with { Revision = i + 1 }))],
        });
        hub.Restart();
        var phone = await hub.ConnectAsync();
        phone.Send(MessageTypes.LibrarySync, new LibrarySyncData(), "s");
        var synced = (await phone.ReplyAsync("s")).Data<LibrarySyncResult>();
        Assert.Equal((3, "x"), (synced.Revision, synced.Library));
        Assert.Equal(["r0", "r2"], synced.Records.Select(r => r.Id));
        Assert.Contains(hub.Log.Lines, l => l.StartsWith("Left 1 damaged record", StringComparison.Ordinal));
        // Said once: the file is written without it.
        hub.Engine.Shutdown();
        Assert.Equal(0, LibraryStore.Read(Path.Combine(hub.Directory, LibraryStore.FileName)).Skipped);
    }

    // ---- size

    private const int PerRecord = 100_000;
    /// <summary>Many small values: what takes the most memory for its bytes.</summary>
    private static readonly string Small = "[" + string.Join(',', Enumerable.Repeat("1", PerRecord / 2)) + "]";

    private static LibraryStore Filled(string directory)
    {
        var library = LibraryStore.Open(directory, Now);
        for (var i = 0; ; i++)
        {
            var record = Record($"r{i}", Now, Small);
            if (!library.HasRoomFor([record], Now)) return library;
            Assert.Single(library.Apply([record], "d", Now));
        }
    }

    [Fact]
    public async Task A_full_library_refuses_more_and_takes_less()
    {
        using var hub = new EngineHarness();
        hub.Engine.Shutdown();
        Filled(hub.Directory).Save();
        hub.Restart();
        var phone = await hub.ConnectAsync();
        async Task<Envelope> Put(params LibraryRecord[] records)
        {
            phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [.. records] }, "p");
            return await phone.ReplyAsync("p");
        }
        var bytes = hub.Engine.Status(null).LibraryBytes;
        Assert.InRange(bytes, LibraryStore.MaxBytes - PerRecord - 1000, LibraryStore.MaxBytes);
        // The whole put is refused, also what would have fit.
        var refused = await Put(Record("small", Now, """{"a":1}"""), Record("new", Now, Small));
        Assert.Equal(ErrorCodes.LibraryFull, refused.Data<ErrorData>().Code);
        Assert.Equal(bytes, hub.Engine.Status(null).LibraryBytes);
        Assert.Null(phone.Peer.CloseCode);
        // The same size again, a smaller one and a removal go.
        Assert.Equal(1, (await Put(Record("r0", Now + 1000, Small))).Data<LibraryPutResult>().Applied);
        Assert.Equal(2, (await Put(Record("r1", Now + 1000, "[1]"), Record("r2", Now + 1000, null))).Data<LibraryPutResult>().Applied);
        Assert.Equal(1, (await Put(Record("new", Now, Small))).Data<LibraryPutResult>().Applied);
        Assert.Single(hub.Log.Lines, l => l.StartsWith("The library has", StringComparison.Ordinal));
        // Removals of what was never there always go, and don't pile up.
        for (var i = 0; i < 20; i++) await Put([.. Enumerable.Range(0, 500).Select(n => Record($"never{i}-{n}", Now, null))]);
        Assert.True(hub.Engine.Status(null).LibraryBytes <= LibraryStore.MaxBytes);
    }

    [Fact]
    public void The_size_is_the_same_after_a_restart()
    {
        using var folder = new TempFolder();
        var library = LibraryStore.Open(folder.Path, Now);
        library.Apply([Record("a", 5, """{ "name" : "ä", "n":1.50 }"""), Record("b", 5, "[1,2]"), Record("b", 6, null), Record("c", 5, "[1]")], "d", Now);
        library.Save();
        var again = LibraryStore.Open(folder.Path, Now);
        Assert.Equal((library.Bytes, 3), (again.Bytes, again.Count));
        Assert.Equal(library.Since(0, 100).Records.Select(r => r.Data?.GetRawText()), again.Since(0, 100).Records.Select(r => r.Data?.GetRawText()));
    }

    /// <summary>What the container leaves .NET of its 1 GiB. A library that couldn't be loaded would start the hub over and over.</summary>
    [Fact]
    public async Task A_full_library_fits_the_container()
    {
        using var folder = new TempFolder();
        long bytes;
        {
            var library = Filled(folder.Path);
            library.Save();
            bytes = library.Bytes;
        }
        using var process = HubProcess.Start(["run", "--data", folder.Path, "--port", "0", "--bind", "127.0.0.1", "--no-mdns", "--no-party", "--backup-dir", folder["backups"]],
            new() { ["DOTNET_GCHeapHardLimit"] = "0x30000000", ["DOTNET_gcServer"] = "0" });
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { lock (output) output.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        string Said()
        {
            lock (output) return output.ToString();
        }
        async Task Until(Func<bool> condition, string what)
        {
            for (var i = 0; i < 600 && !condition(); i++)
            {
                Assert.False(process.HasExited, $"the hub is gone: {what}\n{Said()}");
                await Task.Delay(100);
            }
            Assert.True(condition(), $"{what}\n{Said()}");
        }
        try
        {
            await Until(() => File.Exists(folder["runtime.json"]), "it never started");
            Assert.Equal(0, (await HubProcess.RunAsync("made-up-password-1", "user", "add", "anna", "--data", folder.Path)).Exit);
            var url = new Uri($"http://127.0.0.1:{SonglessHub.ReadRuntimeInfo(folder.Path)!.Port}");
            var credentials = await HubSignIn.SignInAsync(await HubSignIn.FindAsync(url.ToString()), "anna", "made-up-password-1", new DeviceInfo { Name = "Phone", Kind = DeviceKinds.IPhone });
            await using var client = new HubClient(credentials, new HubClientOptions());
            client.Start();
            await client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(20));

            // A device that is new here reads all of it, a change saves all of it, and so does a backup.
            var read = 0;
            for (var since = 0L; ;)
            {
                var page = await client.LibrarySyncAsync(since);
                read += page.Records.Count;
                since = page.Revision;
                if (!page.More) break;
            }
            Assert.True(read > 600);
            Assert.Equal(ErrorCodes.LibraryFull, (await Assert.ThrowsAsync<HubException>(() => client.LibraryPutAsync([Record("new", Now, Small)]))).Code);
            var before = File.GetLastWriteTimeUtc(folder[LibraryStore.FileName]);
            await client.LibraryPutAsync([Record("r0", Now + 1000, Small.Replace('1', '2'))]);
            await Until(() => File.GetLastWriteTimeUtc(folder[LibraryStore.FileName]) != before, "it never saved");
            var (exit, said) = await HubProcess.RunAsync(null, "backup", "--data", folder.Path);
            Assert.True(exit == 0, said + Said());
            await client.PingAsync();
            Assert.False(process.HasExited, Said());
            Assert.DoesNotContain("OutOfMemory", Said());
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
        var again = LibraryStore.Open(folder.Path, Now);
        Assert.Equal(bytes, again.Bytes);
        var changed = LibraryStore.Read(folder[LibraryStore.FileName]).Records.Single(r => r.Id == "r0").Data!;
        Assert.Equal("[2,2,"u8.ToArray(), changed[..5]);
    }
}
