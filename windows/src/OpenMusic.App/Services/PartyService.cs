using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using Songless.Hub.Party;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// A party on this PC: guests in the same Wi-Fi open a page this app serves (<see cref="PartyHost"/>, its own port, only
/// while the party runs), wish for songs and vote. Their searches go through this app's service, their wishes into its
/// queue (<see cref="PartyWishes"/>). Used on the UI thread; <see cref="Changed"/> is raised there.
/// </summary>
public sealed class PartyService
{
    /// <summary>People: the party's sign.</summary>
    public const string Glyph = "\uE716";

    private readonly AppSettings _settings;
    private readonly PlayerController _player;
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _tell;
    private readonly PartyWishes _wishes;
    private readonly bool _demo;
    private PartyHost? _host;
    /// <summary>Wishes the host was already told of.</summary>
    private readonly HashSet<string> _announced = new(StringComparer.Ordinal);
    private int _chosenUrl;

    public PartyService(AppSettings settings, PlayerController player, DispatcherQueue ui, bool demo)
    {
        (_settings, _player, _ui, _demo) = (settings, player, ui, demo);
        _wishes = new PartyWishes(player);
        _tell = ui.CreateTimer();
        _tell.Interval = TimeSpan.FromMilliseconds(150);
        _tell.IsRepeating = false;
        _tell.Tick += (_, _) => TellGuests();
        player.AddChangeHandler(change =>
        {
            if (_host is null || change == PlayerChange.Timing) return;
            if (change is PlayerChange.Queue or PlayerChange.Track && _wishes.PlayerChanged()) App.Services.PlayerViewModel.RefreshWishes();
            _tell.Start();
        });
    }

    public event Action? Changed;

    public bool IsOpen => _host is not null;
    public bool IsStarting { get; private set; }
    public H.PartyState? State { get; private set; }
    /// <summary>Why the last party didn't start.</summary>
    public string? Problem { get; private set; }

    /// <summary>The address in the QR code: the likeliest one, or another the host chose (a PC in several networks).</summary>
    public string? Url => State is { } state ? (Urls.ElementAtOrDefault(_chosenUrl) ?? state.Url) : null;
    public IReadOnlyList<string> Urls => State is { } state ? [state.Url, .. state.OtherUrls ?? []] : [];

    public void ChooseUrl(int index)
    {
        _chosenUrl = index;
        Changed?.Invoke();
    }

    public H.PartyOptions Options => new()
    {
        Approve = _settings.Values.PartyApprove,
        Limit = _settings.Values.PartyLimit,
        Votes = _settings.Values.PartyVotes,
        Hours = Math.Clamp(_settings.Values.PartyHours, 1, 24),
    };

    /// <summary>The settings changed: they hold for the party that runs too.</summary>
    public void OptionsChanged()
    {
        _settings.Save();
        _host?.SetOptions(Options);
    }

    public async Task OpenAsync()
    {
        if (_host is not null || IsStarting) return;
        IsStarting = true;
        Problem = null;
        Changed?.Invoke();
        try
        {
            var host = await Task.Run(() => PartyHost.StartAsync(Options, SearchAsync, new PartyHostOptions
            {
                // Demo and test runs stay on this machine, so Windows asks nothing.
                Loopback = _demo,
                Log = new HubService.LogBridge().CreateLogger("Songless.Party"),
            }));
            _host = host;
            _chosenUrl = 0;
            State = host.State;
            host.Changed += () => _ui.TryEnqueue(() => Refresh(host));
            host.Ended += reason => _ui.TryEnqueue(() => Closed(host, reason));
            TellGuests();
            Log.Info("party: open");
        }
        catch (NoPrivateNetworkException)
        {
            Problem = Strings.T("This PC isn't in a home network right now. Connect it to the Wi-Fi your guests use.");
        }
        catch (Exception e) when (e is System.IO.IOException or System.Net.Sockets.SocketException)
        {
            Log.Error("party", e);
            Problem = Strings.T("The party couldn't start: other programs use its ports. Try again in a moment.");
        }
        finally
        {
            IsStarting = false;
            Changed?.Invoke();
        }
    }

    public void End() => _host?.End();

    /// <summary>One of <see cref="H.PartyActions"/> on a wish or a guest.</summary>
    public void Act(string action, string id) => _host?.Act(action, id);

