using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;

namespace OpenMusic.App.Controls;

/// <summary>Now Playing's version mark: which recording a stand-in from YouTube Music plays, and the others to choose from
/// (iOS StandInVersion.swift).</summary>
public sealed partial class NowPlayingView
{
    private bool _listingVersions;

    private async void Version_Click(object sender, RoutedEventArgs e)
    {
        if (_listingVersions || App.Services.Player.Current is not { } playing || !StandIns.HasVersions(playing)) return;
        _listingVersions = true;
        try
        {
            await VersionMenu.ShowAsync(playing, playing.Id, copy => _ = App.Services.ChooseStandInAsync(copy, playing), menu =>
            {
                if (App.Services.Player.Current?.Id == playing.Id) menu.ShowAt(VersionChip);
            });
        }
        finally
        {
            _listingVersions = false;
        }
    }
}
