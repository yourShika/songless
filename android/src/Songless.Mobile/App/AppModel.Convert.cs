using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Mobile.Lists;

namespace Songless.Mobile.App;

/// <summary>Playlists from one service to another, and a short listen before a song is taken.</summary>
public sealed partial class AppModel
{
    /// <summary>The lookups the engine plays through; a preview asks the same ones.</summary>
    private string? _data;

    private static void ConvertLog(string line) => Log.Info("convert: " + line);

    /// <summary>The services' choices from earlier conversions. The demo keeps them in memory, as the unfinished ones.</summary>
    public ConvertMemory ConvertMemory => field ??= new(_data is { } folder ? Path.Combine(folder, "convert-choices.json") : null, ConvertLog);
    /// <summary>Conversions that broke off while their playlist was filled.</summary>
    public ConvertJobs ConvertJobs => field ??= new(_data is { } folder ? Path.Combine(folder, "convert-pending.json") : null, ConvertLog);

    /// <param name="target">Starts with this service at once, without asking where to.</param>
    public void Convert(ConvertSource source, ProviderId? target = null) => ShowSheet(new ConvertSheet(source, target));

    /// <summary>A player beside the one for the queue, made when the first preview asks for it.</summary>
    internal IPlaybackEngine PreviewEngine => field ??= Platform.Current.MakeEngine(Streams);

    /// <summary>The song whose sound a preview plays: Spotify's plays only in its own app, so its YouTube Music match.</summary>
    internal async Task<Track> PreviewedAsync(Track track)
    {
        if (track.IsOwn && !Own.IsHere(track) && Own.MatchOf(track) is { } match) track = match;
        if (track.Provider != ProviderId.Spotify || IsDemo) return track;
        return (YouTube is { } youtube ? await youtube.MatchSongAsync(track, throwOffline: true) : null)
            ?? throw ProviderException.Unplayable(L.T("No YouTube Music copy of this song was found."));
    }
}
