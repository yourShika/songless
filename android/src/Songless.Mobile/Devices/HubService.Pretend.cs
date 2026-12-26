using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>A made-up hub for the demo's screenshots: devices and what they play, without any network.</summary>
public sealed partial class HubService
{
    private sealed record Made(string Me, List<H.DeviceView> Devices, Dictionary<string, H.PlaybackState> States)
    {
        public string? Active { get; set; }
        public string? Account { get; init; }
        public string? Host { get; init; }
        public DateTimeOffset? Synced { get; init; }
        public bool IsLibraryOnly { get; init; }
    }

    private Made? _pretended;
    private bool IsPretending => _pretended is not null;
    private string? PretendedId => _pretended?.Me;

    /// <summary>Only in the demo.</summary>
    /// <param name="account">Signed in with this name, at <paramref name="host"/>.</param>
    /// <param name="syncsOnly">Away from home, through the internet.</param>
    public void Pretend(string me, IEnumerable<H.DeviceView> devices, IEnumerable<KeyValuePair<string, H.PlaybackState>> states, string? active, H.PartyState? party = null, H.SyncState? group = null,
        string? account = null, string? host = null, DateTimeOffset? synced = null, bool syncsOnly = false)
    {
        if (!_model.IsDemo) return;
        _pretended = new Made(me, [.. devices], new Dictionary<string, H.PlaybackState>(states)) { Active = active, Account = account, Host = host, Synced = synced, IsLibraryOnly = syncsOnly };
        Sync.Pretended = group;
        if (party is not null) Party.Refresh(party);
        RaiseChanged();
    }

    public void StopPretending()
    {
        if (_pretended is null) return;
        (_pretended, Sync.Pretended) = (null, null);
        RaiseChanged();
    }

    /// <summary>A command to a made-up device changes only its made-up state.</summary>
    private bool PretendRun(string device, H.HubCommand command)
    {
        if (_pretended is not { } made || !made.States.TryGetValue(device, out var state)) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        state = state with { PositionMs = state.LivePositionMs(now), PositionAt = now };
        made.States[device] = command.Kind switch
        {
            H.CommandKinds.Play => state with { IsPlaying = true },
            H.CommandKinds.Pause => state with { IsPlaying = false },
            H.CommandKinds.Seek => state with { PositionMs = command.PositionMs ?? 0 },
            H.CommandKinds.SetVolume => state with { Volume = command.Volume },
            H.CommandKinds.SetShuffle => state with { Shuffle = command.Shuffle },
            H.CommandKinds.SetRepeat => state with { Repeat = command.Repeat },
            H.CommandKinds.Like => state with { Liked = command.Liked },
            H.CommandKinds.PlayTrack => state with { Track = command.Track, IsPlaying = true, PositionMs = command.PositionMs ?? 0, Shuffle = false,
                Queue = command.Queue is { } queue ? new H.QueueSnapshot { Tracks = queue, Index = command.Index ?? 0, Start = 0, Total = queue.Count } : null },
            _ => state,
        };
        RaiseChanged();
        return true;
    }

    private bool PretendTransfer(string from, string to)
    {
        if (_pretended is not { } made) return false;
        made.Active = to;
        SelectedRemote = to == made.Me ? null : to;
        return true;
    }
}
