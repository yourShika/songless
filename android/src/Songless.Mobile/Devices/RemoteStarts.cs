using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>What <see cref="RemoteStarts"/> needs of the app: the device's state, and the way to it.</summary>
internal interface IRemoteStartsLink
{
    H.PlaybackState? StateOf(string device);

    /// <summary>What went wrong; null when the device ran it.</summary>
    Task<RemoteFailure?> RunAsync(string device, H.HubCommand command);

    /// <summary>The picked song didn't start there: the listener is told.</summary>
    void StartFailed(string device, RemoteFailure failure);
}

/// <param name="Reason">The device's own reason (<see cref="H.CommandFailureReasons"/>), when it gave one.</param>
internal sealed record RemoteFailure(string? Reason, Exception Error);

/// <summary>Songs picked here while another device plays: they start there, with the list around them, and the rest of a long
/// list follows. The same rules as Windows' Transport and the iPhone's HubStarts. UI thread.</summary>
/// <param name="pause">Between two looks whether the device plays what was sent.</param>
internal sealed class RemoteStarts(IRemoteStartsLink link, TimeSpan pause)
{
    /// <summary>Songs before and after the picked one that go with it in one command; the later ones follow it.</summary>
    private const int Before = 50, After = 400;

    private readonly HashSet<string> _sent = [];
    /// <summary>The lists sent, the starts, and every time the listener moved to another song there.</summary>
    private int _lists, _starts, _moves;
    private H.DeviceView? _sentTo;
    private bool _sentShuffled;
    private Task _sending = Task.CompletedTask;

    /// <summary>The device the song picked last goes to, until it answers: it may not say yet that it plays.</summary>
    public string? StartingOn { get; private set; }

    /// <summary>A list on its way: shuffle will be as it was sent, whatever the device says meanwhile. Null when none is.</summary>
    public bool? Shuffles { get; private set; }

    /// <summary>Plays <paramref name="songs"/> from <paramref name="index"/> on <paramref name="device"/>. With
    /// <paramref name="shuffled"/> they come in the order to play them in.</summary>
    public void Play(IReadOnlyList<H.Track> songs, int index, long positionMs, bool shuffled, H.DeviceView device)
    {
        if (index < 0 || index >= songs.Count) return;
        var (start, count) = H.QueuePlaces.Window(songs.Count, index, Before, After);
        List<H.Track> queue = [.. songs.Skip(start).Take(count)];
        _lists++;
        (_sentTo, _sentShuffled, Shuffles) = (device, shuffled, shuffled);
        _sent.Clear();
        _sent.UnionWith(queue.Select(HubTracks.Original));
        _sending = StartAsync(queue, index - start, positionMs, shuffled, device);
        More([.. songs.Skip(start + count)]);
    }

    /// <summary>Songs that belong after the ones sent last: they go on after that device's list, before songs that wait
    /// behind its end, while it still plays those.</summary>
    public void More(IReadOnlyList<H.Track> songs)
    {
        if (songs.Count == 0 || _sentTo is not { } device) return;
        H.Track[] sent = [.. songs];
        if (_sentShuffled) Random.Shared.Shuffle(sent);
        _sending = FollowAsync(_sending, sent, device, _lists);
    }

    /// <summary>Pause, Next, Previous or a song of its queue, asked for from here: a start that fails after it is no news.</summary>
    public void Moved() => _moves++;

    /// <summary>The hub is gone, or another one took its place.</summary>
    public void Forget()
    {
        _lists++;
        _starts++;
        (StartingOn, Shuffles, _sentTo) = (null, null, null);
    }

    private async Task StartAsync(List<H.Track> queue, int index, long positionMs, bool shuffled, H.DeviceView device)
    {
        var (list, mine, move, song) = (_lists, ++_starts, ++_moves, queue[index]);
        StartingOn = device.Id;
        // In order: without the word a PC keeps its shuffle on. Shuffled, it takes the songs in the order they come, and
        // shuffle is set afterwards.
        var failure = await link.RunAsync(device.Id, new H.HubCommand
        {
            Kind = H.CommandKinds.PlayTrack, Track = song, Queue = queue, Index = index, PositionMs = positionMs, Shuffle = shuffled ? null : false,
        });
        // A phone that can't play the song stops at the next one, as for music moved to it while another device plays on.
        // Nothing plays here: it goes on.
        if (move == _moves && failure?.Reason == H.CommandFailureReasons.PlaybackFailed
            && link.StateOf(device.Id) is { Track: { } now } && HubTracks.Original(now) != HubTracks.Original(song))
            failure = await link.RunAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.Play });
        if (list == _lists)
        {
            if (failure is not null && move == _moves) _sentTo = null;
            else
            {
                // Older versions keep Repeat One.
                if (shuffled && device.Runs(H.CommandKinds.SetShuffle))
                    await link.RunAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.SetShuffle, Shuffle = true });
                if (list == _lists && link.StateOf(device.Id)?.Repeat == "one" && device.Runs(H.CommandKinds.SetRepeat))
                    await link.RunAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.SetRepeat, Repeat = "off" });
            }
            if (list == _lists) Shuffles = null;
        }
        // A song picked after it took its place.
        if (mine != _starts) return;
        StartingOn = null;
        if (failure is not null && move == _moves) link.StartFailed(device.Id, failure);
    }

    private async Task FollowAsync(Task before, H.Track[] songs, H.DeviceView device, int list)
    {
        await before;
        if (!device.Runs(H.CommandKinds.QueueAdd)) return;
        // Its answer may come before what it plays. Something picked on the device itself gets none of these songs.
        for (var wait = 0; !PlaysSent(); wait++)
        {
            if (!IsSent() || wait == 10) return;
            await Task.Delay(pause);
        }
        foreach (var (from, count) in H.QueuePlaces.Pieces(songs.Length, next: false))
        {
            if (!IsSent() || !PlaysSent()) return;
            List<H.Track> piece = [.. songs.Skip(from).Take(count)];
            // Songs the device can't play are left out there; a whole piece of them doesn't end it.
            if (await link.RunAsync(device.Id, new H.HubCommand { Kind = H.CommandKinds.QueueAdd, Tracks = piece }) is { } failure
                && failure.Reason != H.CommandFailureReasons.ProviderUnavailable) return;
            if (IsSent()) _sent.UnionWith(piece.Select(HubTracks.Original));
        }

        // Nothing was sent when the start failed.
        bool IsSent() => list == _lists && _sentTo is not null;
        bool PlaysSent() => link.StateOf(device.Id)?.Track is { } now && _sent.Contains(HubTracks.Original(now));
    }
}
