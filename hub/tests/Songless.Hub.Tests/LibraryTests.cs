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
}
