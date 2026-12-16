using System.Security.Cryptography;
using Songless.Hub.Client;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>Downloaded songs from device to device (PROTOCOL.md section 7d). The giver's and the fetcher's cases are the
/// same as in Tests/SonglessHubKitTests/SongFilesTests.swift.</summary>
public sealed class SongFileTests : IDisposable
{
    private const string Song = "youtubeMusic:abc";
    private static readonly List<string> Formats = ["m4a", "mp3"];
    private readonly string _directory = Directory.CreateTempSubdirectory("songless-song-files").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // ---- the hub

    [Fact]
    public async Task TheHubPassesAPartOn()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, SongFiles.Gives);
        Assert.Contains(HubFeatures.SongFiles, phone.Welcome!.Features);

        phone.Send(MessageTypes.SongAsk, new SongAskData { Target = pc.Id, Song = Song, Formats = Formats, Offset = 5, Hash = "abc" }, "1");
        var asked = (await pc.NextAsync(MessageTypes.SongAsked)).DataAs<SongAskedData>()!;
        Assert.Equal((phone.Id, Song, 5L, "abc"), (asked.From, asked.Song, asked.Offset, asked.Hash));
        Assert.Equal(Formats, asked.Formats);
        pc.Send(MessageTypes.SongPart, new SongPartData { AskId = asked.AskId, Offset = 5, Size = 9, Hash = "abc", Format = "m4a", Data = "AAAA" });
        var part = (await phone.ReplyAsync("1")).DataAs<SongPartData>()!;
        Assert.Equal((5L, 9L, "AAAA"), (part.Offset, part.Size, part.Data));

        // Refused: the reason comes through.
        phone.Send(MessageTypes.SongAsk, new SongAskData { Target = pc.Id, Song = Song, Formats = Formats }, "2");
        asked = (await pc.NextAsync(MessageTypes.SongAsked)).DataAs<SongAskedData>()!;
        pc.Send(MessageTypes.SongPart, new SongPartData { AskId = asked.AskId, Reason = SongFileReasons.NotThere });
        Assert.Equal(SongFileReasons.NotThere, (await phone.ReplyAsync("2")).DataAs<ErrorData>()!.Reason);
    }

    [Fact]
    public async Task OnlyTheAskedDeviceAnswersAndOnlyOnesThatGiveAreAsked()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, SongFiles.Gives);
        var old = await hub.ConnectAsync("Old PC", DeviceKinds.Pc);
        void Ask(string target, string id, long offset = 0) => phone.Send(MessageTypes.SongAsk, new SongAskData { Target = target, Song = Song, Formats = Formats, Offset = offset }, id);

        Ask(old.Id, "old");
        Assert.Equal(SongFileReasons.Off, (await phone.ReplyAsync("old")).DataAs<ErrorData>()!.Reason);
        Assert.DoesNotContain(old.Peer.Drain(), m => m.Type == MessageTypes.SongAsked);
        Ask(phone.Id, "self");
        Assert.Equal(ErrorCodes.TargetIsSelf, (await phone.ReplyAsync("self")).DataAs<ErrorData>()!.Code);
        Ask(pc.Id, "far", SongFiles.MaxBytes);
        Assert.Equal(ErrorCodes.BadRequest, (await phone.ReplyAsync("far")).DataAs<ErrorData>()!.Code);

        Ask(pc.Id, "1");
        var asked = (await pc.NextAsync(MessageTypes.SongAsked)).DataAs<SongAskedData>()!;
        old.Send(MessageTypes.SongPart, new SongPartData { AskId = asked.AskId, Data = "stolen" });
        pc.Send(MessageTypes.SongPart, new SongPartData { AskId = asked.AskId, Data = "right" });
        Assert.Equal("right", (await phone.ReplyAsync("1")).DataAs<SongPartData>()!.Data);

        // No more than four at a time.
        for (var i = 0; i < 5; i++) Ask(pc.Id, $"many{i}");
        Assert.Equal(SongFileReasons.Busy, (await phone.ReplyAsync("many4")).DataAs<ErrorData>()!.Reason);
    }

    [Fact]
    public async Task NobodyWaitsForever()
    {
        using var hub = new EngineHarness();
        var phone = await hub.ConnectAsync("Phone");
        var pc = await hub.ConnectAsync("PC", DeviceKinds.Pc, SongFiles.Gives);
        phone.Send(MessageTypes.SongAsk, new SongAskData { Target = pc.Id, Song = Song, Formats = Formats }, "late");
        hub.Time.Advance(hub.Options.CommandTimeout + TimeSpan.FromSeconds(1));
        hub.Engine.Sweep();
        Assert.Equal(ErrorCodes.Timeout, (await phone.ReplyAsync("late")).DataAs<ErrorData>()!.Code);

        phone.Send(MessageTypes.SongAsk, new SongAskData { Target = pc.Id, Song = Song, Formats = Formats }, "gone");
        pc.Disconnect();
        Assert.Equal(ErrorCodes.TargetOffline, (await phone.ReplyAsync("gone")).DataAs<ErrorData>()!.Code);
    }

    // ---- giving and fetching

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Bytes(int count, int seed = 1)
    {
        var bytes = new byte[count];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>The fetcher's question straight to a giver, as through the hub.</summary>
    private static Func<SongAskData, CancellationToken, Task<SongPartData>> Through(SongFileGiver giver, List<long>? asked = null) => async (ask, ct) =>
    {
        asked?.Add(ask.Offset);
        var part = await giver.AnswerAsync(new SongAskedData { Song = ask.Song, Formats = ask.Formats, Offset = ask.Offset, Hash = ask.Hash }, ct);
        return part.Reason is { } reason ? throw new HubException(ErrorCodes.CommandFailed, "no", reason) : part;
    };

    private Task<FetchedSong> FetchAsync(Func<SongAskData, CancellationToken, Task<SongPartData>> ask, string name = "got", IProgress<double>? progress = null) =>
        SongFileFetcher.FetchAsync(ask, "pc", Song, Formats, Path.Combine(_directory, name), progress, wait: (_, _) => Task.CompletedTask);

    [Fact]
    public async Task ASongComesWholeInParts()
    {
        var bytes = Bytes(SongFiles.PartBytes * 2 + 100);
        var source = new Track { Id = "xyz", Provider = "youtubeMusic", Title = "Copy" };
        var path = Write("song.m4a", bytes);
        var giver = new SongFileGiver(id => id == Song ? new GivenSong(path, "m4a", source, 201_500, -7.5) : null, () => true, () => 0);
        var asked = new List<long>();
        var got = await FetchAsync(Through(giver, asked));
        Assert.Equal(("m4a", (long)bytes.Length, "xyz", 201_500L, -7.5), (got.Format, got.Bytes, got.Source!.Id, got.DurationMs, got.LoudnessDb));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_directory, "got")));
        Assert.Equal([0, SongFiles.PartBytes, SongFiles.PartBytes * 2], asked);
    }

    [Fact]
    public async Task ALostConnectionGoesOnWhereItStopped()
    {
        var bytes = Bytes(SongFiles.PartBytes * 3);
        var path = Write("song.m4a", bytes);
        var inner = Through(new SongFileGiver(_ => new GivenSong(path, "m4a", null, null, null), () => true, () => 0));
        var asked = new List<long>();
        var got = await FetchAsync((ask, ct) =>
        {
            asked.Add(ask.Offset);
            return asked.Count is 2 or 3 ? throw new HubException(HubException.Disconnected, "gone") : inner(ask, ct);
        });
        Assert.Equal([0, SongFiles.PartBytes, SongFiles.PartBytes, SongFiles.PartBytes, SongFiles.PartBytes * 2], asked);
        Assert.Equal(bytes.Length, got.Bytes);

        // Not even the first part: at once the usual way.
        var tries = 0;
        var error = await Assert.ThrowsAsync<SongFileException>(() => FetchAsync((_, _) => { tries++; throw new HubException(ErrorCodes.TargetOffline, "off"); }));
        Assert.Equal((1, ErrorCodes.TargetOffline), (tries, error.Reason));
    }

    [Fact]
    public async Task WhatIsntTheSongIsThrownAway()
    {
        var path = Write("song.m4a", Bytes(SongFiles.PartBytes * 2));
        var inner = Through(new SongFileGiver(_ => new GivenSong(path, "m4a", null, null, null), () => true, () => 0));
        async Task Fails(Func<SongPartData, SongPartData> change, int at = 1)
        {
            var count = 0;
            await Assert.ThrowsAsync<SongFileException>(() => FetchAsync(async (ask, ct) => await inner(ask, ct) is var part && count++ == at ? change(part) : part));
            Assert.False(File.Exists(Path.Combine(_directory, "got")));
        }
        await Fails(p => p with { Offset = 0 });
        await Fails(p => p with { Size = p.Size + 1 });
        await Fails(p => p with { Hash = new string('0', 64) });
        await Fails(p => p with { Data = "%%%" });
        await Fails(p => p with { Data = "" });
        await Fails(p => p with { Data = Convert.ToBase64String(new byte[SongFiles.PartBytes]) });
        await Fails(p => p with { Format = "webm" }, at: 0);
        await Fails(p => p with { Size = SongFiles.MaxBytes + 1 }, at: 0);
        await Fails(p => p with { Hash = "" }, at: 0);
    }

    [Fact]
    public async Task ADeviceGivesOnlyWhatItMay()
    {
        var path = Write("song.webm", Bytes(100));
        var on = true;
        long now = 0;
        var format = "webm";
        var giver = new SongFileGiver(id => id == Song ? new GivenSong(path, format, null, null, null) : null, () => on, () => now);
        async Task<string?> Reason(string song = Song, long offset = 0, string? hash = null) =>
            (await giver.AnswerAsync(new SongAskedData { Song = song, Formats = Formats, Offset = offset, Hash = hash })).Reason;
        Assert.Equal(SongFileReasons.Format, await Reason());
        format = "m4a";
        Assert.Null(await Reason());
        Assert.Null(await Reason(hash: Convert.ToHexStringLower(SHA256.HashData(Bytes(100)))));
        Assert.Equal(SongFileReasons.Changed, await Reason(hash: new string('0', 64)));
        Assert.Equal(SongFileReasons.Changed, await Reason(offset: 100));
        Assert.Equal(SongFileReasons.NotThere, await Reason("youtubeMusic:other"));
        on = false;
        Assert.Equal(SongFileReasons.Off, await Reason());
        on = true;
        // Not faster than a home network takes it: the fetcher waits and gets the rest.
        var parts = 0;
        while (await Reason() is null) parts++;
        Assert.True(parts <= SongFileGiver.Burst);
        Assert.Equal(SongFileReasons.Busy, await Reason());
        now += 1000;
        Assert.Null(await Reason());
    }

    [Fact]
    public async Task AFileThatChangedMeanwhileStartsAgain()
    {
        var path = Write("song.m4a", Bytes(SongFiles.PartBytes * 2));
        var inner = Through(new SongFileGiver(_ => new GivenSong(path, "m4a", null, null, null), () => true, () => 0));
        var asked = new List<long>();
        await FetchAsync((ask, ct) =>
        {
            if (asked.Count == 1) Write("song.m4a", Bytes(SongFiles.PartBytes + 7, seed: 2));
            asked.Add(ask.Offset);
            return inner(ask, ct);
        });
        Assert.Equal([0, SongFiles.PartBytes, 0, SongFiles.PartBytes], asked);
        Assert.Equal(Bytes(SongFiles.PartBytes + 7, seed: 2), File.ReadAllBytes(Path.Combine(_directory, "got")));
    }

    /// <summary>Over the real hub, encrypted with its own certificate, between two clients.</summary>
    [Fact]
    public async Task OverARealHub()
    {
        await using var hub = await SonglessHub.StartAsync(new HubOptions
        {
            DataDirectory = Path.Combine(_directory, "hub"), Port = 0, BindAddress = "127.0.0.1", Tls = HubTlsMode.SelfSigned, Mdns = false, PairingCodeWhenEmpty = false,
        });
        var url = new Uri($"https://127.0.0.1:{hub.Port}");
        var bytes = Bytes(SongFiles.PartBytes + 1234);
        var path = Write("song.m4a", bytes);
        var giver = new SongFileGiver(id => id == Song ? new GivenSong(path, "m4a", null, null, null) : null, () => true);
        async Task<HubClient> Join(string name, string kind, HubClientOptions options)
        {
            options.Device = new DeviceInfo { Name = name, Kind = kind, Commands = options.SongHandler is null ? null : [SongFiles.Gives] };
            var client = new HubClient(await HubPairing.PairAsync(url, hub.CreatePairingCode().Code, options.Device, hub.Fingerprint), options);
            client.Start();
            await client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(10));
            return client;
        }
        await using var pc = await Join("PC", DeviceKinds.Pc, new HubClientOptions { SongHandler = giver.AnswerAsync });
        await using var phone = await Join("Phone", DeviceKinds.IPhone, new HubClientOptions());
        Assert.True(phone.HasSongFiles);
        var target = Assert.Single(phone.Devices, d => d.Runs(SongFiles.Gives));
        await SongFileFetcher.FetchAsync(phone.AskSongAsync, target.Id, Song, Formats, Path.Combine(_directory, "got"));
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(_directory, "got")));
        var error = await Assert.ThrowsAsync<SongFileException>(() => SongFileFetcher.FetchAsync(phone.AskSongAsync, target.Id, "spotify:x", Formats, Path.Combine(_directory, "no")));
        Assert.Equal(SongFileReasons.NotThere, error.Reason);
    }

    [Fact]
    public void LocalAddressesAreTheSameAsOnTheIPhone()
    {
        // Tailscale's addresses and names count too: only the owner's devices are in that network.
        foreach (var host in new[] { "localhost", "127.0.0.1", "10.0.0.5", "192.168.1.20", "172.16.0.1", "172.31.9.9", "169.254.1.1", "hub.local", "hub", "[::1]", "fe80::1", "fd12::1",
                     "100.64.0.1", "100.127.255.254", "hub.tailnet.ts.net", "HUB.tail1234.ts.net.", "[fd7a:115c:a1e0::1]" })
            Assert.True(LocalNetwork.IsLocal(host), host);
        foreach (var host in new[] { "hub.example.net", "8.8.8.8", "172.32.0.1", "100.63.255.255", "100.128.0.1", "ts.net", "hub.ts.net.example.com", "2001:db8::1", "" })
            Assert.False(LocalNetwork.IsLocal(host), host);
    }
}
