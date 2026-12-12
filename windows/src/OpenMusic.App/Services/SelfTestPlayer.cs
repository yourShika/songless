#if DEBUG
using System.Globalization;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for the player's own features (demo runs). <c>play-album &lt;n&gt;</c> plays the demo's n-th album,
/// <c>play-one &lt;n&gt;</c> its first song alone, <c>queue-album &lt;n&gt;</c> adds it to the queue, <c>earlier &lt;n&gt;</c>
/// brings the n-th earlier queue back and <c>player-state</c> logs what plays and which queues are kept.
/// </summary>
internal static class SelfTestPlayer
{
    public static async Task<bool> Run(string command, string arg)
    {
        var player = App.Services.Player;
        switch (command)
        {
            case "play-album":
            {
                var (album, tracks) = await Album(arg);
                player.Play(tracks, context: PlaybackContext.ForAlbum(album));
                return true;
            }
            case "play-one":
                player.Play((await Album(arg)).Tracks[0]);
                return true;
            case "queue-album":
                player.AddToQueue((await Album(arg)).Tracks);
                return true;
            case "earlier":
                Log.Info($"selftest: earlier queue back {player.RestoreEarlierQueue(player.EarlierQueues[int.Parse(arg, CultureInfo.InvariantCulture)].Id)}");
                return true;
            case "player-state":
                Log.Info($"selftest: player {player.State} {player.Current?.Title} at {player.CurrentTime.ToString("F1", CultureInfo.InvariantCulture)} ({player.CurrentIndex + 1} of {player.Queue.Count}), "
                    + $"earlier: {string.Join("; ", player.EarlierQueues.Select(q => Controls.SidePane.Describe(q)))}");
                return true;
            default:
                return false;
        }
    }

    private static async Task<(Album Album, IReadOnlyList<Track> Tracks)> Album(string index)
    {
        var services = App.Services;
        var album = services.Mock!.Catalog.Albums[int.TryParse(index, out var i) ? i : 0];
        return (album, (await services.Provider.AlbumAsync(album.ProviderID)).Tracks);
    }
}
#endif
