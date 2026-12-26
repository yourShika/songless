using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Songless.Hub.Client;
using Songless.Hub.Hosting;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using Songless.Hub.Tests.Support;
using Xunit.Abstractions;

namespace Songless.Hub.Tests;

/// <summary>How much goes into one message, by what the line carried (the same cases as the iPhone's, LinePaceTests.swift).</summary>
public sealed class LinePaceTests
{
    private static readonly JsonElement Fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "hub-line-pace.json"))).RootElement;

    [Fact]
    public void The_numbers_are_the_shared_ones()
    {
        var numbers = Fixture.GetProperty("numbers").Deserialize<Dictionary<string, long>>()!;
        Assert.Equal(numbers, new Dictionary<string, long>
        {
            ["fullPage"] = LinePace.FullPage, ["fullPut"] = LinePace.FullPut, ["least"] = LinePace.Least, ["quickMs"] = LinePace.QuickMs,
            ["slowMs"] = LinePace.SlowMs, ["aimMs"] = LinePace.AimMs, ["faultMs"] = LinePace.FaultMs, ["mostPatience"] = LinePace.MostPatience,
            ["bytesPerSecond"] = LinePace.BytesPerSecond,
        });
        Assert.Equal(LibraryStore.PageBytes, LinePace.FullPage);
        Assert.Equal(LibraryStore.LeastPageBytes, LinePace.Least);
    }

    [Fact]
    public void It_follows_the_line()
    {
        foreach (var test in Fixture.GetProperty("cases").EnumerateArray())
        {
            var pace = new LinePace();
            var at = 0;
            foreach (var step in test.GetProperty("steps").EnumerateArray())
            {
                var ms = step.GetProperty("ms").GetInt64();
                switch (step.GetProperty("did").GetString())
                {
                    case "page": pace.PageCame(step.GetProperty("bytes").GetInt32(), step.GetProperty("records").GetInt32(), ms); break;
                    case "put": pace.PutCame(step.GetProperty("bytes").GetInt32(), ms); break;
                    case "pageFailed": pace.PageFailed(ms); break;
                    case "putFailed": pace.PutFailed(ms); break;
                    case var other: Assert.Fail(other); break;
                }
                var limit = pace.Ask(byBytes: false);
                Assert.Null(limit.MaxBytes);
                var now = JsonSerializer.Serialize(new { page = pace.Page, put = pace.Put, patience = pace.Patience, slow = pace.IsSlow, limit = limit.Limit });
                Assert.Equal((test.GetProperty("name").GetString(), at++, JsonSerializer.Serialize(step.GetProperty("after").Deserialize<JsonElement>()).Replace(" ", "")), (test.GetProperty("name").GetString(), at - 1, now));
                Assert.Equal((pace.Page == LinePace.FullPage ? null : pace.Page, (int?)null), pace.Ask(byBytes: true));
            }
        }
    }

    [Fact]
    public void It_waits_for_what_may_be_under_way()
    {
        foreach (var test in Fixture.GetProperty("quiet").GetProperty("cases").EnumerateArray())
        {
            long Of(string name) => test.GetProperty(name).GetInt64();
            var pace = new LinePace();
            for (var i = 0; i < Of("failures"); i++) pace.PutFailed(60_000);
            Assert.Equal((test.GetRawText(), Of("ms")), (test.GetRawText(), pace.QuietMs(Of("usualMs"), Of("bytes"))));
        }
    }

    [Fact]
    public void A_fast_line_reads_the_largest_library_in_one_page_more_than_before()
    {
        using var folder = new TempFolder();
        var store = LibraryStore.Open(folder.Path, SlowRecords.Now);
        for (var i = 0; store.Bytes < LibraryStore.MaxBytes - 500 * 5000; i += 500)
            store.Apply(Enumerable.Range(i, 500).Select(n => SlowRecords.Make($"r{n}", 4000)), "pc", SlowRecords.Now);

        int Pages(LinePace? pace)
        {
            var pages = 0;
            for (var since = 0L; ; pages++)
            {
                var page = store.Since(since, LibraryStore.DefaultSyncLimit, pace?.Ask(byBytes: true).MaxBytes ?? LibraryStore.PageBytes);
                pace?.PageCame(page.Records.Sum(r => 4000), page.Records.Count, 100);
                since = page.Revision;
                if (!page.More) return pages + 1;
            }
        }
        var before = Pages(null);
        Assert.InRange(before, 80, 100);
        Assert.InRange(Pages(new LinePace()), before, before + 1);
    }
}

