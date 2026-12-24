using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>Another device's playback, shown and controlled from here.</summary>
public sealed record RemotePlayback(H.DeviceView Device, H.PlaybackState State, H.Track Track)
{
    /// <summary>It plays: it says so, or it loads its next song (until that sounds it says it doesn't, as when somebody paused
    /// it). What it shows and Play/Pause go by this, the time by <c>State.IsPlaying</c>.</summary>
    public bool Plays { get; init; } = State.IsPlaying;

    /// <summary>The songs after the current one that came along, each with its place in the device's queue (null from an
    /// older app, whose songs can only be looked at).</summary>
    public IReadOnlyList<(int? Index, H.Track Track)> Upcoming => State.Queue is not { } queue ? []
        : [.. queue.Tracks.Select((t, i) => (queue.Start is { } start ? start + i : (int?)null, t)).Skip(Math.Max(0, queue.Index) + 1)];

    /// <summary>How many more wait behind those.</summary>
    public int UpcomingBeyond => State.Queue is { Total: { } total } queue ? Math.Max(0, total - (queue.Start ?? 0) - queue.Tracks.Count) : 0;
}

/// <summary>What this phone plays, published; the commands the others send, run here; and the commands and transfers to
/// them (HubSession.swift, HubRemoteControl.swift).</summary>
public sealed partial class HubService
{
    /// <summary>The device the listener moved to or picked in Devices: shown as the remote even while paused.</summary>
    public string? SelectedRemote
    {
        get;
        private set => (field, _heldSince) = (value, HubNow);
    }
    /// <summary>The device a transfer to is under way, for a spinner.</summary>
    public string? BusyDevice { get; private set; }

    /// <summary>Playback started here before the hub was connected: whoever played then pauses once it is. Not for a
    /// connection that only comes back much later.</summary>
    private DateTime? _startedUnconnected;
    /// <summary>Commands from other devices under way: playback they start doesn't pause the others.</summary>
    private int _runningCommands;
    private H.PlaybackState? _published;
    private PlayerController.LoadFailure? _failure;
    private string? _answeredOffer;

    /// <summary>This phone plays in sync now: no device is picked any more.</summary>
    internal void ForgetRemote() => SelectedRemote = null;

    // MARK: The remote

    /// <summary>The device shown and controlled from here: the active one while it plays, the one picked in Devices, or the
    /// one whose player is open; also one paused a moment ago on the device itself (<see cref="PausedThere"/>). Null while this
    /// phone plays itself, or plays in sync: then the player is its own.</summary>
    public RemotePlayback? Remote => _player.IsPlaying || Sync.IsActive ? null : RemoteCandidate;

    private RemotePlayback? RemoteCandidate => Controlled ?? PausedThere;

    /// <summary>The device that played last and was paused there a moment ago, while what it played hasn't gone on here
    /// (<see cref="FollowSession"/>): "Continue on Every Device" is off, or this phone can't play the song. One that offers its
    /// music has <see cref="Offer"/>.</summary>
    private RemotePlayback? PausedThere =>
        IsConnected && ActiveDeviceId is { } id && id != DeviceId && Devices.FirstOrDefault(d => d.Id == id) is { Online: true } device
        && StateOf(id) is { Track: { } track, PlayedAt: { } playedAt, IsPlaying: false } state && state.Offered != true
        && playedAt > (_session.PlayedAt ?? 0) && H.SessionFollow.Holds(state, 0, HubNow) ? new RemotePlayback(device, state, track) : null;

    /// <summary>The device that plays, or that is controlled from here.</summary>
    private RemotePlayback? Controlled
    {
        get
        {
            foreach (var id in (string?[])[ActiveDeviceId, SelectedRemote, _watched])
            {
                if (id is null || id == DeviceId) continue;
                // An open player stays while its device pauses, and through a short break in the connection.
                var held = id == _watched && !_watchLost;
                if (!IsConnected && !held) continue;
                if (Devices.FirstOrDefault(d => d.Id == id) is not { } device || !device.Online && !held) continue;
                if (StateOf(id) is not { Track: { } track } state) continue;
                var plays = Plays(id, state);
                if (plays || held || id == SelectedRemote && (!FollowsSession || H.SessionFollow.Holds(state, _heldSince, HubNow))) return new RemotePlayback(device, state, track) { Plays = plays };
            }
            return null;
        }
    }

