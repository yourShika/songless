using Avalonia.Threading;
using Songless.Devices;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>The listening session goes with the listener (hub/PROTOCOL.md 9a; HubSession+Follow.swift): while nothing plays,
/// what was heard last on another device is ready here, paused. A device paused from here stays the one the buttons mean
/// for a while.</summary>
public sealed partial class HubService
{
    private readonly SessionKeeper _session;
    private readonly DispatcherTimer _holdTimer;
    /// <summary>When <see cref="SelectedRemote"/> was picked or controlled last (hub time).</summary>
    private long _heldSince;

    private long HubNow => _client?.ServerNow ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Settings: what was heard last on another device is ready here.</summary>
    public bool FollowsSession
    {
        get => _model.Settings.SessionFollows;
        set
        {
            if (_model.Settings.SessionFollows == value) return;
            _model.Settings.SessionFollows = value;
            _model.Settings.Save();
            RaiseChanged();
        }
    }

    private void FollowSession()
    {
        if (!FollowsSession || _pretended is not null || _client is not { State: HubConnectionState.Connected } client || _player.IsPlaying
            || BusyDevice is not null || Sync.IsActive || Party.State is not null) return;
        _holdTimer.Stop();
        if (RemoteCandidate is { } shown)
        {
            // Later, unless it goes on there.
            if (shown.State.IsPlaying) return;
            _holdTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1000, Math.Max(_heldSince, shown.State.PlayedAt ?? 0) + H.SessionFollow.HoldsMs - HubNow + 500));
            _holdTimer.Start();
            return;
        }
        if (_session.Follow(client.States.Where(s => s.Key != DeviceId), HubNow) is not { } source) return;
        Log.Info($"hub: going on here with what was heard on {NameOf(source)}");
        SchedulePublish();
    }
}
