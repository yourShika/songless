using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// What plays for this user, wherever: this PC's player, or, when another device (the iPhone) is the active one on the
/// Songless Hub and plays while this PC doesn't, that device's song. Overtone reads this, so Discord shows the iPhone's
/// song the same way as this PC's.
/// </summary>
public sealed class DevicesNowPlayingSource : INowPlayingSource
{
    private readonly INowPlayingSource _local;
    private readonly PlayerController _player;
    private readonly HubService _hub;
    private string _lastKey = "";

    public DevicesNowPlayingSource(INowPlayingSource local, PlayerController player, HubService hub)
    {
        _local = local;
        _player = player;
        _hub = hub;
        local.Changed += () => Changed?.Invoke();
        // The hub changes for many reasons (presence, other devices); pass on only what changes the answer.
        hub.Changed += () =>
        {
            var key = Key(Current);
            if (key == _lastKey) return;
            _lastKey = key;
            Changed?.Invoke();
        };
    }

    public event Action? Changed;

    public NowPlayingSnapshot? Current
    {
        get
        {
            if (_hub.ActiveRemote is { } device && _hub.StateOf(device.Id) is { Track: { } wire } state
                && (state.IsPlaying || !_player.IsPlaying) && HubTracks.FromHub(wire) is { } track)
            {
                return new NowPlayingSnapshot
                {
                    Track = track,
                    Position = _hub.LivePosition(state),
                    Duration = track.Duration,
                    IsPlaying = state.IsPlaying,
                    Rate = state.Rate ?? 1,
                    Repeats = state.Repeat == "one",
                    Device = device.Name,
                };
            }
            return _local.Current;
        }
    }

    private static string Key(NowPlayingSnapshot? s) =>
        s is null ? "" : $"{s.Device}|{s.Track.Id}|{s.IsPlaying}|{s.Rate}|{(int)(s.Position / 3)}";
}
