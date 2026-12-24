using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Controls;

/// <summary>The recordings on YouTube Music that may play for a song, to choose from: for a copy that plays
/// (<see cref="NowPlayingView"/>'s version mark) and for a song that can't play or was skipped
/// (<see cref="ShellPage.ChooseVersion"/>). All of them, also remixes and 8D edits: the listener may.</summary>
internal static class VersionMenu
{
    /// <param name="chosenId">The copy that plays now or was chosen, ticked.</param>
    /// <param name="choose">Null: back to the one found by itself.</param>
    public static async Task<MenuFlyout> MakeAsync(Track song, string? chosenId, Action<Track?> choose)
    {
        var menu = new MenuFlyout();
        List<Track> copies;
        try
        {
            copies = await App.Services.StandInVersionsAsync(song);
        }
        catch (Exception error) when (error is ProviderException or HttpRequestException or TaskCanceledException)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = error.Message, IsEnabled = false });
            return menu;
        }
        // The song itself can't play here.
        copies.RemoveAll(c => c.Id == song.Id && !song.Extra.ContainsKey("substituteFor"));
        menu.Items.Add(new MenuFlyoutItem { Text = Strings.T("Version on YouTube Music"), IsEnabled = false });
        if (App.Services.StandInChoices.Choice(SongKey.Of(song)) is not null)
        {
            var automatic = new MenuFlyoutItem { Text = Strings.T("Automatic") };
            AutomationProperties.SetAutomationId(automatic, "Version-Automatic");
            automatic.Click += (_, _) => choose(null);
            menu.Items.Add(automatic);
        }
        if (copies.Count == 0) menu.Items.Add(new MenuFlyoutItem { Text = Strings.T("No other versions found."), IsEnabled = false });
        foreach (var copy in copies)
        {
            var length = copy.Duration is { } d ? " · " + TimeSpan.FromSeconds(Math.Round(d)).ToString(d >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : "";
            var item = new ToggleMenuFlyoutItem { Text = $"{copy.Title} · {copy.ArtistLine}{length}", IsChecked = copy.Id == chosenId };
            AutomationProperties.SetAutomationId(item, $"Version-{menu.Items.Count}");
            item.Click += (_, _) => choose(copy);
            menu.Items.Add(item);
        }
        return menu;
    }
}
