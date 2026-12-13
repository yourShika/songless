using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Songless.Hub.Hosting;
using Songless.Hub.Protocol;

namespace Songless.Hub.Party;

public sealed class PartyHostOptions
{
    /// <summary>The first port to try; 0 for any free one (tests).</summary>
    public int Port { get; set; } = PartyServer.DefaultPort;
    /// <summary>Only for this machine (tests, demo runs): nobody else reaches it, and Windows doesn't ask about the firewall.</summary>
    public bool Loopback { get; set; }
    /// <summary>The address guests reach this machine at, when it can't know by itself (a hub in a container).</summary>
    public IPAddress? Address { get; set; }
    public ILogger? Log { get; set; }
    public TimeProvider Time { get; set; } = TimeProvider.System;
    internal Func<IReadOnlyList<IPAddress>> LocalAddresses { get; set; } = TlsCertificates.LocalAddresses;
}

/// <summary>This machine is in no private network, so no guest could reach it.</summary>
public sealed class NoPrivateNetworkException() : Exception("this machine is in no private network");

/// <summary>A running party: the room, the page on its own port and the clock that ends it. The Windows app runs one in
/// itself; the hub runs one for a device that can't serve a page (the iPhone).</summary>
public sealed class PartyHost : IAsyncDisposable
{
    /// <summary>The page stays a moment after the end, so that every open one hears that the party is over.</summary>
    private static readonly TimeSpan Goodbye = TimeSpan.FromSeconds(8);

    private readonly PartyHostOptions _options;
    private readonly PartyRoom _room;
    private readonly PartySearch _search;
    private readonly PartyServer _server;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _clock;
    private readonly Lock _closing = new();
    private Task? _closed;

    private PartyHost(PartyHostOptions options, PartyRoom room, PartySearch search, PartyServer server)
    {
        (_options, _room, _search, _server) = (options, room, search, server);
        _room.Changed += () => Changed?.Invoke();
        _room.Ended += reason =>
        {
            _search.Clear();
            Ended?.Invoke(reason);
            _ = CloseSoonAsync();
        };
        _clock = ClockAsync();
    }

    /// <summary>Opens the party. Throws <see cref="NoPrivateNetworkException"/>, or an <see cref="IOException"/> when no port is free.</summary>
    /// <param name="find">The host's search for songs; called from worker threads.</param>
    public static async Task<PartyHost> StartAsync(PartyOptions options, Func<string, CancellationToken, Task<IReadOnlyList<Track>>> find, PartyHostOptions? hostOptions = null)
    {
        hostOptions ??= new PartyHostOptions();
        if (AddressesOf(hostOptions).Count == 0) throw new NoPrivateNetworkException();
        var room = new PartyRoom(options, hostOptions.Time);
        var search = new PartySearch(find, hostOptions.Time);
        var server = await PartyServer.StartAsync(room, search, hostOptions.Port, hostOptions.Loopback, hostOptions.Log ?? NullLogger.Instance).ConfigureAwait(false);
        return new PartyHost(hostOptions, room, search, server);
    }

    /// <summary>Whether a party could be opened here at all.</summary>
    public static bool IsPossible(PartyHostOptions options) => AddressesOf(options).Count > 0;

    internal static List<IPAddress> AddressesOf(PartyHostOptions options)
    {
        if (options.Loopback) return [IPAddress.Loopback];
        var own = options.LocalAddresses().Where(PrivateNetwork.Contains);
        return [.. (options.Address is { } named && PrivateNetwork.Contains(named) ? own.Prepend(named) : own).Distinct()];
    }

    public int Port => _server.Port;

    /// <summary>Guests, wishes or options changed (raised on worker threads).</summary>
    public event Action? Changed;

    /// <summary>It is over, with a <see cref="PartyEndReasons"/>.</summary>
    public event Action<string>? Ended;

    public bool IsOver => _room.IsOver;

    public PartyState State
    {
        get
        {
            var urls = AddressesOf(_options).Select(a => $"http://{a}:{Port}/#{_room.Key}").ToList();
            return _room.State with { Url = urls.FirstOrDefault() ?? "", OtherUrls = urls.Count > 1 ? urls[1..] : null };
        }
    }

    public void SetOptions(PartyOptions options) => _room.SetOptions(options);
    public void SetNow(PartyNow now) => _room.SetNow(now);
    public bool Act(string action, string id) => _room.Act(action, id);

    public void End(string reason = PartyEndReasons.Host) => _room.End(reason);

    private async Task ClockAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false)) _room.Sweep();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task CloseSoonAsync()
    {
        try
        {
            await Task.Delay(Goodbye, _stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await CloseAsync().ConfigureAwait(false);
    }

    private Task CloseAsync()
    {
        lock (_closing) return _closed ??= CloseOnceAsync();
    }

    private async Task CloseOnceAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _clock.ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Ends the party and closes its port at once.</summary>
    public async ValueTask DisposeAsync()
    {
        _room.End(PartyEndReasons.Stopped);
        await CloseAsync().ConfigureAwait(false);
    }
}
