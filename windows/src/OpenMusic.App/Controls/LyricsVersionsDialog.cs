using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;
using Format = OpenMusic.App.ViewModels.Format;

namespace OpenMusic.App.Controls;

/// <summary>Choose Lyrics… (iOS <c>LyricsVersionsSheet</c>): what Songless finds, none at all, or one of the versions LRCLIB
/// has, the ones as long as the song first. A click takes it; the choice is remembered for the song.</summary>
internal static class LyricsVersionsDialog
{
    public static async Task ShowAsync(XamlRoot root, Track track)
    {
        var service = App.Services.Lyrics;
        var dialog = new ContentDialog { Title = T("Choose Lyrics"), CloseButtonText = T("Done"), DefaultButton = ContentDialogButton.Close, XamlRoot = root };
        dialog.Resources["ContentDialogMaxWidth"] = 620.0;
        AutomationProperties.SetAutomationId(dialog, "ChooseLyricsDialog");

        var query = new TextBox { PlaceholderText = T("Title and artist") };
        AutomationProperties.SetAutomationId(query, "LyricsSearchBox");
        AutomationProperties.SetName(query, T("Title and artist"));
        var search = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Stretch };
        AutomationProperties.SetName(search, T("Search"));
        Grid.SetColumn(search, 1);
        var bar = new Grid { ColumnSpacing = 8, Children = { query, search } };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var state = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(state, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var busy = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
        AutomationProperties.SetAutomationId(list, "LyricsVersions");
        AutomationProperties.SetName(list, T("Choose Lyrics"));

        var current = service.Choice(track);
        var automatic = Row(T("Automatic"), T("What Songless finds by itself"), null, null, null, current is null, "");
        automatic.Tag = new Pick(null, null);
        var none = Row(T("No Lyrics for This Song"), null, null, null, null, current == LyricsChoice.Off, "");
        none.Tag = new Pick(LyricsChoice.Off, null);

        var request = 0;
        async Task Load()
        {
            var mine = ++request;
            list.Items.Clear();
            list.Items.Add(automatic);
            list.Items.Add(none);
            state.Visibility = Visibility.Collapsed;
            busy.Visibility = Visibility.Visible;
            try
            {
                var client = service.Client();
                var typed = query.Text.Trim();
                IReadOnlyList<LrcLibClient.Record> found;
                if (typed.Length > 0) found = await client.SearchAsync(typed);
                else
                {
                    var (title, artist) = Names(track);
                    found = await client.SearchAsync(title, artist);
                    // Not under that artist: under any.
                    if (found.Count == 0) found = await client.SearchAsync($"{artist} {title}");
                }
                if (mine != request) return;
                var length = App.Services.Player.Current?.Id == track.Id ? App.Services.Player.Duration ?? track.Duration : track.Duration;
                var versions = LrcLibClient.Choices(found, length);
                foreach (var record in versions)
                {
                    var choice = new LyricsChoice(record.Id);
                    var row = Version(record, current == choice);
                    row.Tag = new Pick(choice, record);
                    list.Items.Add(row);
                }
                Say(versions.Count == 0 ? T("No lyrics found. Try other words.") : "");
            }
            catch (Exception e)
            {
                if (mine == request) Say(e.Message);
                Log.Info($"lyrics: versions failed ({e.GetType().Name}: {e.Message})");
            }
            finally
            {
                if (mine == request) busy.Visibility = Visibility.Collapsed;
            }
        }
        void Say(string text)
        {
            state.Text = text;
            state.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        query.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            _ = Load();
        };
        search.Click += (_, _) => _ = Load();
        list.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is not FrameworkElement { Tag: Pick pick }) return;
            if (service.Choose(track, pick.Choice, pick.Record)) dialog.Hide();
            else Say(T("This couldn't be saved: there are too many songs with their own lyrics settings."));
        };

        var layout = new Grid { RowSpacing = 10, Width = 520, Height = 480 };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            layout.RowDefinitions.Add(new RowDefinition { Height = height });
        var foot = new TextBlock
        {
            Text = T("Versions come from LRCLIB. Your choice and the timing are remembered for this song, also on your other devices when they are connected through Songless Hub."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap,
        };
        var status = new StackPanel { Children = { busy, state } };
        foreach (var (element, row) in new (FrameworkElement, int)[] { (bar, 0), (status, 1), (list, 2), (foot, 3) })
        {
            Grid.SetRow(element, row);
            layout.Children.Add(element);
        }
        dialog.Content = layout;
        _ = Load();
        await Dialogs.ShowAsync(dialog);
        request++;
    }

    private sealed record Pick(LyricsChoice? Choice, LrcLibClient.Record? Record);

    /// <summary>The song's name without "(Official Video)" and the artist in front of it.</summary>
    internal static (string Title, string Artist) Names(Track track)
    {
        var artist = track.Artists.Count > 0 ? track.Artists[0].Name : "";
        var title = TitleNoise.Clean(track.Title);
        if (artist.Length > 0 && title.IndexOf(" - ", StringComparison.Ordinal) is > 0 and var dash && title[..dash].Contains(artist, StringComparison.CurrentCultureIgnoreCase))
            title = title[(dash + 3)..];
        return (title, artist);
    }

    private static Grid Version(LrcLibClient.Record record, bool selected)
    {
        var synced = !string.IsNullOrWhiteSpace(record.SyncedLyrics);
        var lines = synced ? LrcLibClient.LyricsFrom(record)?.Lines.Select(l => l.Text) : record.PlainLyrics?.Split('\n');
        var preview = string.Join("\n", (lines ?? []).Select(l => l.Trim()).Where(l => l.Length > 0).Take(2));
        var names = string.Join(" · ", new[] { record.ArtistName, record.AlbumName }.Where(n => !string.IsNullOrEmpty(n)));
        return Row(record.TrackName ?? "", names, preview, record.Duration, synced ? T("Synced") : T("Text Only"), selected, $"LyricsVersion{record.Id}");
    }

    private static Grid Row(string title, string? detail, string? preview, double? length, string? badge, bool selected, string id)
    {
        var text = new StackPanel { Spacing = 1 };
        text.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        TextBlock Caption(string value) => new() { Text = value, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        if (!string.IsNullOrEmpty(detail)) text.Children.Add(Caption(detail));
        if (!string.IsNullOrEmpty(preview))
        {
            var lines = Caption(preview);
            lines.FontStyle = Windows.UI.Text.FontStyle.Italic;
            lines.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(lines);
        }
        TextBlock Aside(string value)
        {
            var caption = Caption(value);
            caption.TextAlignment = TextAlignment.Right;
            return caption;
        }
        var side = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0) };
        if (length is > 0) side.Children.Add(Aside(Format.Time(length)));
        if (badge is not null) side.Children.Add(Aside(badge));
        var check = new FontIcon { Glyph = "", FontSize = 14, Opacity = selected ? 1 : 0, VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { ColumnSpacing = 14, Padding = new Thickness(0, 8, 0, 8), MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        Grid.SetColumn(side, 2);
        row.Children.Add(check);
        row.Children.Add(text);
        row.Children.Add(side);
        AutomationProperties.SetName(row, string.Join(", ", new[] { title, detail, badge, length is > 0 ? Format.Time(length) : null, selected ? T("Selected") : null }.Where(s => !string.IsNullOrEmpty(s))));
        if (id.Length > 0) AutomationProperties.SetAutomationId(row, id);
        return row;
    }
}
