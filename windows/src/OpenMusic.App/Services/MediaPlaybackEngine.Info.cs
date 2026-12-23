using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>What the engine knows about the stream it plays, for Stream Info.</summary>
public sealed partial class MediaPlaybackEngine
{
    /// <summary>The stream each player has and the song it is for, beside its loudness.</summary>
    private readonly (string TrackId, PlayableStream Stream)?[] _streams = new (string, PlayableStream)?[2];

    /// <summary>What Windows' decoder says about the song playing.</summary>
    public sealed record Decoded(string Subtype, uint Bitrate, uint SampleRate, uint Channels);

    /// <summary>The stream <paramref name="track"/> plays from; null while it is still looked up and the player has the last
    /// song's.</summary>
    public PlayableStream? StreamOf(Track track) =>
        _track?.Id == track.Id && _streams[_active] is { } mine && mine.TrackId == track.Id ? mine.Stream : null;

    /// <summary>The id of the audio that plays for a song (<see cref="FlowAnalyzer.Key"/>), here of the stream a player has open:
    /// a download that came since is another file.</summary>
    internal string AudioOf(Track track) => _streams[_active] is { } mine && mine.TrackId == track.Id ? IdOf(track, mine.Stream) : Expected(track);

    /// <summary>And of the next song, as it is open on the other player, or as it will be opened.</summary>
    private string NextAudioOf(Track next) =>
        _standby is { } open && open.TrackId == next.Id && _streams[1 - _active] is { } other && other.TrackId == next.Id ? IdOf(next, other.Stream) : Expected(next);

    private static string IdOf(Track track, PlayableStream stream) => stream.AudioId ?? track.Id;
    private string Expected(Track track) => FlowAnalyzer?.Key(track) ?? track.Id;

    public Decoded? DecodedOf(Track track)
    {
        if (!_opened || _track?.Id != track.Id) return null;
        try
        {
            if (_item?.AudioTracks is not { Count: > 0 } tracks) return null;
            var audio = tracks[0].GetEncodingProperties();
            return audio is null ? null : new Decoded(audio.Subtype ?? "", audio.Bitrate, audio.SampleRate, audio.ChannelCount);
        }
        catch (Exception)
        {
            return null; // not opened yet
        }
    }
}
