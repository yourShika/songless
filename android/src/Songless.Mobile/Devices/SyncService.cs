using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Hub.Client;
using Songless.Hub.Client.Sync;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>
/// Playing in sync (hub/PROTOCOL.md section 7c; SyncSession.swift, SyncService.cs on Windows): this phone and other
/// devices on the hub play the same song at the same time, each with its own account. Off until somebody starts it, and
/// only with a hub and an engine that can. <see cref="SyncPlayer"/> moves the player; this is its connection, its clock and
/// what the page shows. On the UI thread.
/// </summary>
public sealed class SyncService : ISyncLink
{
    public const int MaxDelayMs = 1_000;

    private readonly AppModel _model;
    private readonly PlayerController _player;
    private readonly HubService _hub;
    private readonly DispatcherTimer _tick;
    private readonly SystemScheduler _scheduler = new();
    private SyncClock _clock = new();
    private SyncPlayer? _sync;
    private HubClient? _client;
    private double _pingedAt;

    public SyncService(AppModel model, HubService hub)
    {
        (_model, _player, _hub) = (model, model.Player, hub);
        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _tick.Tick += (_, _) => Tick();
        model.Private.Changed += () =>
        {
            _sync?.Follower.SetPrivate(model.Private.IsOn);
            _hub.Tell();
            Notice();
        };
    }

    /// <summary>A made-up group for screenshots.</summary>
    internal H.SyncState? Pretended
    {
        get => _pretendedGroup;
        set
        {
            _pretendedGroup = value;
            Notice();
        }
    }
    private H.SyncState? _pretendedGroup;

    /// <summary>This phone plays along.</summary>
    public bool IsActive => _sync is not null || Pretended is not null;
    public bool IsStarting { get; private set; }

    /// <summary>The hub can do it, and so can this app's player.</summary>
    public bool IsAvailable => Pretended is not null || _client is { State: HubConnectionState.Connected, HasSync: true } && CanPlay;

    /// <summary>This app's player starts songs at an exact moment.</summary>
    public bool CanPlay => _model.Engine is ITimedPlaybackEngine;

    /// <summary>The group: this phone's, or the one other devices play in.</summary>
    public H.SyncState? Room => Pretended ?? _sync?.Follower.Room ?? (IsAvailable ? _client?.Sync : null);

    public H.SyncMember? Member(string? deviceId) => Room?.Members.Find(m => m.DeviceId == deviceId);

    /// <summary>One of the devices that play along is in a Private Session: none of them remembers the songs.</summary>
    public bool IsPrivate => _sync?.Follower.IsPrivate == true || Pretended?.Members.Any(m => m.Private == true) == true;

    /// <summary><see cref="IsPrivate"/> changed: a device in the group started or ended a Private Session, or the group did.</summary>
    public event Action? PrivacyChanged;
    private bool _wasPrivate;

    private void Notice()
    {
        if (IsPrivate == _wasPrivate) return;
        _wasPrivate = IsPrivate;
        PrivacyChanged?.Invoke();
    }

    /// <summary>What this phone's speaker is late by (a Bluetooth one): it starts that much earlier.</summary>
    public int DelayMs
    {
        get => Math.Clamp(_model.Settings.SyncDelayMs, -MaxDelayMs, MaxDelayMs);
        set
        {
            _model.Settings.SyncDelayMs = Math.Clamp(value, -MaxDelayMs, MaxDelayMs);
            _model.Settings.Save();
            _sync?.Follower.SetDelay(DelayMs);
        }
    }

    // MARK: What the listener asks for

    /// <summary>This phone's song and queue become the group's. False when it didn't work (the listener was told).</summary>
    public async Task<bool> StartAsync()
    {
        if (IsActive) return true;
        if (_client is not { } client || !IsAvailable || IsStarting) return false;
        if (_player.Current is null)
        {
            Say(L.T("Play a song first. The other devices then play it too."));
            return false;
        }
        return await EnterAsync(client, async player =>
        {
            var data = player.StartData(DelayMs) ?? throw new OperationCanceledException();
            return (await client.SyncStartAsync(data), data.Queue);
        });
    }

    /// <summary>This phone plays what the others play.</summary>
    public async Task<bool> JoinAsync()
    {
        if (IsActive) return true;
        if (_client is not { } client || !IsAvailable || IsStarting) return false;
        return await EnterAsync(client, async _ => (await client.SyncJoinAsync(DelayMs, _player.IsPrivate), null));
    }

