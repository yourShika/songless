using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// The announced commands (hub/PROTOCOL.md section 8): shuffle, repeat, like and the queue, both ways. This PC runs them
/// on its own player, and sends them only to a device that says it runs them too.
/// </summary>
public sealed partial class HubService
{
    // ---------------------------------------------------------------------------------------------------------
    // This PC's side

    /// <summary>Whether this PC's song is liked; null while it can't be (nothing plays, not signed in).</summary>
    private Func<bool?>? LikedNow { get; set; }

    private bool _offersPlayback;

    /// <summary>This PC was locked and offers its playback to the other devices, until it plays again.</summary>
    public bool OffersPlayback
    {
        get => _offersPlayback;
        set
        {
            if (_offersPlayback == value) return;
            _offersPlayback = value;
            SchedulePublish();
        }
    }

    /// <summary>Completes with true when what this PC knows about the other devices is current: at once while the hub
    /// answers, else after connecting again. False without a hub, or when <paramref name="stop"/> came first.</summary>
    internal async Task<bool> EnsureConnectedAsync(CancellationToken stop)
    {
#if DEBUG
        if (_testRemote is not null) return true;
#endif
        if (_client is not { } client) return false;
        try
        {
            await client.EnsureConnectedAsync(TimeSpan.FromSeconds(3), stop);
            return true;
        }
        catch (Exception e) when (e is HubException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <inheritdoc cref="HubClient.MayComeBack"/>
    internal bool MayComeBack(string deviceId) => _client?.MayComeBack(deviceId) == true;

    /// <summary>The device, when the hub knows a song of it: also one that left, whose music can still be brought here.</summary>
    internal H.DeviceView? DeviceWithSong(string? deviceId) =>
        deviceId is not null && StateOf(deviceId)?.Track is not null ? OtherDevices.FirstOrDefault(d => d.Id == deviceId) : null;

    /// <summary>The heart the other devices show is this PC's.</summary>
    public void Follow(PlayerViewModel player)
    {
        LikedNow = () => player is { HasTrack: true, CanLike: true } ? player.IsLiked : null;
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.IsLiked) or nameof(PlayerViewModel.CanLike)) SchedulePublish();
        };
    }

    /// <summary>What else the others show: a queue changed in place, the heart, the offer.</summary>
    private static string DetailsKey(H.PlaybackState state)
    {
        var songs = new HashCode();
        foreach (var track in state.Queue?.Tracks ?? [])
        {
            songs.Add(track.Provider);
            songs.Add(track.Id);
        }
        return $"|{state.Queue?.Start}|{songs.ToHashCode()}|{state.Liked}|{state.Offered}";
    }

    /// <summary>Runs an announced command other than like; null for a kind this app doesn't know.</summary>
    private H.CommandResultData? RunAnnounced(H.CommandData data)
    {
        var command = data.Command;
        switch (command.Kind)
        {
            case H.CommandKinds.SetShuffle:
                // Shuffle & Discover is shuffle too: "on" leaves it.
                if (command.Shuffle == true && _player.ShuffleMode == ShuffleMode.Off) _player.ShuffleMode = ShuffleMode.On;
                else if (command.Shuffle == false) _player.ShuffleMode = ShuffleMode.Off;
                break;
            case H.CommandKinds.SetRepeat:
                _player.RepeatMode = command.Repeat switch { "all" => RepeatMode.All, "one" => RepeatMode.One, _ => RepeatMode.Off };
                break;
            case H.CommandKinds.QueueNext:
            case H.CommandKinds.QueueAdd:
                var tracks = (command.Tracks ?? []).Select(HubTracks.FromHub).OfType<Track>().Where(_canPlay).ToList();
                if (tracks.Count == 0) return Result(data, H.CommandFailureReasons.ProviderUnavailable, "This PC can't play those songs.");
                if (command.Kind == H.CommandKinds.QueueNext) _player.PlayNext(tracks);
                else _player.AddSent(tracks);
                break;
            case H.CommandKinds.PlayIndex:
                if (Entry(command) is not { } chosen) return NotInQueue(data);
                _player.Jump(chosen.Uid);
                break;
            case H.CommandKinds.QueueRemove:
                if (Entry(command) is not { } doomed || doomed.Uid == _player.CurrentEntry?.Uid) return NotInQueue(data);
                // Undo works here as for a song removed on this PC.
                _player.RemoveUpNext([doomed.Uid], App.Services.Undo);
                break;
            case H.CommandKinds.SyncJoin:
                _ = App.Services.Sync.JoinAsync();
                break;
            case H.CommandKinds.SyncLeave:
                App.Services.Sync.Leave();
                break;
            default:
                return null;
        }
        SchedulePublish();
        return Result(data);
    }

    private QueueEntry? Entry(H.HubCommand command) =>
        command is { Index: { } index, Track: { } song }
        && H.QueuePlaces.Find([.. _player.Queue.Select(e => HubTracks.Key(e.Track))], index, HubTracks.Key(song)) is { } at ? _player.Queue[at] : null;

    private static H.CommandResultData NotInQueue(H.CommandData data) =>
        Result(data, H.CommandFailureReasons.NotInQueue, "The song isn't in the queue any more.");

    private async Task<H.CommandResultData> LikeAsync(H.CommandData data)
    {
        if (data.Command is not { Track: { } sent, Liked: { } liked } || HubTracks.FromHub(sent) is not { } track || !MediaMenus.CanLikeOn(track.Provider))
            return Result(data, H.CommandFailureReasons.ProviderUnavailable, "This PC isn't signed in to that service.");
        var now = App.Services.PlayerViewModel;
        bool done;
        if (_player.Current is { } current && HubTracks.Key(current) == HubTracks.Key(sent))
        {
            if (now.IsLiked != liked) await now.ToggleLike();
            done = now.IsLiked == liked;
        }
        else done = await MediaMenus.SetLikedAsync(track, liked);
        SchedulePublish();
        return done ? Result(data) : Result(data, H.CommandFailureReasons.Failed, "The service didn't take it.");
    }

    // ---------------------------------------------------------------------------------------------------------
    // The other device's side

    /// <summary>Why the last command failed, in the user's language; null when it worked.</summary>
    public string? LastProblem { get; private set; }

    /// <summary>The other device's reason (<see cref="H.CommandFailureReasons"/>).</summary>
    internal string? LastReason { get; private set; }

    /// <summary>How often another device was sent to another song from here.</summary>
    internal int Moves { get; private set; }

    /// <summary>Whether commands get to the other devices now.</summary>
    internal bool Reaches =>
