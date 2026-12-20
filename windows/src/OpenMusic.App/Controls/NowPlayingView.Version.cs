using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
        var menu = new MenuFlyout();
        try
        {
            List<Track> copies;
            try
            {
                copies = await App.Services.StandInVersionsAsync(playing);
            }
            catch (Exception error) when (error is ProviderException or HttpRequestException or TaskCanceledException)
            {
                menu.Items.Add(new MenuFlyoutItem { Text = error.Message, IsEnabled = false });
                menu.ShowAt(VersionChip);
                return;
            }
            if (App.Services.Player.Current?.Id != playing.Id) return;
            menu.Items.Add(new MenuFlyoutItem { Text = Strings.T("Version on YouTube Music"), IsEnabled = false });
            if (playing.Extra.TryGetValue("substituteFor", out var song) && App.Services.StandInChoices.Choice(song) is not null)
            {
                var automatic = new MenuFlyoutItem { Text = Strings.T("Automatic") };
                automatic.Click += (_, _) => _ = App.Services.ChooseStandInAsync(null, playing);
                menu.Items.Add(automatic);
            }
            if (copies.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = Strings.T("No other versions found."), IsEnabled = false });
            foreach (var copy in copies)
            {
                var length = copy.Duration is { } d ? " · " + TimeSpan.FromSeconds(Math.Round(d)).ToString(d >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "";
                var item = new ToggleMenuFlyoutItem { Text = $"{copy.Title} · {copy.ArtistLine}{length}", IsChecked = copy.ProviderID == playing.ProviderID };
                item.Click += (_, _) => _ = App.Services.ChooseStandInAsync(copy, playing);
                menu.Items.Add(item);
            }
            menu.ShowAt(VersionChip);
        }
        finally
        {
            _listingVersions = false;
        }
    }
}
