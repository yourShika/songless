using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>Choose Lyrics… in the menu of the song playing now (iOS: in Now Playing's menu): also the way back for a song
/// that shows none.</summary>
public static partial class MediaMenus
{
    private static void AddLyricsItem(MenuFlyout menu, Track track)
    {
        if (!IsPlayingNow(track) || !track.IsOwn && !P(track.Provider).Capabilities.HasFlag(ProviderCapabilities.Lyrics)) return;
        menu.Items.Add(Item(T("Choose Lyrics…"), "\uE90A", "MenuChooseLyrics", () =>
        {
            if (S.Player.Current is { } song) _ = LyricsVersionsDialog.ShowAsync(ShellPage.Current.XamlRoot, song);
        }));
    }
}
