using Songless.Hub.Protocol;

namespace Songless.Hub.Client;

/// <summary>A party the hub serves the page for (PROTOCOL.md section 7b), for a device that can't serve one itself: what the
/// hub tells of it, and the orders. The same as HubClient's party calls in SonglessHubKit.</summary>
public sealed partial class HubClient
{
    /// <summary>The hub can serve a party (<see cref="HubFeatures.Party"/>). False before the first welcome.</summary>
    public bool HasParty { get; private set; }

    /// <summary>A guest, a wish, a vote or the options changed; also after the welcome, when this device's party went on.</summary>
    public event Action<PartyState>? PartyChanged;
    /// <summary>A guest searches; answer with <see cref="PartyResultAsync"/> within 20 s.</summary>
    public event Action<PartySearchData>? PartySearched;
    /// <summary>It is over (<see cref="PartyEndReasons"/>).</summary>
    public event Action<string>? PartyEnded;

    private void OnParty(Envelope envelope)
    {
        switch (envelope.Type)
        {
            case MessageTypes.PartyChanged when envelope.DataAs<PartyChangedData>() is { } changed: PartyChanged?.Invoke(changed.Party); break;
            case MessageTypes.PartySearch when envelope.DataAs<PartySearchData>() is { } search: PartySearched?.Invoke(search); break;
            case MessageTypes.PartyEnded: PartyEnded?.Invoke(envelope.DataAs<PartyEndedData>()?.Reason ?? ""); break;
        }
    }

    /// <summary>Opens a party, or goes on with this device's.</summary>
    public async Task<PartyState> OpenPartyAsync(PartyOptions options, PartyNow? now, CancellationToken ct = default)
    {
        var reply = await RequestAsync(MessageTypes.PartyOpen, new PartyOpenData { Options = options, Now = now }, _options.RequestTimeout, ct).ConfigureAwait(false);
        return reply.DataAs<PartyChangedData>()?.Party ?? throw new HubException(ErrorCodes.Internal, "empty answer to party.open");
    }

    public Task UpdatePartyAsync(PartyNow? now = null, PartyOptions? options = null, CancellationToken ct = default) =>
        RequestAsync(MessageTypes.PartyUpdate, new PartyUpdateData { Now = now, Options = options }, _options.RequestTimeout, ct);

    /// <param name="action">One of <see cref="PartyActions"/>.</param>
    /// <param name="id">A wish's id, or a guest's.</param>
    public Task PartyActAsync(string action, string id, CancellationToken ct = default) =>
        RequestAsync(MessageTypes.PartyAct, new PartyActData { Action = action, Id = id }, _options.RequestTimeout, ct);

    /// <param name="tracks">Null: the search failed.</param>
    public Task PartyResultAsync(string searchId, IEnumerable<Track>? tracks, CancellationToken ct = default) =>
        RequestAsync(MessageTypes.PartyResult, new PartyResultData { SearchId = searchId, Tracks = tracks is null ? null : [.. tracks] }, _options.RequestTimeout, ct);

    public Task ClosePartyAsync(CancellationToken ct = default) => RequestAsync<object?>(MessageTypes.PartyClose, null, _options.RequestTimeout, ct);
}
