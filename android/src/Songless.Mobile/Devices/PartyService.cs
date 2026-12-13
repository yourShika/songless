using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>
/// This phone's party (PartySession.swift): guests in the same Wi-Fi open a page the hub serves, wish for songs and vote.
/// The hub asks this phone for their searches and tells it their wishes; <see cref="PartyWishes"/> puts those into the
/// queue. Only with a hub that can do it. Nothing about guests is saved or logged. On the UI thread.
/// </summary>
public sealed class PartyService
{
    private readonly AppModel _model;
    private readonly PlayerController _player;
    private readonly HubService _hub;
    private readonly PartyWishes _wishes;
    private readonly DispatcherTimer _tell;
    /// <summary>Wishes the host was already told of.</summary>
    private readonly HashSet<string> _announced = new(StringComparer.Ordinal);
    private HubClient? _client;

    public PartyService(AppModel model, HubService hub)
    {
        (_model, _player, _hub) = (model, model.Player, hub);
        _wishes = new PartyWishes(_player);
        _tell = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _tell.Tick += (_, _) =>
        {
            _tell.Stop();
            if (State is not null && _client is { } client) _ = Quietly(client.UpdatePartyAsync(Now()));
        };
    }

    /// <summary>The hub can serve a party.</summary>
    public bool IsAvailable => _client?.HasParty == true || State is not null;
    /// <summary>The party as the hub last told it; null while there is none.</summary>
    public H.PartyState? State { get; private set; }
    public bool IsStarting { get; private set; }
    /// <summary>Why the last party didn't start.</summary>
    public string? Problem { get; private set; }
    /// <summary>The address in the QR code: 0 is the likeliest one, the others follow.</summary>
    public int ChosenUrl { get; set; }

