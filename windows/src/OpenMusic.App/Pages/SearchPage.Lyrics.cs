using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Pages;

/// <summary>Songs found by a line of their lyrics, in what is kept on this PC (iOS LyricsSearch.swift): nothing is asked
/// of anyone. At the end of a search in All and Songs, and in Your Music.</summary>
public sealed partial class SearchPage
{
    private readonly StackPanel _lyricsHits = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 20, 0, 0) };
    private CancellationTokenSource? _lyricsSearch;

    private void AddLyricsHits() => PageBody.Children.Insert(PageBody.Children.IndexOf(ShelfHost), _lyricsHits);

    private void ClearLyricsHits()
    {
        _lyricsSearch?.Cancel();
        _lyricsSearch = null;
        _lyricsHits.Children.Clear();
        _lyricsHits.Visibility = Visibility.Collapsed;
    }

    /// <param name="most">In Your Music all of them, beside a service's results the first five.</param>
    private async Task LoadLyricsHitsAsync(int most)
    {
        ClearLyricsHits();
        var search = _lyricsSearch = new CancellationTokenSource();
        var query = _query;
        IReadOnlyList<LyricsLibrary.Found> found;
        try { found = await App.Services.Lyrics.Library.SearchAsync(query, search.Token); }
        catch (OperationCanceledException) { return; }
        if (search.IsCancellationRequested || found.Count == 0) return;
        _lyricsHits.Children.Add(PageParts.Section(Strings.T("In Your Songs' Lyrics")));
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Margin = new Thickness(-12, 4, -12, 0) };
        ScrollViewer.SetVerticalScrollMode(list, ScrollMode.Disabled);
        AutomationProperties.SetAutomationId(list, "LyricsHits");
        AutomationProperties.SetName(list, Strings.T("In Your Songs' Lyrics"));
        foreach (var hit in found.Take(most)) list.Items.Add(Row(hit));
        list.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: LyricsLibrary.Found hit }) Play(hit, query);
        };
        _lyricsHits.Children.Add(list);
        _lyricsHits.Visibility = Visibility.Visible;
        // A line is a result too.
        Empty.Visibility = EmptyNote.Visibility = Visibility.Collapsed;
    }

    private static Grid Row(LyricsLibrary.Found hit)
    {
        var line = $"“{hit.Text}”";
        var art = new ArtworkView { Width = 44, Height = 44, Source = hit.Track.Artwork?.Url(120), Pixels = 88, CornerRadius = new CornerRadius(4) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        text.Children.Add(new TextBlock { Text = line, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = $"{hit.Track.DisplayTitle} · {hit.Track.ArtistLine}", Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        var time = new TextBlock { Text = hit.Time is { } at ? ViewModels.Format.Time(at) : "", Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(time, 2);
        var row = new Grid { Tag = hit, ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Stretch, Children = { art, text, time } };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ContextFlyout = MediaMenus.ForTrack(hit.Track);
        AutomationProperties.SetName(row, $"{line}, {hit.Track.DisplayTitle}, {hit.Track.ArtistLine}");
        AutomationProperties.SetHelpText(row, Strings.T("Plays the song from this line"));
        return row;
    }

    /// <summary>The song from that line, with its lyrics open. Lyrics without times start at the beginning.</summary>
    internal static void Play(LyricsLibrary.Found hit, string query)
    {
        var services = App.Services;
        var context = new PlaybackContext(PlaybackContextKind.Search, query);
        // A breath before the line, at the times the listener set.
        double? from = hit.Time is { } time ? Math.Max(0, time + services.Lyrics.Offset(hit.Track) / 1000.0 - 0.3) : null;
        if (Transport.PlayThere([new QueueEntry(hit.Track, context: context)], 0, from ?? 0, shuffled: Transport.ShufflesThere ?? false)) return;
        services.Player.Play([hit.Track], context: context);
        if (from is { } line) services.Player.Seek(line);
        ShellPage.Current.ShowLyrics(true);
    }
}