    /// <summary>What the other devices play, also while one loads its next song (<see cref="RemotePlayback.Plays"/>).</summary>
    private readonly RemotePlaying _remotePlaying = new();
    private DispatcherTimer? _loadEndTimer, _pauseEndTimer;

    /// <summary>Whether the device plays: it says so, or it loads its next song.</summary>
    public bool Plays(string device, H.PlaybackState state) => _remotePlaying.Plays(device, state.IsPlaying, DateTimeOffset.UtcNow);

    /// <summary>What the devices say now, before anybody is told of the change; told again once a load seen is no longer
    /// taken for one.</summary>
    private void SeeStates()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var id in Devices.Select(d => d.Id).Distinct())
            if (StateOf(id) is { } state) _remotePlaying.See(id, state.IsPlaying, state.Track is { } song ? HubTracks.Original(song) : null, now, state.Loading);
        _pauseEndTimer?.Stop();
        if (PausedThere?.State.PlayedAt is { } paused)
        {
            _pauseEndTimer ??= Once(TimeSpan.FromMinutes(1), RaiseChanged);
            _pauseEndTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(0, paused + H.SessionFollow.HoldsMs - HubNow) + 500);
            _pauseEndTimer.Start();
        }
        _loadEndTimer?.Stop();
        if (_remotePlaying.NextEnd(now) is not { } end) return;
        _loadEndTimer ??= Once(TimeSpan.FromSeconds(1), RaiseChanged);
        _loadEndTimer.Interval = end - now + TimeSpan.FromMilliseconds(100);
        _loadEndTimer.Start();
    }

    private string? _watched;
    private bool _watchLost;
    private DispatcherTimer? _watchTimer;

    /// <summary>The device whose player is open here, or null once it closed. One that goes away (a restart, the network) is
    /// shown for another half minute.</summary>
    public void Watch(string? device)
    {
        if (device == _watched) { WatchOn(); return; }
        (_watched, _watchLost) = (device, false);
        _watchTimer?.Stop();
        WatchOn();
        RaiseChanged();
    }

    private void WatchOn()
    {
        if (_watched is not { } id || Devices.FirstOrDefault(d => d.Id == id) is { } device && IsOnline(device))
        {
            _watchTimer?.Stop();
            _watchLost = false;
            return;
        }
        _watchTimer ??= Once(TimeSpan.FromSeconds(30), () => { _watchLost = true; RaiseChanged(); });
        if (!_watchTimer.IsEnabled && !_watchLost) _watchTimer.Start();
    }

    /// <summary>Where the device's song is now, in seconds.</summary>
    public double LiveSeconds(RemotePlayback remote)
    {
        var at = (_client?.LivePositionMs(remote.State) ?? remote.State.LivePositionMs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) / 1000.0;
        return remote.Track.DurationMs is > 0 and var length ? Math.Min(at, length / 1000.0) : at;
    }

    /// <summary>Whether the device runs this command: nothing else is sent, and no button shows for it.</summary>
    public bool Runs(H.DeviceView device, string kind) => IsOnline(device) && device.Runs(kind);

    /// <summary>A control of the remote (play, pause, skip, seek, volume…).</summary>
    public void Send(H.HubCommand command)
    {
        if (Remote is not { } remote) return;
        // Paused from here, it stays the one Play means.
        SelectedRemote = remote.Device.Id;
        _ = AskAsync(remote.Device.Id, command);
    }

    public void Send(string kind) => Send(new H.HubCommand { Kind = kind });

    /// <summary>Sends a command and waits until the device ran it; false when it didn't (the listener was told why).</summary>
    public async Task<bool> AskAsync(string device, H.HubCommand command)
    {
        if (command.Kind == H.CommandKinds.Pause)
        {
            // What it says next is a pause, whatever song it stands at. Shown at once: a device paused while it loads may say
            // nothing new (an older app), and Play/Pause would show Pause and send Play.
            _remotePlaying.Pause(device);
            RaiseChanged();
        }
        if (command.Kind is H.CommandKinds.Pause or H.CommandKinds.Next or H.CommandKinds.Previous or H.CommandKinds.PlayIndex) Starts.Moved();
        if (_pretended is not null) return PretendRun(device, command);
        if (_client is not { } client) return false;
        try
        {
            await client.SendCommandAsync(device, command);
            return true;
        }
        catch (Exception e)
        {
            Report(e, device);
            return false;
        }
    }

    /// <summary>Plays on <paramref name="target"/>: moves what plays here (or on the remote) there, or brings the remote's
    /// playback here; with <paramref name="from"/>, that device's. True when it plays there now; a failure was told.</summary>
    public async Task<bool> PlayOnAsync(string target, string? from = null)
    {
        if (BusyDevice is not null || DeviceId is not { } me) return false;
        string source;
        if (from is not null) source = from;
        else if (target == me)
        {
            if (RemoteCandidate is not { } there)
            {
                SelectedRemote = null;
                RaiseChanged();
                return false;
            }
            source = there.Device.Id;
        }
        else if (Remote is { } remote) source = remote.Device.Id;
        else if (_player.Current is not null)
        {
            // The hub moves what it knows: the position as of now.
            await PublishAsync(force: true);
            source = me;
        }
        else if (RemoteCandidate is { } candidate) source = candidate.Device.Id;
        else
        {
            _model.Show(L.T("Nothing is playing"), "music.note");
            return false;
        }
        if (source == target)
        {
            // Already playing there: just control it from here.
            SelectedRemote = target == me ? null : target;
            RaiseChanged();
            return true;
        }
        BusyDevice = target;
        Starts.Moved();
        RaiseChanged();
        try
        {
            if (_pretended is not null) return PretendTransfer(source, target);
            if (await Sync.InsteadOfTransferAsync(source, target) is { } done) return done;
            if (_client is not { } client) throw new HubException(HubException.Disconnected, "");
            await client.TransferAsync(source, target);
            SelectedRemote = target == me ? null : target;
            if (target == me) Watch(null);
            else _model.Show(L.F("Playing on %@", NameOf(target)), "hifispeaker.fill");
            return true;
        }
        catch (Exception e)
        {
            Report(e, target);
            return false;
        }
        finally
        {
            BusyDevice = null;
            RaiseChanged();
        }
    }

    /// <summary>"Play Next on …" and "Add to Queue on …".</summary>
    public async void QueueOn(MediaItem item, bool next, H.DeviceView device)
    {
        try
        {
            var (tracks, _) = await _model.TracksAsync(item);
            await QueueOnAsync(tracks, next, device);
        }
        catch (Exception e)
        {
            if (e is HubException) Report(e, device.Id);
            else _model.Report(e);
        }
    }

    private async Task QueueOnAsync(IReadOnlyList<Track> tracks, bool next, H.DeviceView device)
    {
        if (tracks.Count == 0) return;
        // A stand-in's original travels: the other device finds its own way to play it.
        var songs = tracks.Select(t => HubTracks.ToHub(AppModel.OriginalOf(t))).ToList();
        HubException? refused = null;
        var took = false;
        // In pieces the hub takes; nothing is left out of a long list.
        foreach (var (start, count) in H.QueuePlaces.Pieces(songs.Count, next))
        {
            var command = new H.HubCommand { Kind = next ? H.CommandKinds.QueueNext : H.CommandKinds.QueueAdd, Tracks = songs.GetRange(start, count) };
            try
            {
                if (_pretended is not null) PretendRun(device.Id, command);
                else await (_client ?? throw new HubException(HubException.Disconnected, "")).SendCommandAsync(device.Id, command);
                took = true;
            }
            catch (HubException e) when (e.Reason == H.CommandFailureReasons.ProviderUnavailable)
            {
                // Songs the device can't play are left out there; a whole piece of them doesn't end it.
                refused = e;
            }
        }
        if (!took && refused is not null) throw refused;
        _model.Show(L.F(next ? "Playing Next on %@" : "Added to the queue on %@", device.Name), next ? "text.line.first.and.arrowtriangle.forward" : "text.line.last.and.arrowtriangle.forward");
    }

    // MARK: Continue from a locked device

    /// <summary>A device that paused because it was locked and offers its music (Windows: Settings › Devices).</summary>
    public RemotePlayback? Offer
    {
        get
        {
            if (_player.IsPlaying || !IsConnected || Remote is not null) return null;
            foreach (var device in OtherDevices)
                if (device.Online && StateOf(device.Id) is { Offered: true, IsPlaying: false, Track: { } track } state
                    && !_session.Has(state) && new RemotePlayback(device, state, track) is var offer && _answeredOffer != KeyOf(offer)) return offer;
            return null;
        }
    }

    public void Dismiss(RemotePlayback offer)
    {
        _answeredOffer = KeyOf(offer);
        RaiseChanged();
    }

    /// <summary>Brings the offered music here. When it doesn't come over (the listener was told why), the offer stays.</summary>
    public async void Take(RemotePlayback offer)
    {
        if (DeviceId is { } me && await PlayOnAsync(me, offer.Device.Id)) Dismiss(offer);
    }

    /// <summary>The same offer after the device reconnects: its song and where it stopped.</summary>
    private static string KeyOf(RemotePlayback offer) => $"{offer.Device.Id}|{HubTracks.Key(offer.Track)}|{offer.State.PositionMs / 1000}";

    // MARK: This phone's playback, published

    private void PlayerChanged(string? what)
    {
        if (what is nameof(PlayerController.IsPlaying) or nameof(PlayerController.State))
        {
            var playing = _player.IsPlaying;
            if (playing && !_wasPlaying) StartedPlaying();
            if (!playing) _startedUnconnected = null;
            if (playing != _wasPlaying)
            {
                _wasPlaying = playing;
                KeepUp();
                RaiseChanged();
            }
        }
        if (what == nameof(PlayerController.CurrentTime))
        {
            // Only a jump: between the states the others carry the place on themselves.
            if (_published is not { } last || _client is not { State: HubConnectionState.Connected } client
                || Math.Abs(client.LivePositionMs(last) - _player.CurrentTime * 1000) < 2500) return;
            // On its way already: the time comes more often than the wait lasts, and would put it off for as long as it plays.
            if (_publishTimer.IsEnabled) return;
        }
        else if (what is not (nameof(PlayerController.Current) or nameof(PlayerController.CurrentIndex) or nameof(PlayerController.State) or nameof(PlayerController.IsPlaying)
            or nameof(PlayerController.Shuffle) or nameof(PlayerController.RepeatMode) or nameof(PlayerController.Queue) or nameof(PlayerController.HeardRate))) return;
        if (what != nameof(PlayerController.CurrentTime)) Party.PlayerChanged();
        SchedulePublish();
    }

    /// <summary>Only one device plays, so the remote that was playing pauses (not when a command or a transfer started this,
    /// where the hub pauses the source itself).</summary>
    private void StartedPlaying()
    {
        SelectedRemote = null;
        if (_runningCommands > 0 || Sync.IsActive || _credentials is null) return;
        if (_client is not { State: HubConnectionState.Connected } client)
        {
            _startedUnconnected = DateTime.UtcNow;
            return;
        }
        if (RemoteCandidate is not { Plays: true } candidate) return;
        _remotePlaying.Pause(candidate.Device.Id);
        Starts.Moved();
        _ = Quietly(client.PauseAsync(candidate.Device.Id));
    }

    private static async Task Quietly(Task task)
    {
        try { await task; } catch (Exception e) when (e is HubException or OperationCanceledException) { }
    }

    /// <summary>Connected: what started here shortly before counts now.</summary>
    private void TakeOver()
    {
        if (_startedUnconnected is not { } started) return;
        _startedUnconnected = null;
        if (DateTime.UtcNow - started < TimeSpan.FromMinutes(1) && _player.IsPlaying) StartedPlaying();
    }

    internal void SchedulePublish()
    {
        if (_client is not null) Restart(_publishTimer);
    }

    /// <summary>Publishes this phone's playback, unless the hub has the same already (with the position where its anchor
    /// puts it).</summary>
    private async Task PublishAsync(bool force = false)
    {
        _publishTimer.Stop();
        if (_client is not { } client) return;
        _session.Seen(client.ServerNow);
        try
        {
            if (LocalState(client) is not { } state)
            {
                _published = null;
                await client.ClearStateAsync();
                return;
            }
            if (!force && _published is { } last && KeyOf(last) == KeyOf(state) && Math.Abs(client.LivePositionMs(last) - state.PositionMs) < 1500) return;
            _published = state;
            await client.PublishStateAsync(state);
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            _published = null;
        }
    }

    /// <summary>All of a state but the position.</summary>
    private static string KeyOf(H.PlaybackState state)
    {
        var songs = new HashCode();
        foreach (var track in state.Queue?.Tracks ?? [])
        {
            songs.Add(track.Provider);
            songs.Add(track.Id);
        }
        return $"{state.Track?.Provider}:{state.Track?.Id}|{state.Track?.DurationMs}|{state.IsPlaying}|{state.Loading}|{state.Rate}|{state.Volume:0.00}|{state.Shuffle}|{state.Repeat}|{state.Liked}|{state.Queue?.Index}|{state.Queue?.Start}|{state.Queue?.Total}|{songs.ToHashCode()}";
    }

    private H.PlaybackState? LocalState(HubClient client)
    {
        if (_player.Current is not { } current || _player.CurrentIndex is not { } index) return null;
        var queue = _player.Queue;
        // Paused, more of it: the queue may go on elsewhere.
        var (start, count) = _player.IsPlaying ? H.QueuePlaces.Window(queue.Count, index, before: 5, after: 100) : H.QueuePlaces.Window(queue.Count, index, before: 20, after: 250);
        return new H.PlaybackState
        {
            Track = HubTracks.ToHub(current),
            PositionMs = (long)Math.Round(_player.CurrentTime * 1000),
            PositionAt = client.ServerNow,
            IsPlaying = _player.Sounds,
            // Loads the song to play it: the others show it as playing (RemotePlaying).
            Loading = _player.LoadsToPlay,
            // As fast as it is heard: a transition's bend too, as on Windows and the iPhone.
            Rate = _player.HeardRate == 1 ? null : _player.HeardRate,
            Volume = Platform.Current.MediaVolume is { } volume ? Math.Round(volume, 2) : null,
            Shuffle = _player.Shuffle,
            Repeat = _player.RepeatMode switch { RepeatMode.All => "all", RepeatMode.One => "one", _ => "off" },
            Queue = new H.QueueSnapshot { Tracks = [.. queue.Skip(start).Take(count).Select(HubTracks.ToHub)], Index = index - start, Total = queue.Count, Start = start },
            Liked = _model.CanLike(current) ? _model.IsLiked(current) : null,
            PlayedAt = _session.PlayedAt,
        };
    }

    // MARK: Commands from other devices

    private void FollowFailures()
    {
        var told = _player.OnLoadFailure;
        _player.OnLoadFailure = failure =>
        {
            _failure = failure;
            told?.Invoke(failure);
        };
    }

    private async Task<H.CommandResultData> HandleCommandAsync(H.CommandData data, CancellationToken stop)
    {
        var result = await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            _runningCommands++;
            try { return await RunAsync(data.Command); }
            catch (Exception e)
            {
                Log.Error("hub: command", e);
                return No(H.CommandFailureReasons.Failed);
            }
            finally { _runningCommands--; }
        }).WaitAsync(stop);
        Log.Info($"hub: command {data.Command.Kind}: {(result.Ok ? "ok" : result.Reason)}");
        return result with { CommandId = data.CommandId };
    }

    private static readonly H.CommandResultData Yes = new() { Ok = true };
    private static H.CommandResultData No(string reason, string? message = null) => new() { Reason = reason, Message = message };

    private async Task<H.CommandResultData> RunAsync(H.HubCommand command)
    {
        if (command.Kind is H.CommandKinds.Play or H.CommandKinds.Next or H.CommandKinds.Previous or H.CommandKinds.Seek && _player.Current is null)
            return No(H.CommandFailureReasons.NothingToPlay, L.T("Nothing is loaded on this phone."));
        switch (command.Kind)
        {
            case H.CommandKinds.Play:
                SelectedRemote = null;
                _player.Resume();
                break;
            case H.CommandKinds.Pause: _model.Pause(); break;
            case H.CommandKinds.Next: _player.Next(); break;
            case H.CommandKinds.Previous: _player.Previous(); break;
            case H.CommandKinds.Seek: _player.Seek(Math.Max(0, command.PositionMs ?? 0) / 1000.0); break;
            case H.CommandKinds.SetVolume:
                if (!Platform.Current.SetMediaVolume(Math.Clamp(command.Volume ?? 1, 0, 1)))
                    return No(H.CommandFailureReasons.Unsupported, L.T("Set this phone's volume with its buttons."));
                break;
            case H.CommandKinds.PlayTrack: return await PlayTrackAsync(command);
            case H.CommandKinds.SetShuffle:
                // Shuffle & Discover is shuffle too: "on" leaves it.
                if (command.Shuffle == true && _player.ShuffleMode == ShuffleMode.Off) _player.ShuffleMode = ShuffleMode.On;
                else if (command.Shuffle == false) _player.ShuffleMode = ShuffleMode.Off;
                break;
            case H.CommandKinds.SetRepeat:
                _player.RepeatMode = command.Repeat switch { "all" => RepeatMode.All, "one" => RepeatMode.One, _ => RepeatMode.Off };
                break;
            case H.CommandKinds.Like:
                if (command is not { Track: { } sent, Liked: { } liked } || HubTracks.FromHub(sent) is not { } song || !_model.CanLike(song)) return No(H.CommandFailureReasons.ProviderUnavailable);
                if (!await _model.SetLikedAsync(song, liked)) return No(H.CommandFailureReasons.Failed);
                break;
            case H.CommandKinds.QueueNext or H.CommandKinds.QueueAdd:
                var tracks = (command.Tracks ?? []).Select(HubTracks.FromHub).OfType<Track>().Where(t => Unavailable(t) is null).ToList();
                if (tracks.Count == 0) return No(H.CommandFailureReasons.ProviderUnavailable);
                if (command.Kind == H.CommandKinds.QueueNext) _player.PlayNext(tracks);
                else _player.AddToQueue(tracks);
                break;
            case H.CommandKinds.PlayIndex:
                if (EntryOf(command) is not { } chosen) return No(H.CommandFailureReasons.NotInQueue);
                SelectedRemote = null;
                _player.Jump(chosen.Uid);
                break;
            case H.CommandKinds.QueueRemove:
                if (EntryOf(command) is not { } doomed || doomed.Uid == _player.CurrentEntry?.Uid) return No(H.CommandFailureReasons.NotInQueue);
                _player.Remove(doomed.Uid);
                break;
            case H.CommandKinds.SyncJoin:
                // Answered at once: the song is loaded first, and the group shows how this phone gets on.
                _ = Sync.JoinAsync();
                break;
            case H.CommandKinds.SyncLeave: Sync.Leave(); break;
            default: return No(H.CommandFailureReasons.Unsupported);
        }
        _ = PublishAsync();
        return Yes;
    }

    private QueueEntry? EntryOf(H.HubCommand command) =>
        command is { Index: { } index, Track: { } song } && H.QueuePlaces.Find([.. _player.Queue.Select(e => HubTracks.Key(e.Track))], index, HubTracks.Key(song)) is { } at ? _player.Queue[at] : null;

    /// <summary>Why a song can't play here; null when it can.</summary>
    internal H.CommandResultData? Unavailable(Track track) => track.IsOwn
        // A file of the listener's: from here, or its match.
        ? _model.Own.IsHere(track) ? null : _model.Own.MatchOf(track) is { } match ? Unavailable(match)
            : No(H.CommandFailureReasons.ProviderUnavailable, L.T("The file isn't on this device, and it has no match."))
        : _model.Provider(track.Provider) is not { } provider
        ? No(H.CommandFailureReasons.ProviderUnavailable, L.F("%@ can't play here.", track.Provider.DisplayName()))
        : track.Provider == ProviderId.Spotify && !provider.IsSignedIn && !_model.Settings.YouTubeStandIn
            ? No(H.CommandFailureReasons.ProviderUnavailable, L.T("Spotify isn't signed in on this phone.")) : null;

    /// <summary>Starts the song (and the queue around it) another device sent, at its live position. Answers once it plays
    /// (or is ready, paused), so a transfer pauses the other device only when this one really took over.</summary>
    private async Task<H.CommandResultData> PlayTrackAsync(H.HubCommand command)
    {
        if (command.Track is not { } sent || HubTracks.FromHub(sent) is not { } track) return No(H.CommandFailureReasons.NothingToPlay, L.T("Songless on this phone can't play songs from there."));
        if (Unavailable(track) is { } no) return no;
        var entries = new List<QueueEntry>();
        var index = 0;
        if (command is { Queue: { } queue, Index: { } at } && at >= 0 && at < queue.Count && HubTracks.Key(queue[at]) == HubTracks.Key(sent))
        {
            for (var i = 0; i < queue.Count; i++)
            {
                if ((i == at ? track : HubTracks.FromHub(queue[i])) is not { } song) continue;
                if (i == at) index = entries.Count;
                entries.Add(new QueueEntry { Uid = Guid.NewGuid(), Track = song, Origin = queue[i].Origin });
            }
        }
        else entries.Add(new QueueEntry { Uid = Guid.NewGuid(), Track = track });
        var play = command.Play != false;
        SelectedRemote = null;
        _failure = null;
        double Start() => (_client?.StartPositionMs(command) ?? command.PositionMs ?? 0) / 1000.0;
        // Music moved here keeps the other device's repeat and shuffle, when the hub tells them; the queue comes in the order
        // it played there, so nothing is mixed again. Else a song picked on another device ends Repeat One, as one picked
        // here does, and music moved here keeps this phone's.
        var repeat = command.Repeat switch
        {
            "all" => RepeatMode.All,
            "one" => RepeatMode.One,
            "off" => RepeatMode.Off,
            _ => command.TransferId is null && _player.RepeatMode == RepeatMode.One ? RepeatMode.Off : _player.RepeatMode,
        };
        _player.Load(entries, index, Start(), shuffle: command.Shuffle ?? false, repeat, autoplay: play);
        // Loading took a moment: a moved song catches up to where it is now. One picked there starts where it starts here.
        switch (await HandoffStart.WaitAsync(_player, entries[index].Uid, play, catchUp: command.PositionAt is not null, Start, () => _failure is not null))
        {
            case HandoffStart.Outcome.OtherPicked:
                return No(H.CommandFailureReasons.Failed, L.T("Another song was picked on this phone."));
            case HandoffStart.Outcome.MovedOn when command.TransferId is null:
                // It couldn't play and the next one took its turn: fine for songs picked on another device.
                _ = PublishAsync(force: true);
                return Yes;
            case HandoffStart.Outcome.MovedOn or HandoffStart.Outcome.NoConnection:
                // Moved here, the music plays on over there, so this device stays quiet.
                _player.Pause();
                await PublishAsync(force: true);
                return No(H.CommandFailureReasons.PlaybackFailed, L.T("The song can't play on this phone right now."));
            case HandoffStart.Outcome.Failed:
                return No(H.CommandFailureReasons.PlaybackFailed, _player.LastError);
            case HandoffStart.Outcome.Paused:
                // Paused here meanwhile, mostly by a call that holds the sound: the music plays on over there, so it doesn't
                // start here either once the call is over.
                var taken = Platform.Current.SoundTaken;
                Platform.Current.StayPaused();
                await PublishAsync(force: true);
                return No(H.CommandFailureReasons.PlaybackFailed,
                    taken ? L.T("Another app has the sound on this phone, a call for example.") : L.T("The song was paused on this phone."));
            case HandoffStart.Outcome.Playing or HandoffStart.Outcome.Cued:
                _ = PublishAsync(force: true);
                return Yes;
            default:
                // Still loading: it will most likely play; don't leave the other device waiting longer.
                return Yes;
        }
    }
}