    public IReadOnlyList<string> Urls => State is { } state ? [state.Url, .. state.OtherUrls ?? []] : [];
    public string? Url => Urls.ElementAtOrDefault(ChosenUrl) ?? Urls.FirstOrDefault();
    /// <summary>When it ends by itself, on this phone's clock.</summary>
    public DateTime? EndsAt => State is { } state ? DateTime.Now.AddMilliseconds(state.EndsAt - (_client?.ServerNow ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) : null;

    private H.PartyOptions Options => new()
    {
        Approve = _model.Settings.PartyApprove, Limit = _model.Settings.PartyLimit, Votes = _model.Settings.PartyVotes, Hours = Math.Clamp(_model.Settings.PartyHours, 1, 24),
    };

    /// <summary>The settings changed: they hold for the party that runs too.</summary>
    public void OptionsChanged()
    {
        _model.Settings.Save();
        if (State is not null && _client is { } client) _ = Quietly(client.UpdatePartyAsync(options: Options));
    }

    public async Task OpenAsync()
    {
        if (_client is not { } client || State is not null || IsStarting) return;
        (IsStarting, Problem, ChosenUrl) = (true, null, 0);
        _hub.Tell();
        try
        {
            var opened = await client.OpenPartyAsync(Options, Now());
            if (ReferenceEquals(client, _client)) Refresh(opened);
        }
        catch (Exception e)
        {
            Problem = (e as HubException)?.Code switch
            {
                H.ErrorCodes.PartyBusy => L.T("Another device already has a party on this hub."),
                H.ErrorCodes.PartyUnavailable => L.T("The hub can't show the page right now: it isn't in a home network, or other programs use its ports."),
                _ => HubService.Explain(e),
            };
        }
        finally
        {
            IsStarting = false;
            _hub.Tell();
        }
    }

    public async Task EndAsync()
    {
        if (_client is not { } client)
        {
            Over();
            return;
        }
        try
        {
            await client.ClosePartyAsync();
            Over();
        }
        catch (HubException e) when (e.Code == H.ErrorCodes.NoParty) { Over(); }
        catch (Exception e) { _hub.Report(e); }
    }

    /// <summary>One of <see cref="H.PartyActions"/> on a wish or a guest.</summary>
    public void Act(string action, string id)
    {
        if (_client is { } client) _ = Quietly(client.PartyActAsync(action, id));
    }

    /// <summary>Who wished for this entry of the queue, as long as the party runs.</summary>
    public string? GuestOf(Guid entry) => State is null ? null : _wishes.WishOf(entry)?.Guest;

    // MARK: The hub

    internal void Attach(HubClient client)
    {
        _client = client;
        void On(Action act) => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(client, _client)) act(); });
        client.PartyChanged += party => On(() => Refresh(party));
        client.PartySearched += asked => On(() => Search(client, asked));
        client.PartyEnded += reason => On(() =>
        {
            if (State is not null && reason == H.PartyEndReasons.Time) _model.Show(L.T("The party is over: its time was up."), "person.2.fill");
            Over();
        });
    }

    /// <summary>The connection is gone. A party that goes on comes back with the next welcome.</summary>
    internal void Detach()
    {
        _client = null;
        Over();
    }

    /// <summary>Connected again. A hub that still has this phone's party says so itself; one that was started anew has none.</summary>
    internal async void Connected()
    {
        if (State is null || _client is not { } client) return;
        try { await client.UpdatePartyAsync(options: Options); }
        catch (HubException e) when (e.Code == H.ErrorCodes.NoParty) { Over(); }
        catch (Exception e) when (e is HubException or OperationCanceledException or ObjectDisposedException) { }
    }

    internal void Refresh(H.PartyState party)
    {
        // The app was started anew while its party went on: its wishes are in the restored queue already.
        var adopts = State is null;
        State = party;
        var items = new List<PartyWishItem>();
        foreach (var wish in party.Wishes)
            if (HubTracks.FromHub(wish.Track) is { } track)
                items.Add(new PartyWishItem(wish.Id, wish.Guest, track, wish.Votes, wish.Status == H.PartyWishStatus.Queued,
                    wish.Status is H.PartyWishStatus.Removed or H.PartyWishStatus.Withdrawn or H.PartyWishStatus.Declined));
        if (adopts) _wishes.Adopt(items, party.Wishes.Find(w => w.Status == H.PartyWishStatus.Playing)?.Id);
        _wishes.Apply(items);
        foreach (var wish in party.Wishes)
            if (wish.Status == H.PartyWishStatus.Waiting && _announced.Add(wish.Id))
                _model.Show(new Toast(L.F("%1$@ wishes for “%2$@”", wish.Guest, HubTracks.DisplayTitle(wish.Track)), "person.2.fill", () => Act(H.PartyActions.Accept, wish.Id), L.T("Accept")));
        TellSoon();
        _hub.Tell();
    }

    private void Over()
    {
        _tell.Stop();
        _announced.Clear();
        _wishes.Clear();
        if (State is null) return;
        State = null;
        _hub.Tell();
    }

    /// <summary>A guest's search, where this phone's own searches go. The hub limits them and remembers the answers. What was
    /// searched for is the guest's: it goes into no log and no search history.</summary>
    private async void Search(HubClient client, H.PartySearchData asked)
    {
        List<H.Track>? found = null;
        try
        {
            var searchable = _model.BrowseProviders(ProviderCapabilities.Search).ToList();
            var service = searchable.FirstOrDefault(p => p.Id.RawValue() == _model.Settings.SearchService) ?? searchable.First();
            var results = await service.SearchAsync(asked.Query, SearchScope.Songs);
            found = [.. results.Tracks.Where(t => t.IsPlayable).Take(30).Select(HubTracks.ToHub)];
        }
        catch (Exception e)
        {
            Log.Info($"party: a search failed: {e.GetType().Name}");
        }
        await Quietly(client.PartyResultAsync(asked.SearchId, found));
    }

    private static async Task Quietly(Task request)
    {
        try { await request; }
        catch (Exception e) when (e is HubException or OperationCanceledException or ObjectDisposedException) { }
    }

    // MARK: The player

    internal void PlayerChanged()
    {
        if (State is null) return;
        if (_wishes.PlayerChanged()) _hub.Tell();
        TellSoon();
    }

    private void TellSoon()
    {
        _tell.Stop();
        _tell.Start();
    }

    private H.PartyNow Now()
    {
        H.PartyQueueEntry Entry(QueueEntry entry) => new() { Track = HubTracks.ToHub(entry.Track), WishId = _wishes.WishOf(entry.Uid)?.Id };
        return new H.PartyNow
        {
            Current = _player.CurrentEntry is { } current ? Entry(current) : null,
            IsPlaying = _player.IsPlaying,
            Queue = [.. _player.UpNext.Take(150).Select(Entry)],
        };
    }
}
