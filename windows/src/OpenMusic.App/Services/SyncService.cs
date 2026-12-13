using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using Songless.Hub.Client;
using Songless.Hub.Client.Sync;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// Playing in sync (hub/PROTOCOL.md section 7c): this PC and other devices on the hub play the same song at the same time,
/// each with its own account. Off until somebody starts it, and only with a hub that can. <see cref="SyncPlayer"/> moves
/// the player; this is its connection, its clock and what the page shows. On the UI thread.
/// </summary>
public sealed class SyncService : ISyncLink
{
    public const string Glyph = "\uE8CE";
    public const int MaxDelayMs = 1_000;

    private readonly AppSettings _settings;
    private readonly PlayerController _player;
    private readonly HubService _hub;
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _tick;
    private readonly SystemScheduler _scheduler = new();
    private SyncClock _clock = new();
    private SyncPlayer? _sync;
    private HubClient? _client;
    private bool _starting;
    private double _pingedAt;

    public SyncService(AppSettings settings, PlayerController player, HubService hub, DispatcherQueue ui)
    {
        (_settings, _player, _hub, _ui) = (settings, player, hub, ui);
        _tick = ui.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(250);
        _tick.Tick += (_, _) => Tick();
        hub.ClientChanged += Attach;
        hub.Changed += () => Changed?.Invoke();
    }

    /// <summary>Who plays along, or how, changed.</summary>
    public event Action? Changed;

#if DEBUG
    /// <summary>The self-test's group, without a second device.</summary>
    internal H.SyncState? TestRoom { get; set; }
#endif

    /// <summary>This PC plays along.</summary>
    public bool IsActive =>
#if DEBUG
        TestRoom is not null ||
#endif
        _sync is not null;

    public bool IsStarting => _starting;

    /// <summary>The hub can do it.</summary>
    public bool IsAvailable =>
#if DEBUG
        TestRoom is not null ||
#endif
        _client is { State: HubConnectionState.Connected, HasSync: true };

    /// <summary>The group: this PC's, or the one other devices play in.</summary>
    public H.SyncState? Room =>
#if DEBUG
        TestRoom ??
#endif
        _sync?.Follower.Room ?? (IsAvailable ? _client?.Sync : null);

    public H.SyncMember? Member(string? deviceId) => Room?.Members.Find(m => m.DeviceId == deviceId);

    /// <summary>One of the devices that play along is in a Private Session: none of them remembers the songs.</summary>
    public bool IsPrivate =>
#if DEBUG
        TestRoom?.Members.Any(m => m.Private == true) == true ||
#endif
        _sync?.Follower.IsPrivate == true;

    /// <summary>A Private Session began or ended on this PC.</summary>
    public void SetPrivate(bool isPrivate)
    {
        _sync?.Follower.SetPrivate(isPrivate);
        Changed?.Invoke();
    }

    /// <summary>How many devices play along, for the place under the song that says where it comes from; null: not in a group.</summary>
    public string? Label => IsActive && Room is { } room ? $"{Strings.T("Play in Sync")} · {Strings.F("Devices: {0}", room.Members.Count)}" : null;

    /// <summary>What this PC's speaker is late by (a Bluetooth one): it starts that much earlier.</summary>
    public int DelayMs
    {
        get => Math.Clamp(_settings.Values.SyncDelayMs, -MaxDelayMs, MaxDelayMs);
        set
        {
            _settings.Values.SyncDelayMs = Math.Clamp(value, -MaxDelayMs, MaxDelayMs);
            _settings.Save();
            _sync?.Follower.SetDelay(DelayMs);
        }
    }

    // MARK: What the listener asks for

    /// <summary>This PC's song and queue become the group's. False when it didn't work (the listener was told).</summary>
    public async Task<bool> StartAsync()
    {
        if (IsActive) return true;
        if (_client is not { } client || _starting) return false;
        if (_player.Current is null)
        {
            Say(Strings.T("Play a song first. The other devices then play it too."));
            return false;
        }
        return await EnterAsync(client, async player =>
        {
            var data = player.StartData(DelayMs)!;
            return (await client.SyncStartAsync(data), data.Queue);
        });
    }

    /// <summary>This PC plays what the others play.</summary>
    public async Task<bool> JoinAsync()
    {
        if (IsActive) return true;
        if (_client is not { } client || _starting) return false;
        return await EnterAsync(client, async _ => (await client.SyncJoinAsync(DelayMs, _player.IsPrivate), null));
    }

    private async Task<bool> EnterAsync(HubClient client, Func<SyncPlayer, Task<(H.SyncState Room, IReadOnlyList<H.Track>? Own)>> enter)
    {
        _starting = true;
        Changed?.Invoke();
        try
        {
            _clock = new SyncClock();
            for (var i = 0; i < 5; i++) await PingAsync(client, _clock);
            var player = new SyncPlayer(_player, client.DeviceId, this, _clock, () => HubClient.MonotonicMs, _scheduler, HubTracks.ToHub, HubTracks.FromHub);
            player.Ended += () => Ended(player);
            var (room, own) = await enter(player);
            if (!ReferenceEquals(client, _client)) return false;
            _sync = player;
            player.Begin(room, DelayMs, own);
            _tick.Start();
            Log.Info($"sync: in, {room.Members.Count} device(s), clock {_clock.OffsetMs:F0} ms");
            for (var i = 0; i < 4; i++) _ = PingAsync(client, _clock, i * 200);
            return true;
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            Log.Info($"sync: {e.Message}");
            Say(e is HubException { Code: H.ErrorCodes.SyncBusy } ? Strings.T("Other devices already play in sync. You can join them.")
                : e is HubException { Code: H.ErrorCodes.NoSync } ? Strings.T("Nobody plays in sync any more.") : HubService.Explain(e, null));
            return false;
        }
        finally
        {
            _starting = false;
            Changed?.Invoke();
        }
    }

