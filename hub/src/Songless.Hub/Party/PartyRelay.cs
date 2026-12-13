using System.Net;
using Microsoft.Extensions.Logging;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;

namespace Songless.Hub.Party;

/// <summary>
/// A party on this hub for a paired device that can't serve a page itself (the iPhone): the hub serves the page, the
/// device searches, plays and decides. One party at a time, and only its own device hears of it. When that device drops
/// off (a phone falls asleep once its music is paused), the party waits for it for a while.
/// </summary>
internal sealed class PartyRelay : IAsyncDisposable
{
    internal static readonly TimeSpan WaitsForHost = TimeSpan.FromMinutes(15);
    /// <summary>Changes in a row (votes) go to the host together.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(100);

    private readonly Lock _gate = new();
    private readonly HubOptions _options;
    private readonly Func<IReadOnlyList<IPAddress>> _addresses;
    private readonly Func<Uri?> _publicUrl;
    private readonly Action<string, Envelope> _send;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _opening = new(1, 1);
    private readonly Dictionary<string, TaskCompletionSource<IReadOnlyList<Track>>> _searches = new(StringComparer.Ordinal);
    private PartyHost? _party;
    private string? _host;
    private long? _awaySince;
    /// <summary>Devices that dropped off, whoever has a party: one can do so while its party is still opening.</summary>
    private readonly HashSet<string> _away = new(StringComparer.Ordinal);
    private bool _telling;
    private int _searchCount;

    public PartyRelay(HubOptions options, Func<IReadOnlyList<IPAddress>> addresses, Func<Uri?> publicUrl, Action<string, Envelope> send, ILogger log) =>
        (_options, _addresses, _publicUrl, _send, _log) = (options, addresses, publicUrl, send, log);

    private long Now => _options.TimeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    private PartyHostOptions HostOptions
    {
        get
        {
            // Named for the hub: the address devices reach it at (a container doesn't know its machine's).
            var named = _publicUrl() is { } url && IPAddress.TryParse(url.Host.Trim('[', ']'), out var address) ? address : null;
            return new PartyHostOptions
            {
                Port = _options.PartyPort,
                Loopback = _options.PartyOnLoopback,
                Address = named,
                LocalAddresses = _options.InContainer && named is not null ? () => [] : _addresses,
                Time = _options.TimeProvider,
                Log = _log,
            };
        }
    }

    public bool IsPossible => PartyHost.IsPossible(HostOptions);

    /// <summary>Where guests would reach a party (tests).</summary>
    internal IReadOnlyList<IPAddress> Addresses => PartyHost.AddressesOf(HostOptions);

    /// <summary>A <c>party.*</c> message of a device. Returns the data of the reply.</summary>
    public async Task<object?> HandleAsync(string device, Envelope envelope)
    {
        switch (envelope.Type)
        {
            case MessageTypes.PartyOpen:
                return await OpenAsync(device, envelope.DataAs<PartyOpenData>() ?? throw Validation.Bad("party.open needs data")).ConfigureAwait(false);
            case MessageTypes.PartyUpdate:
                var update = envelope.DataAs<PartyUpdateData>() ?? throw Validation.Bad("party.update needs data");
                var party = PartyOf(device);
                if (update.Options is { } options) party.SetOptions(options);
                if (update.Now is { } now) party.SetNow(Checked(now));
                return null;
            case MessageTypes.PartyAct:
                var act = envelope.DataAs<PartyActData>() ?? throw Validation.Bad("party.act needs data");
                if (act.Action is not (PartyActions.Accept or PartyActions.Decline or PartyActions.Remove or PartyActions.Block or PartyActions.Unblock))
                    throw Validation.Bad("unknown action");
                if (!PartyOf(device).Act(act.Action, act.Id ?? "")) throw new HubRequestException(ErrorCodes.NotFound, "no such wish or guest");
                return null;
            case MessageTypes.PartyResult:
                var result = envelope.DataAs<PartyResultData>() ?? throw Validation.Bad("party.result needs data");
                PartyOf(device);
                var tracks = result.Tracks is null ? null : Validation.Tracks(result.Tracks);
                TaskCompletionSource<IReadOnlyList<Track>>? waiting;
                lock (_gate) _searches.Remove(result.SearchId ?? "", out waiting);
                if (tracks is null) waiting?.TrySetException(new PartyRefusedException(PartyRefusals.Search));
                else waiting?.TrySetResult(tracks);
                return null;
            case MessageTypes.PartyClose:
                PartyOf(device).End();
                return null;
            default:
                throw new HubRequestException(ErrorCodes.UnknownType, $"unknown message type '{envelope.Type}'");
        }
    }

    private PartyHost PartyOf(string device)
    {
        lock (_gate)
            return _party is { IsOver: false } party && _host == device ? party : throw new HubRequestException(ErrorCodes.NoParty, "this device has no party here");
    }

    private static PartyNow Checked(PartyNow now)
    {
        static PartyQueueEntry Entry(PartyQueueEntry entry) => new() { Track = Validation.Track(entry.Track), WishId = Validation.Optional(entry.WishId, Validation.MaxShortLength, "wishId") };
        if (now.Queue.Count > PartyRoom.MaxQueue) throw Validation.Bad($"at most {PartyRoom.MaxQueue} songs of the queue");
        return now with { Current = now.Current is null ? null : Entry(now.Current), Queue = now.Queue.Select(Entry).ToList() };
    }