    /// <summary>"Wish from Anna" for a song of the queue a guest wished for, as long as the party runs.</summary>
    public string? WishLabel(Guid entry) => _host is not null && _wishes.WishOf(entry) is { } wish ? Strings.F("Wish from {0}", wish.Guest) : null;

    private void Refresh(PartyHost host)
    {
        if (host != _host || host.IsOver) return;
        State = host.State;
        var items = new List<PartyWishItem>();
        foreach (var wish in State.Wishes)
        {
            if (HubTracks.FromHub(wish.Track) is not { } track) continue;
            items.Add(new PartyWishItem(wish.Id, wish.Guest, track, wish.Votes, wish.Status == H.PartyWishStatus.Queued,
                wish.Status is H.PartyWishStatus.Removed or H.PartyWishStatus.Withdrawn or H.PartyWishStatus.Declined));
            if (wish.Status == H.PartyWishStatus.Waiting && _announced.Add(wish.Id))
            {
                _asked = (wish.Id, () => Act(H.PartyActions.Accept, wish.Id));
                ShellPage.Current?.ShowNotice(Strings.F("{0} wishes for “{1}”", wish.Guest, track.DisplayTitle), InfoBarSeverity.Informational,
                    Strings.T("Accept"), _asked.Value.Accept);
            }
        }
        // Answered on the Party page, or taken back: nothing left to accept.
        if (_asked is { } asked && !State.Wishes.Any(w => w.Id == asked.Wish && w.Status == H.PartyWishStatus.Waiting)) StopAsking();
        _wishes.Apply(items);
        App.Services.PlayerViewModel.RefreshWishes();
        _tell.Start();
        Changed?.Invoke();
    }

    /// <summary>The newest wish a notice asks about, and its Accept.</summary>
    private (string Wish, Action Accept)? _asked;

    private void StopAsking()
    {
        if (_asked is { } asked) ShellPage.Current?.CloseNotice(asked.Accept);
        _asked = null;
    }

    private void TellGuests()
    {
        if (_host is not { } host) return;
        H.PartyQueueEntry Entry(QueueEntry entry) => new() { Track = HubTracks.ToHub(entry.Track), WishId = _wishes.WishOf(entry.Uid)?.Id };
        host.SetNow(new H.PartyNow
        {
            Current = _player.CurrentEntry is { } current ? Entry(current) : null,
            IsPlaying = _player.IsPlaying,
            Queue = [.. _player.UpNext.Take(PartyRoom.MaxQueue).Select(Entry)],
        });
    }

    private void Closed(PartyHost host, string reason)
    {
        if (host != _host) return;
        _host = null;
        State = null;
        _announced.Clear();
        StopAsking();
        _wishes.Clear();
        App.Services.PlayerViewModel.RefreshWishes();
        Log.Info($"party: over ({reason})");
        if (reason == H.PartyEndReasons.Time) ShellPage.Current?.ShowNotice(Strings.T("The party is over: its time was up."), InfoBarSeverity.Informational);
        Changed?.Invoke();
    }

    /// <summary>A guest's search, on the service searches go to here, and from its cache when it was asked lately.</summary>
    private Task<IReadOnlyList<H.Track>> SearchAsync(string query, CancellationToken stop)
    {
        var done = new TaskCompletionSource<IReadOnlyList<H.Track>>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.TryEnqueue(async () =>
            {
                try
                {
                    var services = App.Services;
                    var searchable = services.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search)).ToList();
                    var service = searchable.FirstOrDefault(p => p.Id == Pages.SearchPage.LastService) ?? searchable.FirstOrDefault(p => p.Id == services.Provider.Id) ?? searchable.First();
                    var found = await services.Cache.GetAsync($"search:{service.Id.RawValue()}:{SearchScope.Songs}:{query}", () => service.SearchAsync(query, SearchScope.Songs));
                    done.TrySetResult([.. found.Tracks.Where(t => t.IsPlayable).Select(HubTracks.ToHub)]);
                }
                catch (Exception e)
                {
                    // What was searched for is the guest's: only the reason goes to the log.
                    Log.Info($"party: a search failed: {e.GetType().Name}");
                    done.TrySetException(e);
                }
            })) done.TrySetCanceled(stop);
        return done.Task.WaitAsync(stop);
    }
}
