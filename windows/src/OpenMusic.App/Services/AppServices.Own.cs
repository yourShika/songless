using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>Your Files: the listener's own music files (<see cref="OwnFiles"/>), hooked into what plays.</summary>
public sealed partial class AppServices
{
    public OwnFiles Own { get; }

    private OwnSkips OwnSkips { get; set; } = null!;

    private OwnFiles StartOwnFiles()
    {
        var own = new OwnFiles(this, SharedRecords);
        Streams.With(ProviderId.Local, own.Streams);
        Engine.OwnFailed = own.FailedAsync;
        Player.MatchOf = own.MatchOf;
        ArtworkLoader.Own = own.PictureOf;
        own.CoverChanged += ArtworkLoader.Shared.ForgetOwn;
        ArtworkLoader.Shared.WatchNetwork(Dispatcher);
        own.Links.Changed += id =>
        {
            Lyrics.MatchChanged(id);
            Services.CanvasVideos.MatchChanged(id);
        };
        OwnSkips = new OwnSkips(Player, own.IsHere, own.MatchOf);
        own.Changed += OwnSkips.LookAgain;
        if (!Options.IsSnapshot) own.Start();
        return own;
    }

    /// <summary>Whether a song another device sends can play here: its service is there, or it is one of the listener's files and
    /// is here or has a match on a service that is.</summary>
    private bool CanPlay(Track track) => track.IsOwn ? Own.IsHere(track) || Own.MatchOf(track) is { } match && Has(match.Provider) : Has(track.Provider);

    /// <summary>Spotify couldn't play a match a moment ago (no Premium, no device): the next ones don't ask it either.</summary>
    private DateTime _spotifyRefused;
    private bool SpotifyRefuses => DateTime.UtcNow - _spotifyRefused < TimeSpan.FromMinutes(10);

    /// <summary>The match couldn't play either. True once for one on Spotify: the player asks again, and its copy on YouTube
    /// Music comes, as for any Spotify song that can't play.</summary>
    private bool OwnGoesOn(Track song)
    {
        if (!Settings.Values.SpotifyFallback || SpotifyRefuses || Own.MatchOf(song) is not { Provider: ProviderId.Spotify }) return false;
        _spotifyRefused = DateTime.UtcNow;
        return true;
    }

    /// <summary>What plays for a file that isn't here: its match. When that is a Spotify song Spotify can't play here, its copy
    /// on YouTube Music, as for any Spotify song.</summary>
    private async Task<Track?> OwnStandInAsync(Track track)
    {
        if (Own.MatchOf(track) is not { } match) return null;
        // What is on this PC first, as for the match itself.
        var center = DownloadCenter.Shared;
        if (center.SavedCopy(match) is { } saved)
        {
            Log.Info($"own files: {track.Id} plays from the download of its match");
            return OwnShare.StandIn(track, saved, match);
        }
        if (!Has(match.Provider)) return null;
        Log.Info($"own files: {track.Id} plays from {match.Provider.RawValue()}");
        var from = center.IsDownloaded(match) ? null
            : MainService.PlaysFrom(match.Provider, ShownOnly(match)) ?? (match.Provider == ProviderId.Spotify && SpotifyRefuses ? ProviderId.YouTubeMusic : null);
        var copy = from is { } service && Has(service) ? await CopyOrNoneAsync(match, service) : null;
        return OwnShare.StandIn(track, copy ?? match, match);
    }
}
