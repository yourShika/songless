using System.Text.Json;
using Songless.Hub.Protocol;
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
}
