using Microsoft.UI.Dispatching;
using OpenMusic.Core;
using Songless.Hub.Client;
using Songless.Devices;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// The listening session goes with the listener (hub/PROTOCOL.md 9a): while nothing plays, what was heard last on another
/// device is ready here, paused. A device paused from here stays the one the buttons mean for a while.
/// </summary>
public sealed partial class HubService
{
    private readonly SessionKeeper _session;
    private readonly DispatcherQueueTimer _holdTimer;
    private bool _queueIsBack;
    /// <summary>The device controlled from here last, and when (hub time).</summary>
    private string? _held;
    private long _heldSince;

    private long HubNow => _client?.ServerNow ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Settings › Devices: what was heard last on another device is ready here.</summary>
    public bool FollowsSession
    {
        get => _settings.Values.SessionFollows;
        set
        {
            if (_settings.Values.SessionFollows == value) return;
            _settings.Values.SessionFollows = value;
            _settings.Save();
            RaiseChanged();
        }
    }

    /// <summary>The saved queue is back at launch: from now on it counts.</summary>
    public void QueueIsBack()
    {
        if (_queueIsBack) return;
        _queueIsBack = true;
        SchedulePublish();
        FollowSession();
    }

    private void Hold(string device) => (_held, _heldSince) = (device, HubNow);

    private void FollowSession()
    {
        if (!_queueIsBack || _client is not { State: HubConnectionState.Connected } client || !FollowsSession || _player.IsPlaying) return;
#if DEBUG
        if (_testRemote is not null) return;
#endif
        if (App.Services.Sync.IsActive || App.Services.Party.State is not null) return;
        _holdTimer.Stop();
        if (ActiveRemote is { } shown)
        {
            // Later, unless it goes on there.
            if (StateOf(shown.Id) is { } state && !Plays(shown.Id, state))
            {
                _holdTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1000, Math.Max(_heldSince, state.PlayedAt ?? 0) + H.SessionFollow.HoldsMs - HubNow + 500));
                _holdTimer.Start();
            }
            return;
        }
        if (_session.Follow(client.States.Where(s => s.Key != DeviceId), HubNow) is not { } source) return;
        Log.Info($"hub: going on here with what was heard on {Devices.FirstOrDefault(d => d.Id == source)?.Name ?? source}");
        SchedulePublish();
    }
}
