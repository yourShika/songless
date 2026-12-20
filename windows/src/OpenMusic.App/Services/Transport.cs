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

    /// <summary>What was sent last, for the songs that follow it (<see cref="SendMore"/>): where to, which songs, and the
    /// commands still on their way.</summary>
    private static H.DeviceView? _sentTo;
    private static readonly HashSet<string> _sent = [];
    private static Task _sending = Task.CompletedTask;

    /// <summary>The device that plays the songs picked here: while the bar shows another device playing, that one. Paused, or
    /// without a connection to the hub, this PC plays them.</summary>
    private static (H.DeviceView Device, H.PlaybackState State)? PlayTarget =>
        Remote is { } r && Hub.Reaches && (r.State.IsPlaying || r.Device.Id == _startingOn) ? r : null;

    public static bool PlaysThere => PlayTarget is not null;

    /// <summary>Plays <paramref name="songs"/> from <paramref name="index"/> on the device that plays now; false when that is
    /// this PC. Every start by the listener asks here (<see cref="PlayerController.StartsElsewhere"/>).</summary>
    public static bool PlayThere(IReadOnlyList<QueueEntry> songs, int index, double position = 0)
    {
        if (PlayTarget is not { } r || index < 0 || index >= songs.Count) return false;
        var (start, count) = H.QueuePlaces.Window(songs.Count, index, before: 50, after: 400);
        var queue = songs.Skip(start).Take(count).Select(e => HubTracks.ToHub(e.Track)).ToList();
        _sentTo = r.Device;
        _sent.Clear();
        _sent.UnionWith(queue.Select(HubTracks.Key));
        _sending = PlayOnAsync(r.Device, queue, index - start, position);
        // One command carries only so many: the others follow it.
        SendMore([.. songs.Skip(start + count).Select(e => e.Track)]);
        return true;
    }

    /// <summary>Songs that belong after the ones sent last: they go to the end of that device's queue, while it still plays
    /// those.</summary>
    public static void SendMore(IReadOnlyList<Track> songs)
    {
        if (songs.Count > 0 && _sentTo is { } device) _sending = SendMoreAsync(_sending, device, _starts, songs);
    }

    private static async Task SendMoreAsync(Task before, H.DeviceView device, int start, IReadOnlyList<Track> songs)
    {
        await before;
        if (!Hub.Runs(device, H.CommandKinds.QueueAdd)) return;
        // Its answer may come before what it plays. Something picked on the device itself gets none of these songs.
        for (var wait = 0; !PlaysSent(); wait++)
        {
            if (start != _starts || wait == 10) return;
            await Task.Delay(300);
        }
        foreach (var (from, count) in H.QueuePlaces.Pieces(songs.Count, next: false))
        {
            if (start != _starts || !PlaysSent()) return;
            var piece = songs.Skip(from).Take(count).Select(HubTracks.ToHub).ToList();
            if (!await Hub.RemoteAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.QueueAdd, Tracks = piece })
                && Hub.LastReason != H.CommandFailureReasons.ProviderUnavailable) return;
            if (start == _starts) _sent.UnionWith(piece.Select(HubTracks.Key));
        }

        bool PlaysSent() => Hub.StateOf(device.Id)?.Track is { } now && _sent.Contains(HubTracks.Key(now));
    }

    /// <summary>Plays a song now and goes on with the queue after it, where the music plays now (a song of the history).</summary>
    public static void PlayNow(Track song, PlaybackContext? context)
    {
        if (PlayTarget is not { } r) Player.PlayNow(song, context);
        else if (!Hub.Runs(r.Device, H.CommandKinds.QueueNext)) PlayThere([new QueueEntry(song, context: context)], 0);
        else
        {
            _sentTo = null;
            _sending = PlayNowOnAsync(r.Device, song);
        }
    }

    private static async Task PlayNowOnAsync(H.DeviceView device, Track song)
    {
        var mine = ++_starts;
        _startingOn = device.Id;
        var worked = await Hub.RemoteAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.QueueNext, Tracks = [HubTracks.ToHub(song)] });
        if (mine != _starts) return;
        if (worked) worked = await Hub.RemoteAsync(device.Id, H.CommandKinds.Next);
        if (mine != _starts) return;
        _startingOn = null;
        if (!worked) Hub.ShowProblem();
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

    private static async Task PlayOnAsync(H.DeviceView device, List<H.Track> queue, int index, double position)
    {
        var mine = ++_starts;
        _startingOn = device.Id;
        var sending = Hub.RemoteAsync(device.Id, new H.HubCommand
        {
            Kind = H.CommandKinds.PlayTrack, Track = queue[index], Queue = queue, Index = index, PositionMs = (long)(position * 1000),
        });
        var moves = Hub.Moves;
        var worked = await sending;
        // A phone that can't play the song stops at the next one, as for music moved to it while another device plays on.
        // Nothing plays here: it goes on.
        if (!worked && moves == Hub.Moves && Hub.LastReason == H.CommandFailureReasons.PlaybackFailed
            && Hub.StateOf(device.Id) is { Track: { } now } && HubTracks.Key(now) != HubTracks.Key(queue[index]))
            worked = await Hub.RemoteAsync(device.Id, H.CommandKinds.Play);
        // A song picked after it took its place.
        if (mine != _starts) return;
        _startingOn = null;
        // Next, or a song of its queue, came before it had started: its failure is no news.
        if (!worked && moves == Hub.Moves) Hub.ShowProblem();
    }

    private static void Send(H.DeviceView device, string kind) => _ = Hub.RemoteAsync(device.Id, kind);
}
