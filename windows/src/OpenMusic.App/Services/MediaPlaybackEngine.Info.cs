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
