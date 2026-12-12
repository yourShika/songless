using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary><see cref="ConvertPage"/>'s pieces: a song with what differs from the original, its preview button, and the
/// dialog that searches for one song.</summary>
internal static class ConvertParts
{
    /// <summary>An element whose colors follow the window's light or dark theme (a brush looked up in code keeps the one it
    /// was looked up in).</summary>
    public static T Themed<T>(string xaml) where T : FrameworkElement =>
        (T)XamlReader.Load(xaml.Insert(xaml.IndexOfAny([' ', '/', '>'], 1), " xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'"));

    public static ArtworkView Cover(Track track, double size) =>
        new() { Width = size, Height = size, CornerRadius = new CornerRadius(4), Pixels = (int)size, Source = track.Artwork?.Url(160) };

    /// <summary>Cover, texts (as wide as there is room), buttons.</summary>
    public static Grid Row(FrameworkElement art, FrameworkElement texts, FrameworkElement actions)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 8, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(art);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        return grid;
    }

    /// <summary>A match: its title, artist and length, and what differs from the <paramref name="song"/> it stands for. Its
    /// service's mark shows when it isn't the <paramref name="target"/>'s.</summary>
    public static StackPanel SongLine(Track track, Track? song, ProviderId? target)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(FullTextTip(new TextBlock { Text = track.DisplayTitle, Style = Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap }));
        var line = Line(track.Provider != target && !track.IsListed ? track.Provider : null, track.ArtistLine, track);
        if (song is not null)
            foreach (var (text, warns) in Hints(SongMatching.ScoreByName(track, song)))
            {
                var chip = Themed<Border>("<Border CornerRadius='8' Padding='6,0,6,1' VerticalAlignment='Center' Background='{ThemeResource SubtleFillColorSecondaryBrush}'/>");
                var label = Themed<TextBlock>($"<TextBlock FontSize='11' Foreground='{{ThemeResource {(warns ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush")}}}'/>");
                label.Text = text;
                chip.Child = label;
                chip.Margin = new Thickness(6, 0, 0, 0);
                AddRight(line, chip);
            }
        panel.Children.Add(line);
        return panel;
    }

    public static string ArtistAndLength(Track track) =>
        string.Join(" · ", new[] { track.ArtistLine, track.Duration is { } d ? Clock(d) : "" }.Where(s => s.Length > 0));

    /// <summary>The original song, small: what the match stands in for.</summary>
    public static Grid SourceLine(Track track) =>
        Line(track.IsListed ? null : track.Provider, string.Join(" — ", new[] { track.DisplayTitle, track.ArtistLine }.Where(s => s.Length > 0)), track);

    /// <summary>A service's mark, a text and the song's length. Only the text gets shorter when there's no room: the length,
    /// and the hints added after it, tell whether it is the same song.</summary>
    private static Grid Line(ProviderId? service, string text, Track track)
    {
        var line = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        if (service is { } id)
        {
            var mark = Mark(id);
            mark.Margin = new Thickness(0, 0, 6, 0);
            line.Children.Add(mark);
        }
        var name = FullTextTip(Small(text));
        Grid.SetColumn(name, 1);
        line.Children.Add(name);
        if (track.Duration is not { } length) return line;
        var time = Small((text.Length > 0 ? "· " : "") + Clock(length));
        time.Margin = new Thickness(text.Length > 0 ? 4 : 0, 0, 0, 0);
        AddRight(line, time);
        return line;
    }

    private static void AddRight(Grid line, FrameworkElement element)
    {
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(element, line.ColumnDefinitions.Count - 1);
        line.Children.Add(element);
    }

    /// <summary>Shows the whole text on hover while it is cut off.</summary>
    private static TextBlock FullTextTip(TextBlock block)
    {
        block.IsTextTrimmedChanged += (b, _) => ToolTipService.SetToolTip(b, b.IsTextTrimmed ? b.Text : null);
        return block;
    }

    /// <summary>"+0:12" when the length differs by 2 s or more, and the versions ("Live", "Not Remix"); warning ones where
    /// the original differs.</summary>
    public static IEnumerable<(string Text, bool Warns)> Hints(SongMatching.Score score)
    {
        if (score.LengthDifference is { } d && Math.Abs(d) >= 2) yield return ((d > 0 ? "+" : "−") + Clock(Math.Abs(d)), Math.Abs(d) > 10);
        foreach (var version in score.CandidateVersions.Union(score.VersionDifference).Order())
            yield return (score.CandidateVersions.Contains(version) ? version.Label() : F("Not {0}", version.Label()), score.VersionDifference.Contains(version));
    }

    private static FrameworkElement Mark(ProviderId provider)
    {
        var mark = BrandMarks.For(provider, 12);
        mark.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(mark, provider.DisplayName());
        return mark;
    }

    private static TextBlock Small(string text) => new()
    {
        Text = text,
        Style = Style("OpenMusicSecondaryCaptionStyle"),
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static string Clock(double seconds)
    {
        var s = Math.Max(0, (int)Math.Floor(seconds));
        return s >= 3600
            ? string.Create(CultureInfo.InvariantCulture, $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{s / 60}:{s % 60:00}");
    }

    // MARK: Preview

    public static Button PreviewButton(Track track, PreviewPlayer preview)
    {
        var button = new Button { Style = Style("TransportButtonStyle"), Tag = track };
        AutomationProperties.SetAutomationId(button, "ConvertPreview");
        ShowPreviewState(button, preview);
        button.Click += (_, _) => preview.Toggle(track);
        return button;
    }

    public static void ShowPreviewState(Button button, PreviewPlayer preview)
    {
        var track = (Track)button.Tag;
        var active = preview.Active == track.Id;
        button.Content = active && preview.IsLoading
            ? new ProgressRing { Width = 16, Height = 16, MinWidth = 16, MinHeight = 16, IsActive = true }
            : new FontIcon { Glyph = active ? "" : preview.HasFailed(track) ? "" : "", FontSize = 14 };
        var label = active ? T("Stop Preview") : preview.HasFailed(track) ? T("The preview couldn't play.") : PreviewPlayer.Label(track);
        AutomationProperties.SetName(button, $"{label}, {track.DisplayTitle}");
        ToolTipService.SetToolTip(button, label);
    }

    // MARK: Search

    /// <summary>One song: searches the target or another service, previews, and gives back the one picked (null: closed).</summary>
    /// <param name="preview">The page's player: two would start the music over each other's previews.</param>
    public static async Task<Track?> SearchAsync(ConvertSession session, ConvertRow row, PreviewPlayer preview)
    {
        var target = session.Target.Id;
        using var closed = new CancellationTokenSource();
        Track? picked = null;

        var service = new ComboBox { Header = T("Service"), Width = 170 };
        foreach (var p in App.Services.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search)).OrderByDescending(p => p.Id == target))
            service.Items.Add(new ComboBoxItem { Content = p.Id.DisplayName(), Tag = p });
        service.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(service, "ConvertSearchService");
        var query = new AutoSuggestBox { Header = T("Search"), Text = SongMatching.Query(row.Source), QueryIcon = new SymbolIcon(Symbol.Find) };
        AutomationProperties.SetAutomationId(query, "ConvertSearchQuery");
        var fields = new Grid { ColumnSpacing = 8 };
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        fields.Children.Add(service);
        Grid.SetColumn(query, 1);
        fields.Children.Add(query);
        var note = Secondary("");
        note.Visibility = Visibility.Collapsed;
        var status = Secondary("");
        AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var results = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Height = 300,
            // Tab reaches each result and its preview button, not only the list.
            TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Local,
        };
        AutomationProperties.SetAutomationId(results, "ConvertResults");
        AutomationProperties.SetName(results, T("Results"));
        var body = new StackPanel { Spacing = 12, Width = 490 };
        body.Children.Add(SourceLine(row.Source));
        body.Children.Add(fields);
        body.Children.Add(note);
        body.Children.Add(status);
        body.Children.Add(results);
        var dialog = new ContentDialog { Title = T("Find a Match"), Content = body, CloseButtonText = T("Cancel") };

        void Say(string text)
        {
            status.Text = text;
            status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Show(IEnumerable<Track> tracks)
        {
            results.Items.Clear();
            foreach (var track in tracks)
            {
                var line = Row(Cover(track, 40), SongLine(track, row.Source, target), PreviewButton(track, preview));
                line.Tag = track;
                AutomationProperties.SetName(line, $"{track.DisplayTitle}, {track.ArtistLine}");
                results.Items.Add(line);
            }
            Say(results.Items.Count == 0 ? T("No results") : "");
        }

        var asked = 0;
        async Task Look()
        {
            if (service.SelectedItem is not ComboBoxItem { Tag: IMusicProvider from }) return;
            note.Text = from.Id == target ? "" : F("Songs from {0} can only go into a Songless Playlist, which can mix services. A {1} playlist leaves them out.", from.Id.DisplayName(), target.DisplayName());
            note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (query.Text.Trim() is not { Length: > 0 } text) return;
            var mine = ++asked;
            preview.Stop();
            results.Items.Clear();
            Say(T("Searching…"));
            try
            {
                var found = await session.SearchAsync(from, text, closed.Token);
                if (mine == asked) Show(SongMatching.Rank(found, row.Source).Ranked.Select(c => c.Track));
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Log.Info("convert: search failed: " + Log.Redact(e.Message));
                if (mine == asked) Say(T("The search didn't go through. Try searching again."));
            }
        }

        void RedrawPreviews()
        {
            foreach (var button in results.Items.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>())) ShowPreviewState(button, preview);
        }

        preview.Changed += RedrawPreviews;
        query.QuerySubmitted += (_, _) => _ = Look();
        service.SelectionChanged += (_, _) => _ = Look();
        results.ItemClick += (_, e) =>
        {
            picked = (e.ClickedItem as FrameworkElement)?.Tag as Track;
            dialog.Hide();
        };
        // What the matching found is shown as it is: no second request for the same answer.
        if (row.Candidates.Count > 0) Show(row.Candidates.Select(c => c.Track));
        else _ = Look();
        await Dialogs.ShowAsync(dialog);
        preview.Changed -= RedrawPreviews;
        preview.Stop();
        closed.Cancel();
        return picked;
    }
}