    public void Leave()
    {
#if DEBUG
        TestRoom = null;
#endif
        _sync?.Follower.Leave();
        Changed?.Invoke();
    }

    /// <summary>Another device plays along; this PC starts the group when there is none.</summary>
    public async Task AddAsync(H.DeviceView device)
    {
        if (Room is null && !await StartAsync()) return;
        await _hub.AskAsync(device, new H.HubCommand { Kind = H.CommandKinds.SyncJoin });
    }

    public Task RemoveAsync(H.DeviceView device) => _hub.AskAsync(device, new H.HubCommand { Kind = H.CommandKinds.SyncLeave });

    /// <summary>The music moves between devices while this PC plays in sync: the other one plays along instead. Null: not
    /// in a group, it moves as ever.</summary>
    internal async Task<bool?> InsteadOfTransferAsync(string from, string to)
    {
        if (_sync is null) return null;
        var other = from == _hub.DeviceId ? to : from;
        if (Member(other) is not null) return true;
        if (from != _hub.DeviceId || _hub.OtherDevices.FirstOrDefault(d => d.Id == to) is not { } device || !_hub.Runs(device, H.CommandKinds.SyncJoin))
        {
            // It can't play along, or its own music is wanted here: this PC goes its own way again.
            Leave();
            return null;
        }
        await AddAsync(device);
        return true;
    }

    // MARK: The hub

    private void Attach(HubClient? client)
    {
        _client = client;
        if (client is null)
        {
            // Disconnected for good: this PC plays on by itself.
            _sync?.Disconnected();
            return;
        }
        void OnUi(Action action) => _ui.TryEnqueue(() =>
        {
            if (ReferenceEquals(client, _client)) action();
        });
        client.SyncChanged += room => OnUi(() => Apply(client, room));
        client.Welcomed += welcome => OnUi(() =>
        {
            // The hub may have started anew meanwhile, or its clock.
            if (_sync is not null) _ = RefreshAsync(client);
            Changed?.Invoke();
        });
    }

    private void Apply(HubClient client, H.SyncState? room)
    {
        if (_sync is { } player) player.Follower.Apply(room);
        // The app was closed while it played along: it doesn't start by itself.
        else if (!_starting && room?.Members.Any(m => m.DeviceId == client.DeviceId) == true) _ = Quietly(client.SyncLeaveAsync());
        Changed?.Invoke();
    }

    private async Task RefreshAsync(HubClient client)
    {
        try
        {
            var room = await client.SyncJoinAsync(DelayMs, _sync?.Follower.IsPrivateHere == true);
            if (ReferenceEquals(client, _client)) _sync?.Follower.Refused(room);
        }
        catch (HubException e) when (e.Code == H.ErrorCodes.NoSync)
        {
            _sync?.Follower.Lost();
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            // After the next welcome.
            Log.Info($"sync: {e.Message}");
        }
    }

    private static async Task Quietly(Task request)
    {
        try { await request; }
        catch (Exception e) when (e is HubException or OperationCanceledException) { Log.Info($"sync: {e.Message}"); }
    }

    /// <summary>An order for everybody. Without the hub this PC does what was asked alone, and is out of the group.</summary>
    private async void Order(Func<HubClient, Task> send)
    {
        var client = _client;
        try
        {
            if (client is not { State: HubConnectionState.Connected }) throw new HubException(HubException.Disconnected, "not connected to the hub");
            await send(client);
        }
        catch (HubException e) when (client is not null && e.Code is not (HubException.Disconnected or H.ErrorCodes.Timeout or H.ErrorCodes.NoSync))
        {
            Log.Info($"sync: {e.Code}, asking for the group's state");
            await RefreshAsync(client);
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            // Not inside the player's own step.
            _ui.TryEnqueue(() =>
            {
                if (_sync is not { } player) return;
                player.Disconnected();
                Say(Strings.T("The other devices can't be reached. This PC plays on alone."));
            });
        }
    }

    void ISyncLink.Set(H.SyncSetData data) => Order(c => c.SyncSetAsync(data));
    void ISyncLink.SetQueue(H.SyncQueueData data) => Order(c => c.SyncQueueAsync(data));

    void ISyncLink.Report(H.SyncReportData data)
    {
        // Lost, it is said again after the next welcome.
        if (_client is { State: HubConnectionState.Connected } client) _ = Quietly(client.SyncReportAsync(data));
    }

    void ISyncLink.Leave()
    {
        if (_client is { State: HubConnectionState.Connected } client) _ = Quietly(client.SyncLeaveAsync());
    }

    private void Ended(SyncPlayer player)
    {
        if (!ReferenceEquals(player, _sync)) return;
        _sync = null;
        _tick.Stop();
        Log.Info("sync: out");
        Changed?.Invoke();
    }

    // MARK: Time

    private void Tick()
    {
        _sync?.Follower.Tick();
        if (_client is { State: HubConnectionState.Connected } client && HubClient.MonotonicMs - _pingedAt > 5_000) _ = PingAsync(client, _clock);
    }

    private async Task PingAsync(HubClient client, SyncClock clock, int afterMs = 0)
    {
        _pingedAt = HubClient.MonotonicMs;
        try
        {
            if (afterMs > 0) await Task.Delay(afterMs);
            var (sent, server, received) = await Task.Run(() => client.MeasureClockAsync());
            clock.Add(sent, server, received);
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            // The next one will do.
        }
    }

    private static void Say(string text) => ShellPage.Current?.ShowNotice(text, InfoBarSeverity.Informational);
}
