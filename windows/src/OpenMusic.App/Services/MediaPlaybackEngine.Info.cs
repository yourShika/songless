using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>What the engine knows about the stream it plays, for Stream Info.</summary>
public sealed partial class MediaPlaybackEngine
{
    /// <summary>The stream each player has, beside its loudness.</summary>
    private readonly PlayableStream?[] _streams = new PlayableStream?[2];

    /// <summary>What Windows' decoder says about the song playing.</summary>
    public sealed record Decoded(string Subtype, uint Bitrate, uint SampleRate, uint Channels);

    public PlayableStream? CurrentStream => _streams[_active];

    public Decoded? CurrentDecoded
    {
        get
        {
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
}
