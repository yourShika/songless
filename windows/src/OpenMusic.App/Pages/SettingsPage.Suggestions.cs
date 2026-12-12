using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Suggestions: what Songless shows on Home by itself, and the songs and artists it doesn't suggest any
/// more (iOS <c>SuggestionsSettingsPage</c>).</summary>
public sealed partial class SettingsPage
{
    private static string SuggestionsSummary() => $"{T("Continue Listening")}, {T("Your Mix")}, {T("Finds")}, {T("Release Radar")}, {T("Not Suggested")}";

    private void BuildSuggestionsPage()
    {
        var values = S.Settings.Values;
        void Switch(string glyph, string title, string caption, bool on, Action<bool> set, string id) =>
            Body.Children.Add(Card(glyph, title, caption, Toggle(on, v => { set(v); S.Settings.Save(); S.Suggestions.SettingsChanged(); }, id)));

        Body.Children.Add(Header(T("On Home")));
        Switch("\uE768", T("Continue Listening"), T("The last albums, playlists and queues, with the song and the place in it. Nothing is loaded for it."),
            values.ContinueListening, v => values.ContinueListening = v, "ContinueListeningSwitch");
        Switch("\uE8D6", T("Your Mix"), T("New every day: songs you know, and about a third that are new to you, from every service. Made once a day with a few lookups."),
            values.DailyMix, v => values.DailyMix = v, "DailyMixSwitch");
        Switch("\uE734", T("Finds"), T("Keeps songs that were suggested to you and that you heard to the end."),
            values.Finds, v => values.Finds = v, "FindsSwitch");
        Switch("\uE789", T("Release Radar"), T("New albums and singles of the artists you hear and follow. Songless looks once a day, a few artists at a time."),
            values.ReleaseRadar, v => values.ReleaseRadar = v, "ReleaseRadarSwitch");
        Body.Children.Add(Card("\uEA8F", T("Notify About New Releases"), T("Windows shows a notification when Release Radar found something, once a day at most."),
            Toggle(values.ReleaseNotices, v => { values.ReleaseNotices = v; S.Settings.Save(); }, "ReleaseNoticesSwitch")));

        Body.Children.Add(Header(T("Not Suggested")));
        var list = new StackPanel { Spacing = 4 };
        Body.Children.Add(list);
        FillNotSuggested(list);
        void Changed() => FillNotSuggested(list);
        list.Loaded += (_, _) => { S.Suggestions.BlocksChanged += Changed; Changed(); };
        list.Unloaded += (_, _) => S.Suggestions.BlocksChanged -= Changed;
    }

    private static void FillNotSuggested(StackPanel list)
    {
        list.Children.Clear();
        var artists = S.Suggestions.BlockedArtists;
        var songs = S.Suggestions.BlockedSongs;
        list.Children.Add(new TextBlock
        {
            Text = artists.Count + songs.Count == 0
                ? T("Nothing here. Choose Don't Suggest Again in the menu of a song or an artist, and radio, Shuffle & Discover, Your Mix and Release Radar leave it out.")
                : T("Radio, Shuffle & Discover, Your Mix, Finds and Release Radar leave these out. Your own playlists play them as ever."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 8),
        });
        foreach (var (_, name) in artists)
            list.Children.Add(NotSuggestedRow(MediaMenus.ArtistGlyph, name, T("Artist"), () => S.Suggestions.UnblockArtist(name)));
        foreach (var (_, song) in songs)
        {
            FrameworkElement? cover = song.Artwork?.Url(96) is { } url ? new ArtworkView { Source = url, Pixels = 40, Width = 40, Height = 40, CornerRadius = new CornerRadius(4) } : null;
            list.Children.Add(NotSuggestedRow((object?)cover ?? "\uE8D6", song.DisplayTitle, song.ArtistLine, () => S.Suggestions.Unblock(song)));
        }
        if (artists.Count + songs.Count < 2) return;
        list.Children.Add(new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            Children = { Plain(T("Suggest All Again"), "SuggestAllAgain", AskUnblockAllAsync) },
        });
    }

    private static Grid NotSuggestedRow(object icon, string title, string caption, Action again)
    {
        var button = new Button { Content = T("Suggest Again") };
        AutomationProperties.SetName(button, $"{T("Suggest Again")}: {title}");
        button.Click += (_, _) => again();
        return Card(icon, title, caption, button, "NotSuggested");
    }

    private static async Task AskUnblockAllAsync()
    {
        var answer = await Dialogs.ShowAsync(new ContentDialog
        {
            Title = T("Suggest all of them again?"),
            Content = new TextBlock { Text = T("Every song and artist on the list can be suggested again, also on the devices that share a hub with this one."), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = T("Suggest All Again"),
            CloseButtonText = Get("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Close,
        });
        if (answer == ContentDialogResult.Primary) S.Suggestions.UnblockAll();
    }
}
