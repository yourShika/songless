using OpenMusic.Core;
using Songless.Mobile.App;

namespace Songless.Droid.Playback;

public sealed partial class ExoEngine
{
    public string AudioOf(Track track) => Active.SongId == track.Id && Active.AudioId is { } open ? open : Expected(track);

    /// <summary>And of the next song, as it is open on the other player, or as it will be opened.</summary>
    private string NextAudioOf(Track next) => StandbyIs(next) && Other.AudioId is { } open ? open : Expected(next);

    public PlayableStream? StreamOf(string songId)
    {
        Deck?[] decks = [Active, Other, _previewDecks?.A, _previewDecks?.B];
        return decks.FirstOrDefault(d => d?.SongId == songId)?.Stream;
    }

    private string Expected(Track track) => Beats?.Key(track) ?? track.Id;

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
