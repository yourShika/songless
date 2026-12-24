#if DEBUG
using System.Globalization;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for the player's own features (demo runs). <c>play-album &lt;n&gt;</c> plays the demo's n-th album,
/// <c>play-one &lt;n&gt;</c> its first song alone, <c>queue-album &lt;n&gt;</c> adds it to the queue, <c>earlier &lt;n&gt;</c>
/// brings the n-th earlier queue back and <c>player-state</c> logs what plays and which queues are kept. <c>tempo &lt;rate&gt;
/// [free]</c> sets the tempo (free: the pitch goes with it), <c>tempo-panel</c> opens its panel, <c>remember</c> keeps it for
/// the song; <c>trim &lt;start&gt;-&lt;end&gt;</c> sets the song's own start and end (<c>trim-next</c> the next
/// one's), <c>trim-edit</c> shows both handles,
/// <c>trim-here start|end</c> is Start Here and End Here, <c>adjust-menu</c> logs what the song's menu offers of all this;
/// <c>song-menu</c> opens the song's menu at the bar; <c>soft-next on|off</c> is Settings' Soft Next.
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
            case "tempo":
            {
                var parts = arg.Split(' ');
                player.SetTempo(new SongTempo(double.Parse(parts[0], CultureInfo.InvariantCulture), parts.Length < 2));
                return true;
            }
            case "remember": player.RememberTempo(arg != "off"); return true;
            case "tempo-panel": ShellPage.Current.ShowTempo(); return true;
            case "trim" or "trim-next":
            {
                var ends = arg.Split('-').Select(s => double.TryParse(s, CultureInfo.InvariantCulture, out var v) ? v : (double?)null).ToArray();
                player.SetTrim(command == "trim" ? player.Current! : player.Queue[player.CurrentIndex!.Value + 1].Track, SongTrim.Of(ends[0], ends[1]));
                return true;
            }
            case "trim-here": MediaMenus.TrimHere(player.Current!, player.CurrentTime, arg == "start"); return true;
            case "adjust-menu": Log.Info($"selftest: adjust-menu {MediaMenus.DescribeAdjustItems(player.Current!)}"); return true;
            case "trim-edit": ShellPage.Current.EditTrim(arg != "off"); return true;
            case "song-menu": ShellPage.Current.ShowSongMenu(); return true;
            case "soft-next":
                App.Services.Settings.Values.SoftNext = arg != "off";
                App.Services.Settings.Save();
                return true;
            case "player-state":
                Log.Info($"selftest: tempo {player.Tempo}, trim {player.CurrentTrim}, soft next {player.SoftNext}");
                var engine = App.Services.Engine;
                Log.Info(FormattableString.Invariant($"selftest: engine plays at x{engine.ActivePlayer.PlaybackSession.PlaybackRate:F3}, moves the pitch by x{engine.ActivePitch:F3}"));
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
