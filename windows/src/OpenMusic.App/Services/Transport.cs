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

    // MARK: Like, shuffle, repeat

    public static void ToggleLike()
    {
        if (Remote is { } r) ToggleLikeOn(r.Device);
        else ToggleLikeHere();
    }

    public static void ToggleShuffle()
    {
        if (Remote is { } r) ToggleShuffleOn(r.Device);
        else ToggleShuffleHere();
    }

    public static void CycleRepeat()
    {
        if (Remote is { } r) CycleRepeatOn(r.Device);
        else CycleRepeatHere();
    }

    public static void ToggleLikeHere() => _ = App.Services.PlayerViewModel.ToggleLike();
    public static void ToggleShuffleHere() => Player.Shuffle = !Player.Shuffle;
    public static void CycleRepeatHere() => App.Services.PlayerViewModel.CycleRepeat();

    /// <summary>The heart of the song on another device. One it doesn't tell (its service has none) can't be changed.</summary>
    public static void ToggleLikeOn(H.DeviceView device) =>
        Ask(device, H.CommandKinds.Like, Hub.StateOf(device.Id) is { Track: { } song, Liked: { } liked } ? new() { Kind = H.CommandKinds.Like, Track = song, Liked = !liked } : null);

    public static void ToggleShuffleOn(H.DeviceView device) =>
        Ask(device, H.CommandKinds.SetShuffle, new() { Kind = H.CommandKinds.SetShuffle, Shuffle = Hub.StateOf(device.Id)?.Shuffle != true });

    public static void CycleRepeatOn(H.DeviceView device) =>
        Ask(device, H.CommandKinds.SetRepeat, new() { Kind = H.CommandKinds.SetRepeat, Repeat = Hub.StateOf(device.Id)?.Repeat switch { "all" => "one", "one" => "off", _ => "all" } });

    /// <summary>Says so when the device can't do it: this PC's own song, which nobody sees then, stays as it is.</summary>
    private static void Ask(H.DeviceView device, string kind, H.HubCommand? command)
    {
        if (command is not null && Hub.Runs(device, kind)) _ = Hub.AskAsync(device, command);
        else ShellPage.Current?.ShowNotice(Strings.F("{0} can't do that.", device.Name), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
    }

    // MARK: Songs picked on this PC

    /// <summary>The device a song picked last goes to, until it answers: it may not say yet that it plays.</summary>
    private static string? _startingOn;
    private static int _starts;

    /// <summary>The device that plays the songs picked here: while the bar shows another device playing, that one. Paused, this
    /// PC plays them.</summary>
    private static (H.DeviceView Device, H.PlaybackState State)? PlayTarget =>
        Remote is { } r && (r.State.IsPlaying || r.Device.Id == _startingOn) ? r : null;

    public static bool PlaysThere => PlayTarget is not null;

    /// <summary>Plays <paramref name="songs"/> from <paramref name="index"/> on the device that plays now; false when that is
    /// this PC. Every start by the listener asks here (<see cref="PlayerController.StartsElsewhere"/>).</summary>
    public static bool PlayThere(IReadOnlyList<QueueEntry> songs, int index, double position = 0)
    {
        if (PlayTarget is not { } r || index < 0 || index >= songs.Count) return false;
        _ = PlayOnAsync(r.Device, songs, index, position);
        return true;
    }

    /// <summary>Plays a song of this PC's queue, where the music plays now.</summary>
    public static void Jump(Guid uid)
    {
        var queue = Player.Queue;
        for (var i = 0; i < queue.Count; i++)
            if (queue[i].Uid == uid && PlayThere(queue, i)) return;
        Player.Jump(uid);
    }

    /// <summary>A press on a song a list shows as this PC's current one: pauses it or goes on. False when another device plays
    /// something else: the press starts the song there.</summary>
    public static bool ToggleIfCurrent(Track song)
    {
        if (PlayTarget is { } r)
        {
            if (r.State.Track is not { } there || HubTracks.Key(there) != HubTracks.Key(song)) return false;
            TogglePlayPause();
            return true;
        }
        if (Player.Current?.Id != song.Id) return false;
        Player.TogglePlayPause();
        return true;
    }

    private static async Task PlayOnAsync(H.DeviceView device, IReadOnlyList<QueueEntry> songs, int index, double position)
    {
        var (start, count) = H.QueuePlaces.Window(songs.Count, index, before: 50, after: 400);
        var queue = songs.Skip(start).Take(count).Select(e => HubTracks.ToHub(e.Track)).ToList();
        var mine = ++_starts;
        _startingOn = device.Id;
        var worked = await Hub.RemoteAsync(device.Id, new H.HubCommand
        {
            Kind = H.CommandKinds.PlayTrack, Track = queue[index - start], Queue = queue, Index = index - start, PositionMs = (long)(position * 1000),
        });
        // A song picked after it took its place: its failure is no news.
        if (mine != _starts) return;
        _startingOn = null;
        if (!worked) Hub.ShowProblem();
    }

    private static void Send(H.DeviceView device, string kind) => _ = Hub.RemoteAsync(device.Id, kind);
}
