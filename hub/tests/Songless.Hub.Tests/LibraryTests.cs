using System.Text.Json;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>Shared records: put, fan-out, newest wins, removals, paging and keeping them over a restart.</summary>
public class LibraryTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static LibraryRecord Mix(string id, long at, string title, bool deleted = false) => new()
    {
        Collection = "mix",
        Id = id,
        UpdatedAt = at,
        Deleted = deleted,
        Data = deleted ? null : Json($$"""{"title":"{{title}}","tracks":[]}"""),
    };

    [Fact]
    public async Task Welcome_names_the_library_feature()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        Assert.Contains(HubFeatures.Library, phone.Welcome!.Features);
    }

    [Fact]
    public async Task A_put_reaches_the_other_devices_and_a_later_sync()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Peer.Drain();

        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Mix("a", 1000, "Road Trip")] }, "p");
        var put = (await phone.ReplyAsync("p")).Data<LibraryPutResult>();
        Assert.Equal(1, put.Applied);
        Assert.Equal(1, put.Revision);
        var changed = (await pc.NextAsync(MessageTypes.LibraryChanged)).Data<LibraryChangedData>();
        Assert.Equal("Road Trip", changed.Records.Single().Data!.Value.GetProperty("title").GetString());
        Assert.Equal(phone.Id, changed.Records.Single().DeviceId);
        Assert.DoesNotContain(phone.Peer.Drain(), m => m.Type == MessageTypes.LibraryChanged); // not echoed

        var laptop = await hub.ConnectAsync("Laptop", DeviceKinds.Pc);
        laptop.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 0 }, "s");
        var sync = (await laptop.ReplyAsync("s")).Data<LibrarySyncResult>();
        Assert.Single(sync.Records);
        Assert.Equal(1, sync.Revision);
        Assert.False(sync.More);
    }

    [Fact]
    public async Task The_newest_change_wins_and_removals_are_kept()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);

        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Mix("a", 2000, "New")] }, "1");
        await phone.ReplyAsync("1");
        pc.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Mix("a", 1500, "Older")] }, "2");
        Assert.Equal(0, (await pc.ReplyAsync("2")).Data<LibraryPutResult>().Applied);

        pc.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Mix("a", 3000, "", deleted: true)] }, "3");
        Assert.Equal(1, (await pc.ReplyAsync("3")).Data<LibraryPutResult>().Applied);

        phone.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 1 }, "s");
        var record = (await phone.ReplyAsync("s")).Data<LibrarySyncResult>().Records.Single();
        Assert.True(record.Deleted);
        Assert.Null(record.Data);
    }

    [Fact]
    public async Task Sync_comes_in_pages_and_starts_over_past_the_hubs_counter()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        var records = Enumerable.Range(0, 300).Select(i => new LibraryRecord
        {
            Collection = "play", Id = $"t{i}", UpdatedAt = 1000 + i, Data = Json("""{"track":{"id":"x"}}"""),
        }).ToList();
        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = records }, "p");
        Assert.Equal(300, (await phone.ReplyAsync("p")).Data<LibraryPutResult>().Applied);

        phone.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 0, Limit = 200 }, "a");
        var first = (await phone.ReplyAsync("a")).Data<LibrarySyncResult>();
        Assert.Equal(200, first.Records.Count);
        Assert.True(first.More);
        phone.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = first.Revision, Limit = 200 }, "b");
        var second = (await phone.ReplyAsync("b")).Data<LibrarySyncResult>();
        Assert.Equal(100, second.Records.Count);
        Assert.False(second.More);
        Assert.Equal(300, second.Revision);

        phone.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 9999 }, "c");
        Assert.Equal(300, (await phone.ReplyAsync("c")).Data<LibrarySyncResult>().Records.Count);
    }

    [Theory]
    [InlineData("""{"collection":"","id":"a","updatedAt":1,"data":{}}""")]
    [InlineData("""{"collection":"mix","id":"","updatedAt":1,"data":{}}""")]
    [InlineData("""{"collection":"mix","id":"a","updatedAt":0,"data":{}}""")]
    [InlineData("""{"collection":"mix","id":"a","updatedAt":1}""")]
    [InlineData("""{"collection":"mix","id":"a","updatedAt":1,"data":"text"}""")]
    public async Task Bad_records_are_refused(string record)
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        phone.SendRaw($$$"""{"type":"library.put","id":"p","data":{"records":[{{{record}}}]}}""");
        Assert.Equal(ErrorCodes.BadRequest, (await phone.ReplyAsync("p")).Data<ErrorData>().Code);
    }

    [Fact]
    public async Task Records_are_kept_over_a_restart()
    {
        using var hub = new EngineHarness();
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(id, token);
        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Mix("a", 1000, "Kept")] }, "p");
        await phone.ReplyAsync("p");
        hub.Restart();
        var again = await hub.ConnectExistingAsync(id, token);
        again.Send(MessageTypes.LibrarySync, new LibrarySyncData(), "s");
        var sync = (await again.ReplyAsync("s")).Data<LibrarySyncResult>();
        Assert.Equal("Kept", sync.Records.Single().Data!.Value.GetProperty("title").GetString());
        Assert.Equal(1, sync.Revision);
    }

    private static LibraryRecord Play(string id, long second, bool deleted = false) => new()
    {
        Collection = LibraryRecords.Plays,
        Id = id,
        UpdatedAt = second * 1000 + 400,
        Deleted = deleted,
        Data = deleted ? null : Json("""{"track":{"id":"x"}}"""),
    };

    private static LibraryRecord Cleared(long second) => new()
    {
        Collection = LibraryRecords.Plays,
        Id = LibraryRecords.ClearedId,
        UpdatedAt = second * 1000,
        Data = Json($$"""{"before":{{second * 1000}}}"""),
    };

    private static async Task<List<string>> IdsAsync(FakeDevice device, string request)
    {
        device.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 0 }, request);
        return (await device.ReplyAsync(request)).Data<LibrarySyncResult>().Records.Select(r => r.Id).ToList();
    }

    [Fact]
    public async Task Clearing_the_statistics_drops_the_plays_on_the_hub_too()
    {
        using var hub = new EngineHarness();
        var (id, token) = hub.Pair();
        var phone = await hub.ConnectExistingAsync(id, token);
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.LibraryPut, new LibraryPutData
        {
            Records = [Play("a", 1000), Play("b", 5000), Play("removed", 2000, deleted: true), Play("later", 5001), Mix("m", 1000, "Stays")],
        }, "1");
        await phone.ReplyAsync("1");
        pc.Peer.Drain();

        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Cleared(5000)] }, "2");
        Assert.Equal(1, (await phone.ReplyAsync("2")).Data<LibraryPutResult>().Applied);
        // The other devices get the marker alone and clear their own statistics.
        Assert.Equal([LibraryRecords.ClearedId], (await pc.NextAsync(MessageTypes.LibraryChanged)).Data<LibraryChangedData>().Records.Select(r => r.Id));
        Assert.Equal(["later", "m", LibraryRecords.ClearedId], await IdsAsync(phone, "3"));

        // A device that was offline still sends a play from before, and an older clear.
        pc.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Play("c", 4000), Play("new", 6000), Cleared(3000)] }, "4");
        Assert.Equal(1, (await pc.ReplyAsync("4")).Data<LibraryPutResult>().Applied);
        Assert.Equal(["later", "m", LibraryRecords.ClearedId, "new"], await IdsAsync(phone, "5"));

        hub.Restart();
        var again = await hub.ConnectExistingAsync(id, token);
        again.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Play("a", 1000)] }, "6");
        Assert.Equal(0, (await again.ReplyAsync("6")).Data<LibraryPutResult>().Applied);
    }

    [Fact]
    public void A_clock_far_ahead_does_not_swallow_the_plays_to_come()
    {
        var directory = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = LibraryStore.Open(directory, now: 1_000_000);
            var applied = library.Apply([Play("a", 1000), Cleared(99_999_999)], "d", now: 2_000_000);
            // It goes to the other devices with the time limited to the hub's clock.
            Assert.Equal((2_060_000, 2_060_000), (applied[^1].UpdatedAt, applied[^1].Data!.Value.GetProperty("before").GetInt64()));
            Assert.Empty(library.Apply([Play("a", 1000), Play("c", 2060)], "d", now: 2_100_000));
            Assert.Single(library.Apply([Play("b", 3000)], "d", now: 3_000_000));
            Assert.Equal(2, library.Count);
            library.Save();
            // Nor after a restart, and a clear made later by a clock that is right still counts.
            library = LibraryStore.Open(directory, now: 4_000_000);
            Assert.Equal(2, library.Count);
            Assert.Single(library.Apply([Cleared(5000)], "d", now: 5_000_000));
            Assert.Equal(1, library.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Plays_dated_by_the_clock_that_is_ahead_go_one_by_one()
    {
        var directory = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // The clock of "pc" is two hours ahead: its last play and its clear.
            var library = LibraryStore.Open(directory, now: 10_000_000);
            library.Apply([Play("phone", 9000), Play("pc", 17_000)], "pc", now: 10_000_000);
            var applied = library.Apply([Cleared(17_300)], "pc", now: 10_100_000);
            Assert.Equal([(LibraryRecords.ClearedId, false), ("pc", true)], applied.Select(r => (r.Id, r.Deleted)));
            Assert.Equal(library.Revision, applied[^1].Revision);
            Assert.Single(library.Apply([Play("new", 10_500)], "phone", now: 10_500_000));
            Assert.Empty(library.Apply([Play("pc", 17_000)], "phone", now: 10_500_000));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_clear_stored_by_a_hub_from_before_is_limited_once()
    {
        var directory = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, LibraryStore.FileName), """
                {"version":1,"revision":2,"records":[
                {"collection":"play","id":"a","updatedAt":1000000,"deleted":false,"revision":1,"deviceId":"d","data":{"track":{"id":"x"}}},
                {"collection":"play","id":"cleared","updatedAt":500000000,"deleted":false,"revision":2,"deviceId":"d","data":{"before":500000000}}]}
                """);
            var library = LibraryStore.Open(directory, now: 2_000_000);
            Assert.Equal(1, library.Count);
            Assert.True(library.Dirty);
            library.Apply([Play("b", 3000)], "d", now: 3_000_000);
            library.Save();
            Assert.Equal(2, LibraryStore.Open(directory, now: 4_000_000).Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_library_keeps_its_id_until_its_file_is_lost()
    {
        var directory = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = LibraryStore.Open(directory, now: 1_000_000);
            var id = library.Since(0, 10).Library;
            Assert.False(string.IsNullOrEmpty(id));
            library.Apply([Play("a", 1000)], "d", now: 1_000_000);
            library.Save();
            Assert.Equal(id, LibraryStore.Open(directory, now: 1_000_000).Since(0, 10).Library);
            File.Delete(Path.Combine(directory, LibraryStore.FileName));
            Assert.NotEqual(id, LibraryStore.Open(directory, now: 1_000_000).Since(0, 10).Library);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Devices close the connection over a message of more than 1 MiB, and that is in bytes: a page of Japanese,
    /// Cyrillic or emoji titles is up to three times as long as its characters.</summary>
    [Theory]
    [InlineData("\u66f2")]
    [InlineData("\u0416")]
    [InlineData("\ud83c\udfb5")]
    [InlineData("a")]
    [InlineData("\\n")]
    public async Task Pages_stay_under_the_message_limit_in_any_script(string letter)
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var title = string.Concat(Enumerable.Repeat(letter, 30_000));
        for (var i = 0; i < 30; i += 5)
        {
            phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [.. Enumerable.Range(i, 5).Select(n => Mix($"m{n}", 1000 + n, title))] }, "p" + i);
            Assert.Equal(5, (await phone.ReplyAsync("p" + i)).Data<LibraryPutResult>().Applied);
        }

        pc.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 0 }, "s");
        Assert.False((await pc.ReplyAsync("s")).Data<LibrarySyncResult>().Records.Count == 0);
        Assert.All(pc.Peer.All, m => Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(m.ToJson()), 1, HubProtocol.MaxMessageBytes));
        Assert.Equal(30, pc.Peer.All.Where(m => m.Type == MessageTypes.LibraryChanged).Sum(m => m.Data<LibraryChangedData>().Records.Count));
    }

    /// <summary>A device keeps the revision it was told last and asks from there: one cut off between two pieces would never get the rest.</summary>
    [Fact]
    public async Task Each_piece_of_a_change_says_how_far_it_goes()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [.. Enumerable.Range(0, 250).Select(n => Mix($"m{n}", 1000 + n, "x"))] }, "p");
        Assert.Equal(250, (await phone.ReplyAsync("p")).Data<LibraryPutResult>().Revision);
        var pieces = pc.Peer.All.Where(m => m.Type == MessageTypes.LibraryChanged).Select(m => m.Data<LibraryChangedData>()).ToList();
        Assert.Equal([100L, 200L, 250L], pieces.Select(p => p.Revision));
        Assert.All(pieces, p => Assert.Equal(p.Revision, p.Records[^1].Revision));
    }

    [Fact]
    public async Task A_records_data_is_limited_in_bytes()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync();
        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Mix("a", 1000, new string('\u66f2', 200_000))] }, "p");
        Assert.Equal(ErrorCodes.BadRequest, (await phone.ReplyAsync("p")).Data<ErrorData>().Code);
        phone.Send(MessageTypes.LibraryPut, new LibraryPutData { Records = [Mix("a", 1000, new string('\u66f2', 170_000))] }, "q");
        Assert.Equal(1, (await phone.ReplyAsync("q")).Data<LibraryPutResult>().Applied);
    }

    [Fact]
    public void A_full_library_lets_removals_and_measurements_go_before_playlists()
    {
        var directory = Path.Combine(Path.GetTempPath(), "songless-hub-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = LibraryStore.Open(directory, now: 1_000_000);
            LibraryRecord Beats(int n) => new() { Collection = "beats", Id = $"b{n}", UpdatedAt = 1000, Data = Json("{}") };
            library.Apply([Mix("first", 1000, "First"), Mix("gone", 1000, "", deleted: true), Beats(1), Beats(2)], "d", now: 1_000_000);
            library.Apply(Enumerable.Range(0, LibraryStore.MaxRecords - 2).Select(n => Mix($"m{n}", 1000, "")), "d", now: 1_000_000);
            Assert.Equal(LibraryStore.MaxRecords, library.Count);
            Assert.Equal(["first", "b2"], library.Since(0, 2).Records.Select(r => r.Id));
            library.Apply([Mix("last", 1000, "")], "d", now: 1_000_000);
            Assert.Equal(["first", "m0"], library.Since(0, 2).Records.Select(r => r.Id));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
