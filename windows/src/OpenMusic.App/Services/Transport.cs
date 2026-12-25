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
        // A device that loads its next song plays: Pause, as its bar shows.
        if (Remote is { } r) Send(r.Device, Hub.Plays(r.Device.Id, r.State) ? H.CommandKinds.Pause : H.CommandKinds.Play);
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
        if (Remote is { } r)
        {
            if (HasVolume(r.Device, r.State)) _ = Hub.RemoteAsync(r.Device.Id, H.CommandKinds.SetVolume, volume: volume);
        }
        else Player.Volume = (float)volume;
    }

    /// <summary>Whether a device's volume can be set from here: an iPhone refuses it (iOS doesn't let an app set the
    /// volume; the iPhone and Android apps leave the slider out for it), and a device that tells no volume has none.</summary>
    public static bool HasVolume(H.DeviceView device, H.PlaybackState state) => device.Kind != H.DeviceKinds.IPhone && state.Volume is not null;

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

    /// <summary>Counts the lists sent. A song of the history (<see cref="PlayNow"/>) leaves the list in place.</summary>
    private static int _lists;

    /// <summary>What was sent last, for the songs that follow it (<see cref="SendMore"/>): where to, which songs, and the
    /// commands still on their way.</summary>
    private static H.DeviceView? _sentTo;
    private static readonly HashSet<string> _sent = [];
    /// <summary>The entries sent, the picked one first, and the song of the history picked since: what the song there plays from
    /// (<see cref="PlaysThereFrom"/>).</summary>
    private static IReadOnlyList<QueueEntry> _sentFrom = [];
    private static string? _sentAlone;
    private static bool _sentShuffled;
    private static Task _sending = Task.CompletedTask;
    private static Task _picking = Task.CompletedTask;

    /// <summary>A list on its way: shuffle will be as it was sent, whatever the device says meanwhile.</summary>
    private static bool _listStarting;

    /// <summary>The device that plays the songs picked here: while the bar shows another device playing, or loading its next
    /// song, that one. Paused, or without a connection to the hub, this PC plays them.</summary>
    private static (H.DeviceView Device, H.PlaybackState State)? PlayTarget
    {
        get
        {
            if (!Hub.Reaches) return null;
            if (Remote is { } r) return Hub.Plays(r.Device.Id, r.State) || r.Device.Id == _startingOn ? r : null;
            // The bar may be this PC's again while that device loads. In sync it is, too: this PC plays along.
            return !Player.IsPlaying && App.Services.Sync?.IsActive != true
                && Hub.Devices.FirstOrDefault(d => d.Online && d.Id != Hub.DeviceId && Hub.Loads(d.Id)) is { } device
                && Hub.StateOf(device.Id) is { Track: not null } state ? (device, state) : null;
        }
    }

    /// <summary>Whether the device the bar controls plays (also while it loads its next song): its label, its Play/Pause
    /// button and the tray menu go by this.</summary>
    public static bool RemotePlays => Remote is { } r && Hub.Plays(r.Device.Id, r.State);

    public static bool PlaysThere => PlayTarget is not null;

    /// <summary>Whether shuffle is on at the device that plays now; null when that is this PC.</summary>
    public static bool? ShufflesThere => PlayTarget is not { } r ? null : _listStarting ? _sentShuffled : r.State.Shuffle;

    /// <summary>Plays <paramref name="songs"/> from <paramref name="index"/> on the device that plays now; false when that is
    /// this PC. Every start by the listener asks here (<see cref="PlayerController.StartsElsewhere"/>).</summary>
    public static bool PlayThere(IReadOnlyList<QueueEntry> songs, int index, double position = 0, bool shuffled = false)
    {
        if (PlayTarget is not { } r || index < 0 || index >= songs.Count) return false;
        // Lists that still load, to play or to follow the last one, are out of date now.
        Player.ListTakenElsewhere();
        var (start, count) = H.QueuePlaces.Window(songs.Count, index, before: 50, after: 400);
        var queue = songs.Skip(start).Take(count).Select(HubTracks.ToHub).ToList();
        _lists++;
        _sentTo = r.Device;
        _sentShuffled = shuffled;
        _listStarting = true;
        _sent.Clear();
        _sent.UnionWith(queue.Select(HubTracks.Original));
        (_sentFrom, _sentAlone) = ([songs[index], .. songs], null);
        _sending = PlayOnAsync(r.Device, queue, index - start, position);
        // One command carries only so many: the others follow it.
        SendMore([.. songs.Skip(start + count).Select(e => e.Track)]);
        return true;
    }

    /// <summary>Goes on with this PC's queue, where the music plays now. One that played to its end starts again, as
    /// <see cref="PlayerController.Resume"/> does it.</summary>
    public static void ResumeQueue()
    {
        var ended = Player.State == PlaybackState.Ended;
        if (!PlayThere(Player.Queue, ended ? 0 : Player.CurrentIndex ?? -1, ended ? 0 : Player.CurrentTime)) Player.Resume();
    }

    /// <summary>Songs that belong after the ones sent last: they go on after that device's list, before songs that wait
    /// behind its end, while it still plays those.</summary>
    public static void SendMore(IReadOnlyList<Track> songs)
    {
        if (songs.Count == 0 || _sentTo is not { } device) return;
        if (_sentShuffled)
        {
            var mixed = songs.ToArray();
            Random.Shared.Shuffle(mixed);
            songs = mixed;
        }
        _sending = SendMoreAsync(_sending, device, _lists, songs);
    }

    private static async Task SendMoreAsync(Task before, H.DeviceView device, int list, IReadOnlyList<Track> songs)
    {
        await before;
        if (!Hub.Runs(device, H.CommandKinds.QueueAdd)) return;
        // Its answer may come before what it plays. Something picked on the device itself gets none of these songs.
        for (var wait = 0; !PlaysSent(); wait++)
        {
            if (!IsSent() || wait == 10) return;
            await Task.Delay(300);
        }
        foreach (var (from, count) in H.QueuePlaces.Pieces(songs.Count, next: false))
        {
            if (!IsSent() || !PlaysSent()) return;
            var piece = songs.Skip(from).Take(count).Select(HubTracks.ToHub).ToList();
            if (!await Hub.RemoteAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.QueueAdd, Tracks = piece })
                && Hub.LastReason != H.CommandFailureReasons.ProviderUnavailable) return;
            if (IsSent()) _sent.UnionWith(piece.Select(HubTracks.Original));
        }

        // Nothing was sent when the start failed.
        bool IsSent() => list == _lists && _sentTo is not null;
        bool PlaysSent() => Hub.StateOf(device.Id)?.Track is { } now && _sent.Contains(HubTracks.Original(now));
    }

    /// <summary>Plays a song now and goes on with the queue after it, where the music plays now (a song of the history).</summary>
    public static void PlayNow(Track song, PlaybackContext? context)
    {
        if (PlayTarget is not { } r) Player.PlayNow(song, context);
        else if (!Hub.Runs(r.Device, H.CommandKinds.QueueNext)) PlayThere([new QueueEntry(song, context: context)], 0);
        else
        {
            var sent = HubTracks.ToHub(song);
            // A list still loading, to be played, is out of date. Songs on their way still go into the same queue.
            Player.BeginStart();
            _sent.Add(HubTracks.Original(sent));
            _sentAlone = HubTracks.Original(sent);
            _picking = PlayNowOnAsync(_picking, r.Device, sent);
        }
    }

    private static async Task PlayNowOnAsync(Task before, H.DeviceView device, H.Track song)
    {
        var mine = ++_starts;
        var list = _lists;
        _startingOn = device.Id;
        // One after the other: of two quick picks the first would wait behind the second and play after it.
        await before;
        if (mine != _starts) return;
        var worked = await Hub.RemoteAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.QueueNext, Tracks = [song] });
        if (list != _lists) return;
        if (worked) worked = await Hub.RemoteAsync(device.Id, H.CommandKinds.Next);
        if (worked && list == _lists) await LeaveRepeatOneAsync(device);
        if (mine != _starts) return;
        _startingOn = null;
        if (!worked) Hub.ShowProblem();
    }

    /// <summary>Plays a song of this PC's queue, where the music plays now, in the order it has here then.</summary>
    public static void Jump(Guid uid)
    {
        if (PlaysThere && Player.QueueForJump(uid) is { } there && PlayThere(there.Queue, there.Index)) return;
        Player.Jump(uid);
    }

    /// <summary>A press on a song in a list: pauses it or goes on when it plays from that list (<paramref name="page"/>, null for
    /// one that marks its song wherever it plays from). False when it doesn't: the press starts the song there.</summary>
    public static bool ToggleIfCurrent(Track song, PlaybackContext? page)
    {
        if (PlayTarget is { } r)
        {
            if (r.State.Track is not { } there || HubTracks.Original(there) != HubTracks.Original(HubTracks.ToHub(song))
                || !PlaybackContext.Marks(PlaysThereFrom(r.Device, HubTracks.Original(there)), page)) return false;
            TogglePlayPause();
            return true;
        }
        if (Player.CurrentEntry?.IsRow(song, page) != true) return false;
        Player.TogglePlayPause();
        return true;
    }

    /// <summary>This PC's music was moved to another device: what was sent before is over there, also when it went to the same
    /// one.</summary>
    public static void MusicMoved()
    {
        (_sentTo, _sentFrom, _sentAlone) = (null, [], null);
        _sent.Clear();
    }

    /// <summary>What the song on another device plays from, as far as this PC knows: a device doesn't tell. It is known for the
    /// list sent from here. Without one, a song of this PC's queue was moved there with it and plays from where it did here: the
    /// current one first, for that device may have gone on since.</summary>
    private static PlaybackContext? PlaysThereFrom(H.DeviceView device, string song)
    {
        if (_sentTo?.Id == device.Id && _sent.Contains(song))
            // Songs that followed the list (its later pages) are the list's.
            return song == _sentAlone ? null : (_sentFrom.FirstOrDefault(IsSong) ?? _sentFrom.FirstOrDefault())?.Context;
        return (Player.CurrentEntry is { } own && IsSong(own) ? own : Player.Queue.FirstOrDefault(IsSong))?.Context;

        bool IsSong(QueueEntry entry) => HubTracks.Original(HubTracks.ToHub(entry)) == song;
    }

    private static async Task PlayOnAsync(H.DeviceView device, List<H.Track> queue, int index, double position)
    {
        var mine = ++_starts;
        var (list, shuffled) = (_lists, _sentShuffled);
        _startingOn = device.Id;
        var sending = Hub.RemoteAsync(device.Id, new H.HubCommand
        {
            Kind = H.CommandKinds.PlayTrack, Track = queue[index], Queue = queue, Index = index, PositionMs = (long)(position * 1000),
            // In order: without the word another PC keeps its shuffle on. Shuffled, it takes the songs in the order they come,
            // and shuffle is set afterwards.
            Shuffle = shuffled ? null : false,
        });
        var moves = Hub.Moves;
        var worked = await sending;
        // A phone that can't play the song stops at the next one, as for music moved to it while another device plays on.
        // Nothing plays here: it goes on.
        if (!worked && moves == Hub.Moves && Hub.LastReason == H.CommandFailureReasons.PlaybackFailed
            && Hub.StateOf(device.Id) is { Track: { } now } && HubTracks.Original(now) != HubTracks.Original(queue[index]))
            worked = await Hub.RemoteAsync(device.Id, H.CommandKinds.Play);
        if (list == _lists)
        {
            if (!worked && moves == Hub.Moves) _sentTo = null;
            else
            {
                // Older versions keep Repeat One.
                if (shuffled && Hub.Runs(device, H.CommandKinds.SetShuffle))
                    await Hub.RemoteAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.SetShuffle, Shuffle = true });
                if (list == _lists) await LeaveRepeatOneAsync(device);
            }
            if (list == _lists) _listStarting = false;
        }
        // A song picked after it took its place.
        if (mine != _starts) return;
        _startingOn = null;
        // Pause, Next or a song of its queue came before it had started: its failure is no news.
        if (!worked && moves == Hub.Moves) Hub.ShowProblem();
    }

    /// <summary>A picked song ends Repeat One, as on this PC.</summary>
    private static Task LeaveRepeatOneAsync(H.DeviceView device) =>
        Hub.StateOf(device.Id)?.Repeat == "one" && Hub.Runs(device, H.CommandKinds.SetRepeat)
            ? Hub.RemoteAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.SetRepeat, Repeat = "off" })
            : Task.CompletedTask;

    private static void Send(H.DeviceView device, string kind) => _ = Hub.RemoteAsync(device.Id, kind);
}
