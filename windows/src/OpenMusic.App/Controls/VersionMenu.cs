using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Controls;

/// <summary>The recordings on YouTube Music that may play for a song, to choose from: for a copy that plays
/// (<see cref="NowPlayingView"/>'s version mark) and for a song that can't play or was skipped
/// (<see cref="ShellPage.ChooseVersion"/>). All of them, also remixes and 8D edits: the listener may.</summary>
internal static class VersionMenu
{
    /// <summary>A search that takes longer than this is seen to be under way.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(250);

    /// <param name="chosenId">The copy that plays now or was chosen, ticked.</param>
    /// <param name="choose">Null: back to the one found by itself.</param>
    /// <param name="show">Opens the menu, at once when the search takes a while: the versions come in then.</param>
    public static async Task ShowAsync(Track song, string? chosenId, Action<Track?> choose, Action<MenuFlyout> show)
    {
        var menu = new MenuFlyout();
        var search = App.Services.StandInVersionsAsync(song);
        menu.Items.Add(Line(Strings.T("Version on YouTube Music")));
        MenuFlyoutItem? waits = null;
        if (await Task.WhenAny(search, Task.Delay(Patience)) != search)
        {
            menu.Items.Add(waits = Line(Strings.T("Loading…")));
            show(menu);
        }
        try
        {
            Fill(menu, await search, song, chosenId, choose);
        }
        catch (Exception error) when (error is ProviderException or HttpRequestException or TaskCanceledException)
        {
            Log.Info($"version: no list ({error.GetType().Name}: {error.Message})");
            menu.Items.Add(Line(NetworkErrors.Is(error) ? Strings.T("Check your internet connection.") : Strings.F("{0} gave no usable answer.", ProviderId.YouTubeMusic.DisplayName())));
        }
        if (waits is null) show(menu);
        else menu.Items.Remove(waits);
    }

    private static string Short(string text, int most) => text.Length <= most ? text : text[..(most - 1)].TrimEnd() + "…";

    private static MenuFlyoutItem Line(string text) => new() { Text = text, IsEnabled = false };

    private static void Fill(MenuFlyout menu, List<Track> copies, Track song, string? chosenId, Action<Track?> choose)
    {
        // The song itself can't play here.
        copies.RemoveAll(c => c.Id == song.Id && !song.Extra.ContainsKey("substituteFor"));
        if (App.Services.StandInChoices.Choice(SongKey.Of(song)) is not null)
        {
            var automatic = new MenuFlyoutItem { Text = Strings.T("Automatic") };
            AutomationProperties.SetAutomationId(automatic, "Version-Automatic");
            automatic.Click += (_, _) => choose(null);
            menu.Items.Add(automatic);
        }
        if (copies.Count == 0) menu.Items.Add(Line(Strings.T("No other versions found.")));
        var (number, own) = (0, App.Services.Player.SongFor(song));
        foreach (var copy in copies)
        {
            var length = copy.Duration is { } d ? TimeSpan.FromSeconds(Math.Round(d)).ToString(d >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : null;
            string Words(int title, int artists) => string.Join(" · ", new[] { Short(copy.Title, title), StandIns.VersionLabel(copy, own), length, Short(copy.ArtistLine, artists) }.Where(s => !string.IsNullOrEmpty(s)));
            // Which version and how long stay in sight: a menu's line doesn't wrap, and uploads have long titles.
            var (words, all) = (Words(48, 32), Words(int.MaxValue, int.MaxValue));
            var item = new ToggleMenuFlyoutItem { Text = words, IsChecked = copy.Id == chosenId };
            AutomationProperties.SetAutomationId(item, $"Version-{++number}");
            AutomationProperties.SetName(item, all);
            if (words != all) ToolTipService.SetToolTip(item, all);
            item.Click += (_, _) => choose(copy);
            menu.Items.Add(item);
        }
    }
}