    private async Task<PartyChangedData> OpenAsync(string device, PartyOpenData data)
    {
        var now = data.Now is null ? null : Checked(data.Now);
        await _opening.WaitAsync().ConfigureAwait(false);
        try
        {
            PartyHost? party, last;
            lock (_gate)
            {
                last = _party;
                party = last is { IsOver: false } ? last : null;
                if (party is not null && _host != device) throw new HubRequestException(ErrorCodes.PartyBusy, "another device has a party on this hub");
            }
            if (party is null)
            {
                // The page of the last party may still be saying goodbye: the new one takes its port.
                if (last is not null) await last.DisposeAsync().ConfigureAwait(false);
                try
                {
                    party = await PartyHost.StartAsync(data.Options, (query, stop) => SearchAsync(device, query, stop), HostOptions).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or NoPrivateNetworkException)
                {
                    _log.LogWarning("A party couldn't open: {Message}", e.Message);
                    throw new HubRequestException(ErrorCodes.PartyUnavailable, e is IOException ? "no port was free for the party" : e.Message);
                }
                lock (_gate) (_party, _host, _awaySince) = (party, device, _away.Contains(device) ? Now : null);
                var opened = party;
                opened.Changed += () => TellSoon(opened);
                opened.Ended += reason => Ended(opened, device, reason);
                _log.LogInformation("A party is open on port {Port}", party.Port);
            }
            else
            {
                // The same device asks again (its app started anew): its party goes on, with what it says now.
                party.SetOptions(data.Options);
            }
            if (now is not null) party.SetNow(now);
            return new PartyChangedData { Party = party.State };
        }
        finally
        {
            _opening.Release();
        }
    }

    private async Task<IReadOnlyList<Track>> SearchAsync(string device, string query, CancellationToken stop)
    {
        var answer = new TaskCompletionSource<IReadOnlyList<Track>>(TaskCreationOptions.RunContinuationsAsynchronously);
        string id;
        lock (_gate)
        {
            if (_awaySince is not null) throw new PartyRefusedException(PartyRefusals.Search);
            id = "s" + (++_searchCount).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _searches[id] = answer;
        }
        _send(device, Envelope.Create(MessageTypes.PartySearch, new PartySearchData { SearchId = id, Query = query }));
        try
        {
            return await answer.Task.WaitAsync(stop).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate) _searches.Remove(id);
        }
    }

    private async void TellSoon(PartyHost party)
    {
        lock (_gate)
        {
            if (_telling) return;
            _telling = true;
        }
        await Task.Delay(Settle).ConfigureAwait(false);
        string? host;
        lock (_gate)
        {
            _telling = false;
            host = ReferenceEquals(party, _party) ? _host : null;
        }
        if (host is not null && !party.IsOver) _send(host, Envelope.Create(MessageTypes.PartyChanged, new PartyChangedData { Party = party.State }));
    }

    private void Ended(PartyHost party, string device, string reason)
    {
        lock (_gate)
        {
            foreach (var search in _searches.Values) search.TrySetException(new PartyRefusedException(PartyRefusals.Ended));
            _searches.Clear();
            if (ReferenceEquals(party, _party)) _host = null;
        }
        _log.LogInformation("The party is over ({Reason})", reason);
        _send(device, Envelope.Create(MessageTypes.PartyEnded, new PartyEndedData { Reason = reason }));
    }

    // The engine tells these under its lock: they only take this one's, and what is sent goes out later.

    public void CameBack(string device)
    {
        PartyHost? party;
        lock (_gate)
        {
            _away.Remove(device);
            if (_host != device) return;
            _awaySince = null;
            party = _party;
        }
        if (party is not null) TellSoon(party);
    }

    public void WentAway(string device)
    {
        lock (_gate)
        {
            _away.Add(device);
            if (_host != device) return;
            _awaySince ??= Now;
            foreach (var search in _searches.Values) search.TrySetException(new PartyRefusedException(PartyRefusals.Search));
            _searches.Clear();
        }
    }

    /// <summary>The device isn't paired any more: its party ends at once.</summary>
    public void Removed(string device)
    {
        lock (_gate) _away.Add(device);
        EndOf(device, PartyEndReasons.Host);
    }

    private void EndOf(string device, string reason)
    {
        PartyHost? party;
        lock (_gate) party = _host == device ? _party : null;
        if (party is not null) _ = Task.Run(() => party.End(reason));
    }

    public void Sweep()
    {
        string? gone;
        lock (_gate) gone = _awaySince is { } since && Now - since >= WaitsForHost.TotalMilliseconds ? _host : null;
        if (gone is not null) EndOf(gone, PartyEndReasons.HostAway);
    }

    public async ValueTask DisposeAsync()
    {
        PartyHost? party;
        lock (_gate) party = _party;
        if (party is not null) await party.DisposeAsync().ConfigureAwait(false);
    }
}
