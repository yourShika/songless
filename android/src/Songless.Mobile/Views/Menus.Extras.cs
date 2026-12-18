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
        // Now Playing has it under Start and End.
        if (!Shell.Current.NowPlaying.IsShown && !Model.Player.TrimOf(track).IsEmpty) yield return RemoveTrim(track);
        yield return new(L.T("Other Versions"), "rectangle.stack", () => Model.Open(new VersionsPage(track, mix)));
        if (Model.Player.Current?.Id == track.Id) yield return new(L.T("Stream Info"), "info.circle", () => Model.ShowSheet(SettingsSheet.ForStreamInfo()));
    }

    /// <summary>Tempo & Pitch and Start and End in Now Playing's menu (AdjustMenu in Swift).</summary>
    public static IEnumerable<MenuLine> Adjust(Track track)
    {
        var player = Model.Player;
        if (player.CanSetTempo)
            yield return new(L.T("Tempo & Pitch") + (player.Rate == 1 ? "" : " · " + FlowText.Tempo(player.Rate)), "gauge.with.dots.needle.67percent", () => Model.ShowSheet(new TempoSheet()));
        // In sync every device plays the song whole.
        if (player.CanSetTrim) yield return new(L.T("Start and End"), "arrow.left.and.right", More: () => Task.FromResult(Trim(track)));
    }

    private static IReadOnlyList<MenuLine> Trim(Track track)
    {
        List<MenuLine> lines =
        [
            new(L.T("Start Here"), "arrow.right.to.line", () => Model.TrimHere(track, start: true)),
            new(L.T("End Here"), "arrow.left.to.line", () => Model.TrimHere(track, start: false)),
            MenuLine.Gap,
            new(L.T("Set on the Progress Bar"), "slider.horizontal.below.rectangle", () =>
            {
                TrimEditing.Set(track);
                Model.Show(L.T("Drag the two handles on the progress bar to where the song should start and end."), "arrow.left.and.right");
            }),
        ];
        if (!Model.Player.TrimOf(track).IsEmpty) lines.Add(RemoveTrim(track));
        return lines;
    }

    private static MenuLine RemoveTrim(Track track) => new(L.T("Remove Start and End"), "arrow.uturn.backward", () => { TrimEditing.Set(null); Model.RemoveTrim(track); });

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
            new(L.T("End of Playlist or Album"), null, player.SetSleepTimerEndOfList, Checked: player.SleepTimer == SleepTimer.EndOfList),
        ];
    }

    /// <summary>The menu's line: "Sleep Timer", and while it runs what is left ("Stops in 12 min") or when it stops.</summary>
    public static string SleepTitle()
    {
        var player = Model.Player;
        return player.SleepTimer.Kind switch
        {
            SleepTimerKind.EndOfTrack => $"{L.T("Sleep Timer")}: {L.T("End of Song")}",
            SleepTimerKind.EndOfList => $"{L.T("Sleep Timer")}: {L.T("End of Playlist or Album")}",
            _ when player.SleepTimerRemaining is { } left => L.F("Stops in %lld min", (long)Math.Max(1, Math.Ceiling(left / 60))),
            _ => L.T("Sleep Timer"),
        };
    }
}
