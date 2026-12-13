using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Devices;

/// <summary>Where another device's song is, for the views that follow it (RemotePosition in SonglessLogic). What the device
/// reports arrives a moment after a seek was sent: until it does, the place asked for counts, so nothing jumps there, back
/// and there again.</summary>
public sealed class RemoteClock(HubService hub)
{
    /// <summary>How long the place asked for counts without an answer.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private double? _asked;
    private DateTime _askedAt;
    private string? _song;

    /// <summary>Seconds into the song.</summary>
    public double Now(RemotePlayback remote)
    {
        if (_song != HubTracks.Key(remote.Track)) (_song, _asked) = (HubTracks.Key(remote.Track), null);
        var reported = hub.LiveSeconds(remote);
        if (_asked is not { } asked) return reported;
        var waited = DateTime.UtcNow - _askedAt;
        var expected = asked + (remote.State.IsPlaying ? waited.TotalSeconds * (remote.State.Rate ?? 1) : 0);
        if (waited < Patience && Math.Abs(reported - expected) >= 1.2) return expected;
        _asked = null;
        return reported;
    }

    public void Seek(double seconds)
    {
        (_asked, _askedAt) = (Math.Max(0, seconds), DateTime.UtcNow);
        hub.Send(new H.HubCommand { Kind = H.CommandKinds.Seek, PositionMs = (long)(Math.Max(0, seconds) * 1000) });
    }
}