    private async Task<bool> EnterAsync(HubClient client, Func<SyncPlayer, Task<(H.SyncState Room, IReadOnlyList<H.Track>? Own)>> enter)
    {
        IsStarting = true;
        _hub.Tell();
        Notice();
        try
        {
            _clock = new SyncClock();
            for (var i = 0; i < 5; i++) await PingAsync(client, _clock);
            var player = new SyncPlayer(_player, client.DeviceId, this, _clock, () => HubClient.MonotonicMs, _scheduler, HubTracks.ToHub, HubTracks.FromHub);
            player.Ended += () => Ended(player);
            var (room, own) = await enter(player);
            if (!ReferenceEquals(client, _client)) return false;
            _sync = player;
            _hub.ForgetRemote();
            player.Begin(room, DelayMs, own);
            _tick.Start();
            Log.Info($"sync: in, {room.Members.Count} device(s), clock {_clock.OffsetMs:F0} ms");
            for (var i = 1; i <= 4; i++) _ = PingAsync(client, _clock, i * 200);
            return true;
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            Log.Info($"sync: {e.Message}");
            if (e is HubException error)
                Say(error.Code switch
                {
                    H.ErrorCodes.SyncBusy => L.T("Other devices already play in sync. You can join them."),
                    H.ErrorCodes.NoSync => L.T("Nobody plays in sync any more."),
                    _ => HubService.Explain(error),
                });
            return false;
        }
        finally
        {
            IsStarting = false;
            _hub.Tell();
            Notice();
        }
    }

    /// <summary>Stops playing along: the others play on.</summary>
    public void Leave()
    {
        Pretended = null;
        _sync?.Follower.Leave();
        _hub.Tell();
        Notice();
    }

    /// <summary>Another device plays along; this phone starts the group when there is none.</summary>
    public async Task AddAsync(H.DeviceView device)
    {
        if (Room is null && !await StartAsync()) return;
        await _hub.AskAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.SyncJoin });
    }

    public Task RemoveAsync(H.DeviceView device) => _hub.AskAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.SyncLeave });

    /// <summary>The music moves between devices while this phone plays in sync: the other one plays along instead. Null: not
    /// in a group, it moves as ever.</summary>
    internal async Task<bool?> InsteadOfTransferAsync(string from, string to)
    {
        if (_sync is null) return null;
        var other = from == _hub.DeviceId ? to : from;
        if (Member(other) is not null) return true;
        if (from != _hub.DeviceId || _hub.Devices.FirstOrDefault(d => d.Id == to) is not { } device || !_hub.Runs(device, H.CommandKinds.SyncJoin))
        {
            // It can't play along, or its own music is wanted here: this phone goes its own way again.
            Leave();
            return null;
        }
        return await _hub.AskAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.SyncJoin });
    }

    // MARK: The hub

    /// <summary>A client for the paired hub was made.</summary>
    internal void Attach(HubClient client)
    {
        _client = client;
        client.SyncChanged += room => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(client, _client)) Apply(client, room); });
    }

    /// <summary>Unpaired, or the connection rests: this phone plays on by itself.</summary>
    internal void Detach()
    {
        _client = null;
        _sync?.Disconnected();
    }

    /// <summary>Connected from where the hub lets nobody play along: this phone plays on by itself.</summary>
    internal void Away() => _sync?.Disconnected();

    /// <summary>Connected again: the hub may have started anew meanwhile, or the group went on.</summary>
    internal void Connected()
    {
        if (_sync is not null && _client is { } client) _ = RefreshAsync(client);
    }

    private void Apply(HubClient client, H.SyncState? room)
    {
        if (_sync is { } player) player.Follower.Apply(room);
        // The app was closed while it played along: it doesn't start by itself.
        else if (!IsStarting && room?.Members.Any(m => m.DeviceId == client.DeviceId) == true) _ = Quietly(client.SyncLeaveAsync());
        _hub.Tell();
        Notice();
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
        catch (Exception e) when (e is HubException or OperationCanceledException or ObjectDisposedException)
        {
            // After the next welcome.
            Log.Info($"sync: {e.Message}");
        }
    }

    private static async Task Quietly(Task request)
    {
        try { await request; }
        catch (Exception e) when (e is HubException or OperationCanceledException or ObjectDisposedException) { Log.Info($"sync: {e.Message}"); }
    }

    /// <summary>An order for everybody. Without the hub this phone does what was asked alone, and is out of the group. A
    /// phone that slept (paused, then Play on the lock screen) connects first.</summary>
    private async void Order(Func<HubClient, Task> send)
    {
        var client = _client;
        try
        {
            if (client is null) throw new HubException(HubException.Disconnected, "not connected to the hub");
            if (client.State != HubConnectionState.Connected)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await client.EnsureConnectedAsync(TimeSpan.FromSeconds(2), limit.Token);
            }
            await send(client);
        }
        catch (HubException e) when (client is not null && e.Code is not (HubException.Disconnected or H.ErrorCodes.Timeout or H.ErrorCodes.NoSync))
        {
            Log.Info($"sync: {e.Code}, asking for the group's state");
            await RefreshAsync(client);
        }
        catch (Exception e) when (e is HubException or OperationCanceledException or ObjectDisposedException)
        {
            // Not inside the player's own step.
            Dispatcher.UIThread.Post(() =>
            {
                if (_sync is not { } player) return;
                player.Disconnected();
                Say(L.T("The other devices can't be reached. This device plays on alone."));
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
        _hub.Tell();
        Notice();
    }

    // MARK: Time

    private void Tick()
    {
        _sync?.Follower.Tick();
        Notice();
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
        catch (Exception e) when (e is HubException or OperationCanceledException or ObjectDisposedException)
        {
            // The next one will do.
        }
    }

    private void Say(string text) => _model.Show(text, "hifispeaker.2.fill");
}