#if DEBUG
        _testRemote is not null ||
#endif
        IsConnected;

    /// <summary>Whether <paramref name="device"/> runs this command: nothing else is sent, and no button shows for it.</summary>
    public bool Runs(H.DeviceView device, string kind) => device.Online && device.Runs(kind);

    /// <summary>Sends a command whose failure the user should hear about, not only the Devices list.</summary>
    public async Task<bool> AskAsync(H.DeviceView device, H.HubCommand command)
    {
        if (await RemoteAsync(device.Id, command)) return true;
        ShowProblem();
        return false;
    }

    internal void ShowProblem() =>
        ShellPage.Current?.ShowNotice(LastProblem ?? Strings.T("Not connected to your hub."), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);

    /// <summary>"Play Next on …" and "Add to Queue on …" for songs of any list.</summary>
    public async Task QueueOnAsync(H.DeviceView device, IReadOnlyList<Track> tracks, bool next)
    {
        if (tracks.Count == 0) return;
        var some = false;
        // In pieces the hub takes; nothing is left out of a long list.
        foreach (var (start, count) in H.QueuePlaces.Pieces(tracks.Count, next))
        {
            var sent = await RemoteAsync(device.Id, new H.HubCommand
            {
                Kind = next ? H.CommandKinds.QueueNext : H.CommandKinds.QueueAdd,
                Tracks = [.. tracks.Skip(start).Take(count).Select(HubTracks.ToHub)],
            });
            some |= sent;
            // Songs the device can't play are left out there; a whole piece of them doesn't end it.
            if (!sent && LastReason != H.CommandFailureReasons.ProviderUnavailable)
            {
                ShowProblem();
                return;
            }
        }
        if (!some)
        {
            ShowProblem();
            return;
        }
        ShellPage.Current?.ShowNotice(Strings.F(next ? "Playing Next on {0}" : "Added to the queue on {0}", device.Name), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success);
    }

    /// <summary>What went wrong, for the user (HubSession.message on the iPhone).</summary>
    internal static string Explain(Exception e, string? device)
    {
        var name = string.IsNullOrEmpty(device) ? Strings.T("The other device") : device;
        if (e is not HubException error) return e.Message;
        return error.Code switch
        {
            H.ErrorCodes.TargetOffline => Strings.F("{0} is offline.", name),
            H.ErrorCodes.Timeout => Strings.F("{0} didn't answer.", name),
            HubException.Disconnected => Strings.T("Not connected to your hub."),
            H.ErrorCodes.LibraryOnly or H.ErrorCodes.HomeOnly => Strings.T("Away from home, your server only syncs. At home you can play on your other devices again."),
            H.ErrorCodes.CommandFailed => error.Reason switch
            {
                H.CommandFailureReasons.NothingToPlay => Strings.F("{0} has nothing to play.", name),
                H.CommandFailureReasons.NotInQueue => Strings.F("That song isn't in the queue on {0} any more.", name),
                H.CommandFailureReasons.ProviderUnavailable => Strings.F("{0} can't play songs of that service.", name),
                _ => Strings.F("{0} can't do that.", name),
            },
            _ => error.Message,
        };
    }

