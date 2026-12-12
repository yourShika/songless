using OpenMusic.Core;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// Play, pause, skip, seek and volume for whatever the bottom bar shows: this PC, or (remote mode) another device on the
/// Songless Hub that is the active one while this PC isn't playing. Space, the shortcuts, the media keys and the taskbar
/// buttons all go through here, so they always control the same thing as the bar. Full screen shows this PC's song: its
/// controls, and the keys while it is open, use the "Here" members, which never go to another device.
/// </summary>
public static class Transport
{
    private static PlayerController Player => App.Services.Player;
    private static HubService Hub => App.Services.Hub;

    /// <summary>The device the bar controls instead of this PC, and its state; null when it controls this PC.</summary>
    public static (H.DeviceView Device, H.PlaybackState State)? Remote =>
        !Player.IsPlaying && Hub.ActiveRemote is { } device && Hub.StateOf(device.Id) is { Track: not null } state ? (device, state) : null;

    public static bool IsRemote => Remote is not null;

    public static void TogglePlayPause()
    {
        if (Remote is { } r) Send(r.Device, r.State.IsPlaying ? H.CommandKinds.Pause : H.CommandKinds.Play);
        else Player.TogglePlayPause();
    }

    public static void Play()
    {
        if (Remote is { } r) Send(r.Device, H.CommandKinds.Play);
        else Player.Resume();
    }

    public static void Pause()
    {
        if (Remote is { } r) Send(r.Device, H.CommandKinds.Pause);
        else Player.Pause();
    }

    public static void Next()
    {
        if (Remote is { } r) Send(r.Device, H.CommandKinds.Next);
        else Player.Next();
    }

    public static void Previous()
    {
        if (Remote is { } r) Send(r.Device, H.CommandKinds.Previous);
        else Player.Previous();
    }

    /// <summary>Seeks <paramref name="seconds"/> forward (negative: back).</summary>
    public static void SeekBy(double seconds)
    {
        if (Remote is { } r)
        {
            var length = (r.State.Track?.DurationMs ?? long.MaxValue) / 1000.0;
            var target = Math.Clamp(Hub.LivePosition(r.State) + seconds, 0, length);
            _ = Hub.RemoteAsync(r.Device.Id, H.CommandKinds.Seek, positionMs: (long)(target * 1000));
        }
        else SeekByHere(seconds);
    }

    public static void SeekByHere(double seconds)
    {
        if (Player.Current is null) return;
        var length = Player.Duration ?? Player.Current.Duration ?? double.MaxValue;
        Player.Seek(Math.Clamp(Player.CurrentTime + seconds, 0, Math.Max(0, length - 1)));
    }

    /// <summary>The volume, 0…1, of what the bar controls.</summary>
    public static double Volume => Remote is { } r ? r.State.Volume ?? 1 : Player.Volume;

    public static void SetVolume(double volume)
    {
        volume = Math.Clamp(volume, 0, 1);
        if (Remote is { } r) _ = Hub.RemoteAsync(r.Device.Id, H.CommandKinds.SetVolume, volume: volume);
        else Player.Volume = (float)volume;
    }

    public static void VolumeBy(double delta) => SetVolume(Volume + delta);

    /// <summary>The volume before muting, to come back to (per target: a remote device keeps its own).</summary>
    private static double _unmuted = 0.6;
    private static double _remoteUnmuted = 0.6;

    public static bool IsMuted => Volume <= 0.001;

    /// <summary>Mutes, or brings the volume back to where it was before.</summary>
    public static void ToggleMute()
    {
        if (!IsRemote)
        {
            ToggleMuteHere();
            return;
        }
        if (IsMuted)
        {
            SetVolume(_remoteUnmuted);
            return;
        }
        _remoteUnmuted = Volume;
        SetVolume(0);
    }

    /// <summary>This PC's own volume, whatever the bar controls: for full screen, which shows this PC's song.</summary>
    public static double VolumeHere
    {
        get => Player.Volume;
        set => Player.Volume = (float)Math.Clamp(value, 0, 1);
    }

    public static void ToggleMuteHere()
    {
        if (VolumeHere > 0.001)
        {
            _unmuted = VolumeHere;
            VolumeHere = 0;
        }
        else VolumeHere = _unmuted;
    }

    private static void Send(H.DeviceView device, string kind) => _ = Hub.RemoteAsync(device.Id, kind);
}