internal static class SlowRecords
{
    public static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>A record whose data is so many bytes long.</summary>
    public static LibraryRecord Make(string id, int bytes) => new()
    {
        Collection = "folder", Id = id, UpdatedAt = Now, Data = JsonDocument.Parse($$"""{"a":"{{new string('x', bytes - 8)}}"}""").RootElement.Clone(),
    };

    /// <summary>What a phone away from home has to catch up with: many small ones, some with covers, and the largest there can be.</summary>
    public static List<LibraryRecord> Library() =>
    [
        .. Enumerable.Range(0, 300).Select(n => Make($"small{n}", 400)),
        .. Enumerable.Range(0, 2).Select(n => Make($"cover{n}", 100_000)),
        Make("largest", LibraryStore.MaxRecordBytes),
        .. Enumerable.Range(0, 100).Select(n => Make($"last{n}", 400)),
    ];

    public static string Report(SlowLine line, List<string> said, TimeSpan took)
    {
        lock (said)
            return $"{took.TotalSeconds:0.0} s at {SlowLine.Speed} times the real speed, {line.Connections} connection(s), {line.Up / 1024} KiB up, {line.Down / 1024} KiB down\n{string.Join('\n', said)}";
    }
}

/// <summary>A phone on 64 kbit/s, over the real hub and the real client: from the hub.</summary>
public sealed class SlowLineDownTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Everything_comes_over_64_kbits_with_one_connection()
    {
        using var folder = new TempFolder();
        await using var hub = await SonglessHub.StartAsync(SlowLine.Hub(folder.Path));
        using var line = new SlowLine(hub.Port, SlowLine.Thin);
        var pc = await HubPairing.PairAsync(new Uri($"http://127.0.0.1:{hub.Port}"), hub.CreatePairingCode().Code, new DeviceInfo { Name = "PC", Kind = DeviceKinds.Pc });
        await using var fast = new HubClient(pc, line.Client());
        fast.Start();
        await fast.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var library = SlowRecords.Library();
        foreach (var part in library.Chunk(200)) await fast.LibraryPutAsync(part);

        var said = new List<string>();
        await using var phone = await line.PhoneAsync(hub, said);
        var changed = new HashSet<string>();
        phone.LibraryChanged += change =>
        {
            lock (changed) changed.UnionWith(change.Records.Select(r => r.Id));
        };
        var started = System.Diagnostics.Stopwatch.StartNew();
        var got = new List<string>();
        var pages = new List<int>();
        for (var since = 0L; ;)
        {
            var page = await phone.LibrarySyncAsync(since).WaitAsync(SlowLine.Real(400));
            got.AddRange(page.Records.Select(r => r.Id));
            pages.Add(page.Records.Sum(r => LibraryStore.DataBytes(r.Data!.Value)));
            since = page.Revision;
            if (!page.More) break;
        }
        output.WriteLine($"pages: {string.Join(", ", pages)}\n{SlowRecords.Report(line, said, started.Elapsed)}");
        Assert.Equal(library.Select(r => r.Id), got);
        Assert.Equal(1, line.Connections);
        // Nothing went down the line twice.
        Assert.InRange(line.Down, pages.Sum(), pages.Sum() * 1.3);

        // What another device does meanwhile comes in pieces the line carries too.
        await fast.LibraryPutAsync([.. Enumerable.Range(0, 8).Select(n => SlowRecords.Make($"new{n}", 30_000))]);
        await phone.LibrarySyncAsync(long.MaxValue / 2, limit: 1).WaitAsync(SlowLine.Real(200));
        lock (changed) Assert.Equal(8, changed.Count(id => id.StartsWith("new", StringComparison.Ordinal)));
        Assert.Equal(1, line.Connections);
    }
}

/// <summary>And to the hub.</summary>
public class SlowLineUpTests(ITestOutputHelper output)
{
    /// <summary>What the line takes from the client at once (<see cref="SlowLine"/>).</summary>
    protected virtual int Taken => 4 * 1024;