#if DEBUG
    /// <summary>The self-test's made-up devices; this PC is "pc".</summary>
    internal IReadOnlyList<H.DeviceView>? TestDevices { get; set; }

    /// <summary>Connects to the self-test's own hub, for this run.</summary>
    internal void TestConnect(HubCredentials credentials)
    {
        _credentials = credentials;
        Connect(credentials);
    }

    /// <summary>The same over a slow network.</summary>
    private async Task<bool> TestSlowAsync(H.HubCommand command)
    {
        await Task.Delay(2000);
        if (_testRemote is { } test) TestRemote = (test.Device, TestRun(test.State, command));
        return true;
    }

    /// <summary>The self-test's other device: what a command does to its state.</summary>
    internal static H.PlaybackState TestRun(H.PlaybackState state, H.HubCommand command)
    {
        var queue = state.Queue;
        List<H.Track> songs = queue is null ? [] : [.. queue.Tracks];
        H.PlaybackState At(int index) => state with { Track = songs[index], PositionMs = 0, IsPlaying = true, Liked = false, Queue = queue! with { Tracks = songs, Index = index } };
        switch (command.Kind)
        {
            case H.CommandKinds.Play: return state with { IsPlaying = true };
            case H.CommandKinds.Pause: return state with { IsPlaying = false };
            case H.CommandKinds.Seek: return state with { PositionMs = command.PositionMs ?? 0 };
            case H.CommandKinds.SetVolume: return state with { Volume = command.Volume };
            case H.CommandKinds.SetShuffle: return state with { Shuffle = command.Shuffle };
            case H.CommandKinds.SetRepeat: return state with { Repeat = command.Repeat };
            case H.CommandKinds.Like: return state with { Liked = command.Liked };
            case H.CommandKinds.Next when queue is not null && queue.Index + 1 < songs.Count: return At(queue.Index + 1);
            case H.CommandKinds.Previous when queue is { Index: > 0 }: return At(queue.Index - 1);
            case H.CommandKinds.QueueNext when queue is not null:
            case H.CommandKinds.QueueAdd when queue is not null:
                songs.InsertRange(command.Kind == H.CommandKinds.QueueNext ? queue.Index + 1 : songs.Count, command.Tracks ?? []);
                return state with { Queue = queue with { Tracks = songs, Total = songs.Count } };
            case H.CommandKinds.PlayTrack:
                songs = [.. command.Queue ?? [command.Track!]];
                return state with { Track = command.Track, PositionMs = command.PositionMs ?? 0, IsPlaying = true, Liked = false, Shuffle = false, Queue = new() { Tracks = songs, Index = command.Index ?? 0, Start = 0, Total = songs.Count } };
            case H.CommandKinds.PlayIndex when queue is not null && command.Index is { } index && index < songs.Count: return At(index);
            case H.CommandKinds.QueueRemove when queue is not null && command.Index is { } gone && gone < songs.Count:
                songs.RemoveAt(gone);
                return state with { Queue = queue with { Tracks = songs, Total = songs.Count } };
            default: return state;
        }
    }
#endif
}
