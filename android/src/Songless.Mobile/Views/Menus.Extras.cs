using OpenMusic.Core;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;

namespace Songless.Mobile.Views;

public static partial class Menus
{
    /// <summary>Other Versions of a song, on that page itself also Replace in its playlist, and for the song that plays
    /// Stream Info (VersionMenuItems and TrackMenu in Swift).</summary>
    private static IEnumerable<MenuLine> SongLines(Track track)
    {
        var page = Shell.Current.NowPlaying.IsShown ? null : Shell.Current.Stack.Top;
        if (page is VersionsPage { Replaces: var (_, title) } versions) yield return new(L.F("Replace in “%@”", title), "arrow.2.squarepath", () => versions.Replace(track));
        Guid? mix = page is MixPage own && Model.Mixes.Get(own.Id)?.Tracks.Any(t => t.Id == track.Id) == true ? own.Id : null;
        yield return new(L.T("Other Versions"), "rectangle.stack", () => Model.Open(new VersionsPage(track, mix)));
        if (Model.Player.Current?.Id == track.Id) yield return new(L.T("Stream Info"), "info.circle", () => Model.ShowSheet(SettingsSheet.ForStreamInfo()));
    }

    private static MenuLine PictureLine(Track track) => new(L.T("Share as Picture…"), "photo", () => Model.ShowSheet(new NowPlayingCardSheet(track)));

    /// <summary>A song found for an entry of a tracklist.</summary>
    public static IReadOnlyList<MenuLine> ForMatch(Track track)
    {
        var item = MediaItem.Of(track);
        List<MenuLine> lines = [.. AddTo(item), new(L.T("Play Next"), "text.line.first.and.arrowtriangle.forward", () => Model.PlayNext(item))];
        if (Model.CanLike(track))
        {
            var liked = Model.IsLiked(track);
            lines.Add(new(L.T(liked ? "Unlike" : "Like"), liked ? "heart.slash" : "heart", () => Model.ToggleLike(track)));
        }
        return lines;
    }

    /// <summary>The sleep timer's lengths, in Now Playing and in Settings.</summary>
    public static IReadOnlyList<MenuLine> SleepLines()
    {
        var player = Model.Player;
        return
        [
            new(L.T("Off"), null, player.CancelSleepTimer, Checked: player.SleepTimer == SleepTimer.Off),
            .. new[] { 5, 15, 30, 45, 60 }.Select(m => new MenuLine(L.F("%lld min", m), null, () =>
            {
                player.SetSleepTimer(m);
                Model.Settings.SleepMinutes = m;
                Model.Settings.Save();
                Model.Show(L.F("Stops in %lld min", m), "moon.zzz");
            })),
            new(L.T("End of Song"), null, player.SetSleepTimerEndOfTrack, Checked: player.SleepTimer == SleepTimer.EndOfTrack),
        ];
    }
}
