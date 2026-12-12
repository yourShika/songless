using OpenMusic.App.Controls;
using OpenMusic.Core;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>Share as Picture… in a song's menu (iOS <c>TrackMenu</c>).</summary>
public static partial class MediaMenus
{
    private static MenuFlyoutItem ShareAsPictureItem(Track track) => Item(T("Share as Picture…"), "\uE91B", "MenuShareAsPicture", () => _ = NowPlayingCardDialog.ShowAsync(track));
}