    [Fact]
    public async Task Everything_gets_out_over_64_kbits_with_one_connection()
    {
        using var folder = new TempFolder();
        await using var hub = await SonglessHub.StartAsync(SlowLine.Hub(folder.Path));
        using var line = new SlowLine(hub.Port, SlowLine.Thin, Taken);
        var said = new List<string>();
        await using var phone = await line.PhoneAsync(hub, said);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var library = SlowRecords.Library();
        var puts = new List<int>();
        for (var from = 0; from < library.Count;)
        {
            var put = new List<LibraryRecord>();
            var bytes = 0;
            foreach (var record in library.Skip(from))
            {
                var size = LibraryStore.DataBytes(record.Data!.Value) + 120;
                if (put.Count > 0 && bytes + size > phone.PutBytes) break;
                put.Add(record);
                bytes += size;
            }
            Assert.Equal(put.Count, (await phone.LibraryPutAsync(put).WaitAsync(SlowLine.Real(400))).Applied);
            puts.Add(bytes);
            from += put.Count;
        }
        output.WriteLine($"puts: {string.Join(", ", puts)}\n{SlowRecords.Report(line, said, started.Elapsed)}");
        Assert.Equal(1, line.Connections);
        Assert.InRange(line.Up, puts.Sum() / 1.3, puts.Sum() * 1.3);
    }

    [Fact]
    public async Task A_dead_line_is_noticed_while_a_put_is_on_its_way()
    {
        using var folder = new TempFolder();
        await using var hub = await SonglessHub.StartAsync(SlowLine.Hub(folder.Path));
        using var line = new SlowLine(hub.Port, SlowLine.Thin, Taken);
        await using var phone = await line.PhoneAsync(hub, []);
        var put = phone.LibraryPutAsync([SlowRecords.Make("a", 500_000)]);
        await Task.Delay(SlowLine.Real(5));
        line.Die();
        var started = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<HubException>(() => put.WaitAsync(SlowLine.Real(150)));
        output.WriteLine($"noticed after {started.Elapsed.TotalSeconds * SlowLine.Speed:0} s of real time");
    }
}

/// <summary>The same when the client's system takes whole messages at once: nothing tells how far they are.</summary>
public sealed class SlowLineUpUnseenTests(ITestOutputHelper output) : SlowLineUpTests(output)
{
    protected override int Taken => 4 * 1024 * 1024;
}

