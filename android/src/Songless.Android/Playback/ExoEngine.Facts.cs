using OpenMusic.Core;
using Songless.Mobile.App;

namespace Songless.Droid.Playback;

public sealed partial class ExoEngine
{
    /// <summary>What is known about the song that plays, for Stream Info. ExoPlayer says -1 for what it doesn't know.</summary>
    public StreamFacts? Facts(Track track)
    {
        if (!_opened || _track?.Id != track.Id || Active.Stream is not { } stream) return null;
        var format = Active.Player.AudioFormat;
        static int? Known(int? value) => value is > 0 ? value : null;
        var isFile = stream.Url.IsFile;
        return new StreamFacts(isFile, stream.MimeType ?? format?.SampleMimeType, format?.Codecs, Known(stream.Bitrate) ?? Known(format?.Bitrate),
            isFile && File.Exists(stream.Url.LocalPath) ? new FileInfo(stream.Url.LocalPath).Length : null, Known(format?.SampleRate), Known(format?.ChannelCount), stream.LoudnessDb);
    }
}
