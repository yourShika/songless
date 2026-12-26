using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Devices;

namespace Songless.Mobile.App;

public sealed partial class AppModel
{
    /// <summary>Where every song's audio comes from; downloads fetch from here too.</summary>
    public Streams Streams { get; } = new();
    public DownloadCenter Downloads { get; private set; } = null!;
    /// <summary>No connection: only saved songs play.</summary>
    public bool IsOffline => !Downloads.IsOnline;
    /// <summary>Without a connection: whether a song is on this phone (<see cref="SameSongs.WithoutCopies"/>).</summary>
    internal Func<Track, bool>? IsHere => IsOffline ? track => track.IsOwn ? Own.IsHere(track) : Downloads.IsDownloaded(track) : null;

    /// <summary>Ties the downloads to the player: saved songs play from their files, and without a connection the others are
    /// passed over or waited for.</summary>
    private void SetUpDownloads(string data)
    {
        Downloads = new DownloadCenter(this, Path.Combine(data, "Downloads"));
        Streams.Local = Downloads.Local;
        if (Beats is { } beats) beats.AudioOf = Downloads.AudioId;
        SetUpPlayed();
        SetUpSpotifyHistory();
        ArtworkLoader.Shared.Saved = Downloads.CoverFor;
        ArtworkLoader.Came += CoverCame;
        Platform.Current.NetworkCame += ArtworkLoader.Shared.NetworkIsBack;
        Player.IsOnline = () => Downloads.IsOnline;
        Player.StaysOffline = () => Downloads.SavedOnly;
        Player.PlaysOffline = track => PlaysOffline(track) || Played.Has(track);
        Player.OnAutoplayFailed = () => Show(L.T("Autoplay couldn't load more songs."), "wifi.exclamationmark");
        Downloads.OnlineChanged += () =>
        {
            Player.ConnectionChanged();
            if (!IsOffline) Player.RetryAutoplay();
        };
        Mixes.Changed += Downloads.MixesChanged;
    }

    /// <summary>Says so when a tapped song can't play without a connection.</summary>
    private bool NeedsConnection(IReadOnlyList<Track> tracks, int? startAt)
    {
        if (!IsOffline || startAt is { } at && PlaysOffline(tracks[at]) || startAt is null && tracks.Any(PlaysOffline)) return false;
        Show(Downloads.SavedOnly ? L.T("Saved Only is on, and this song isn't downloaded.") : L.T("You're offline, and this song isn't downloaded."), "wifi.slash");
        return true;
    }

    /// <summary>Download in the menu of an album, playlist or artist: every song of it.</summary>
    public async void Download(MediaItem item)
    {
        try
        {
            if (item is MediaItem.TrackItem t) { Downloads.Download([t.Track]); return; }
            var (tracks, _) = item is MediaItem.PlaylistItem p ? (await AllTracksAsync(p.Playlist), null) : await TracksAsync(item);
            TellDownloading(Downloads.Download(tracks));
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    public void TellDownloading(int count)
    {
        if (count == 0) { Show(L.T("Already downloaded"), "arrow.down.circle.fill"); return; }
        Show(Downloads.IsPaused ? L.T("Downloads are paused. The songs wait.") : count == 1 ? L.T("Downloading 1 song") : L.F("Downloading %lld songs", count), "arrow.down.circle");
    }

    /// <summary>Every song of a playlist, its later pages too. Throws when they can't all be had.</summary>
    public async Task<IReadOnlyList<Track>> AllTracksAsync(Playlist playlist)
    {
        var provider = Provider(playlist.Provider) ?? throw ProviderException.NotFound();
        var pager = new PlaylistPager(await CachedAsync("playlist:" + playlist.Id, () => provider.KeptPlaylistAsync(playlist.ProviderID)));
        if (!await pager.LoadRestAsync((token, c) => provider.KeptTracksAsync(token, c), maxPages: 60) && pager.Error is { } error)
            Log.Info($"downloads: {pager.Tracks.Count} of {pager.EntryTotal} songs loaded: {error}");
        return pager.Tracks;
    }
}