/// <summary>What the hub makes of a message that comes in slowly.</summary>
public sealed class SlowMessageTests
{
    /// <summary>The other side says what the test tells it to, in as many pieces.</summary>
    private sealed class ToldSocket : WebSocket
    {
        private readonly System.Threading.Channels.Channel<(byte[] Bytes, bool Last)> _said = System.Threading.Channels.Channel.CreateUnbounded<(byte[], bool)>();
        private TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() => _said.Writer.TryWrite(([], true));
        public override void Dispose() => Abort();
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            Volatile.Read(ref _asked).TrySetResult();
            var (bytes, last) = await _said.Reader.ReadAsync(cancellationToken);
            if (bytes.Length == 0) throw new WebSocketException("gone");
            bytes.CopyTo(buffer.AsSpan());
            return new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, last);
        }
        /// <summary>Done once the hub has read it and asks for more.</summary>
        public async Task SayAsync(byte[] bytes, bool last)
        {
            await Volatile.Read(ref _asked).Task;
            var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _asked, asked);
            _said.Writer.TryWrite((bytes, last));
            await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private static async Task<bool> StaysAsync(int bytesEvery40Seconds, int times)
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone", DeviceKinds.IPhone);
        var socket = new ToldSocket();
        var peer = new WebSocketPeer(socket);
        phone.Session.LastMessageAt = hub.Engine.Now;
        var run = peer.RunAsync(hub.Engine, phone.Session, CancellationToken.None);
        for (var i = 0; i < times; i++)
        {
            hub.Time.Advance(TimeSpan.FromSeconds(40));
            for (var left = bytesEvery40Seconds; left > 0; left -= 16 * 1024) await socket.SayAsync(new byte[Math.Min(left, 16 * 1024)], last: false);
            hub.Engine.Sweep();
            if (phone.Peer.CloseCode is { } code)
            {
                Assert.Equal(CloseCodes.PresenceTimeout, code);
                peer.Abort();
                await run;
                return false;
            }
        }
        peer.Abort();
        await run;
        return true;
    }

    [Fact]
    public async Task A_long_message_on_its_way_is_a_sign_of_life() => Assert.True(await StaysAsync(64 * 1024, 10));

    [Fact]
    public async Task Single_bytes_are_not() => Assert.False(await StaysAsync(100, 10));

    [Fact]
    public async Task A_page_and_what_changes_after_it_keep_to_the_size_asked_for()
    {
        using var hub = new EngineHarness();
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var phone = await hub.ConnectAsync("Phone", DeviceKinds.IPhone);
        var old = await hub.ConnectAsync("Old", DeviceKinds.IPhone);
        LibraryPutData Records(string id, int count) => new() { Records = [.. Enumerable.Range(0, count).Select(n => SlowRecords.Make(id + n, 5000) with { UpdatedAt = hub.Engine.Now })] };
        pc.Send(MessageTypes.LibraryPut, Records("a", 40), "p1");
        await pc.ReplyAsync("p1");

        async Task<int> CountAsync(FakeDevice device, int? maxBytes)
        {
            var id = Guid.NewGuid().ToString("N");
            device.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = 0, MaxBytes = maxBytes }, id);
            return (await device.ReplyAsync(id)).DataAs<LibrarySyncResult>()!.Records.Count;
        }
        Assert.Equal(40, await CountAsync(old, null));
        Assert.Equal(40, await CountAsync(phone, int.MaxValue));
        Assert.InRange(await CountAsync(phone, 50_000), 8, 10);
        // Nonsense is the least there is, not nothing.
        Assert.InRange(await CountAsync(phone, -1), 2, 3);

        phone.Peer.Drain();
        old.Peer.Drain();
        pc.Send(MessageTypes.LibraryPut, Records("b", 9), "p2");
        await pc.ReplyAsync("p2");
        List<int> Pieces(FakeDevice device) => [.. device.Peer.Drain().Where(m => m.Type == MessageTypes.LibraryChanged).Select(m => m.DataAs<LibraryChangedData>()!.Records.Count)];
        Assert.Equal([9], Pieces(old));
        var pieces = Pieces(phone);
        Assert.Equal(9, pieces.Sum());
        Assert.All(pieces, count => Assert.InRange(count, 1, 3));
    }

    [Fact]
    public async Task A_large_message_is_told_of_right_before_it_to_who_asked_for_small_pages()
    {
        using var hub = new EngineHarness();
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc);
        var phone = await hub.ConnectAsync("Phone", DeviceKinds.IPhone);
        var old = await hub.ConnectAsync("Old", DeviceKinds.IPhone);
        LibraryPutData Record(string id, int bytes) => new() { Records = [SlowRecords.Make(id, bytes) with { UpdatedAt = hub.Engine.Now }] };
        pc.Send(MessageTypes.LibraryPut, Record("a", LibraryStore.MaxRecordBytes), "p1");
        await pc.ReplyAsync("p1");
        pc.Send(MessageTypes.LibraryPut, Record("b", 40_000), "p2");
        await pc.ReplyAsync("p2");
        phone.Peer.Drain();
        old.Peer.Drain();

        List<Envelope> Sync(FakeDevice device, long since, int? maxBytes)
        {
            device.Send(MessageTypes.LibrarySync, new LibrarySyncData { Since = since, MaxBytes = maxBytes }, "s");
            return device.Peer.Drain();
        }
        void Told(List<Envelope> messages, string type)
        {
            Assert.Equal([MessageTypes.LibraryComing, type], messages.Select(m => m.Type));
            var real = System.Text.Encoding.UTF8.GetByteCount(messages[1].ToJson());
            Assert.InRange(messages[0].DataAs<LibraryComingData>()!.Bytes, real - 300, real + 300);
        }
        Assert.Equal([MessageTypes.Ok], Sync(old, 0, null).Select(m => m.Type));
        Told(Sync(phone, 0, 16 * 1024), MessageTypes.Ok);
        // The small one after it isn't worth a word.
        Assert.Equal([MessageTypes.Ok], Sync(phone, 1, 16 * 1024).Select(m => m.Type));

        pc.Send(MessageTypes.LibraryPut, Record("c", LibraryStore.MaxRecordBytes), "p3");
        await pc.ReplyAsync("p3");
        Told(phone.Peer.Drain(), MessageTypes.LibraryChanged);
        Assert.Equal([MessageTypes.LibraryChanged], old.Peer.Drain().Select(m => m.Type));
    }

    [Fact]
    public void Changes_go_out_in_a_few_sizes_only()
    {
        Assert.Equal([16, 16, 32, 128, 512, 768, 768], new[] { 1, 20, 32, 192, 700, 768, 5000 }.Select(k => LibraryStore.PieceBytes(k * 1024) / 1024));
    }
}
