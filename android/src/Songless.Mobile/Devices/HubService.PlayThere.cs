using OpenMusic.Core;
using Songless.Hub.Client;
using Songless.Mobile.App;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>Songs picked on this phone while another device plays start there (Windows: Transport; iPhone:
/// HubSession+PlayThere.swift). Paused there, or without a connection to the hub, this phone plays them. Play in the
/// notification, a headset's button and commands from other devices always mean this phone.</summary>
public sealed partial class HubService : IRemoteStartsLink
{
    private RemoteStarts Starts => field ??= new RemoteStarts(this, TimeSpan.FromMilliseconds(300));

    /// <summary>The player asks here before it starts something the listener picked.</summary>
    private void RouteStarts()
    {
        _player.StartsElsewhere = (songs, index, shuffled) => PlayThere(songs, index, shuffled: shuffled);
        _player.ShufflesElsewhere = () => ShufflesThere;
        _player.MoreElsewhere = songs => Starts.More([.. songs.Select(Sendable)]);
    }

    private static readonly AsyncLocal<bool> Here = new();

    /// <summary>What the caller starts from now on, also after it waited, plays on this phone: it comes from the car, a
    /// headset, the widget or the tile.</summary>
    public static void StartsHere() => Here.Value = true;

    /// <summary>The device that plays the songs picked here; null when that is this phone.</summary>
    private RemotePlayback? PlayTarget
    {
        get
        {
            if (Here.Value || !IsConnected || Remote is not { } there || !IsOnline(there.Device) || !there.Plays && there.Device.Id != Starts.StartingOn) return null;
            // In the car, the car plays this phone.
            return _model.Auto.IsShown || AutoMode.IsConnected(AutoOutput.Car) ? null : there;
        }
    }

    public bool PlaysThere => PlayTarget is not null;

    private bool? ShufflesThere => PlayTarget is { } there ? Starts.Shuffles ?? there.State.Shuffle ?? false : null;

    /// <summary>Plays <paramref name="songs"/> from <paramref name="index"/> on the device that plays now; false when that is
    /// this phone.</summary>
    /// <param name="shuffled">Null: shuffle stays as it is there (a single song).</param>
    public bool PlayThere(IReadOnlyList<QueueEntry> songs, int index, double position = 0, bool? shuffled = false)
    {
        if (index < 0 || index >= songs.Count || PlayTarget is not { Device: var device }) return false;
        _player.ListTakenElsewhere();
        // It stays the one shown while it loads the song.
        SelectedRemote = device.Id;
        Log.Info($"hub: {songs.Count} picked song(s) start on {device.Name}");
        Starts.Play([.. songs.Select(e => Sendable(e.Track) with { Origin = PlayerController.OriginOf(e) })], index, (long)(Math.Max(0, position) * 1000), shuffled ?? ShufflesThere ?? false, device);
        RaiseChanged();
        return true;
    }

    /// <summary>A stand-in's original travels: the other device finds its own way to play it.</summary>
    private static H.Track Sendable(Track track) => HubTracks.ToHub(AppModel.OriginalOf(track));

    async Task<RemoteFailure?> IRemoteStartsLink.RunAsync(string device, H.HubCommand command)
    {
        try
        {
            if (_pretended is not null) PretendRun(device, command);
            else await (_client ?? throw new HubException(HubException.Disconnected, "")).SendCommandAsync(device, command);
            return null;
        }
        catch (Exception e)
        {
            return new RemoteFailure((e as HubException)?.Reason, e);
        }
    }

    void IRemoteStartsLink.StartFailed(string device, RemoteFailure failure) => Report(failure.Error, device);
}
