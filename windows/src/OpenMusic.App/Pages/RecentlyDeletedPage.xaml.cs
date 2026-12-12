using System.Globalization;
using OpenMusic.App.Services;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>
/// Library › Recently Deleted: Songless playlists deleted here or on another device in the last 30 days, with their
/// songs (iOS RecentlyDeletedPage). Restore brings one back, on the other devices too; Delete Now lets go of it at once.
/// </summary>
public sealed partial class RecentlyDeletedPage : Page
{
    private readonly StackPanel _content = new() { Padding = new Thickness(36, 20, 36, 24) };
    private readonly Button _deleteAll = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _rows = new() { Spacing = 4, Margin = new Thickness(0, 16, 0, 0) };

    private static MixStore Mixes => App.Services.Mixes;

    public RecentlyDeletedPage()
    {
        InitializeComponent();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(Title(Strings.T("Recently Deleted")));
        var note = Secondary(Strings.T("Deleted playlists stay here for 30 days. Restoring one brings it back with its songs, on your other devices too."));
        note.TextWrapping = TextWrapping.Wrap;
        titles.Children.Add(note);
        header.Children.Add(titles);
        _deleteAll.Content = Strings.T("Delete All");
        _deleteAll.Margin = new Thickness(16, 0, 0, 0);
        AutomationProperties.SetAutomationId(_deleteAll, "DeletedDeleteAll");
        _deleteAll.Click += async (_, _) => await DeleteForGoodAsync(Mixes.RecentlyDeleted, Strings.T("Delete all of these playlists for good?"),
            Strings.T("They can't be restored after that. The songs stay on their services."), Strings.T("Delete All"));
        Grid.SetColumn(_deleteAll, 1);
        header.Children.Add(_deleteAll);
        _content.Children.Add(header);
        _content.Children.Add(_rows);
        Content = new ScrollViewer { Content = _content };
        AutomationProperties.SetAutomationId(_content, "RecentlyDeletedPage");
        Loaded += (_, _) => Mixes.Changed += Draw;
        Unloaded += (_, _) => Mixes.Changed -= Draw;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Draw();

    private void Draw()
    {
        var entries = Mixes.RecentlyDeleted;
        _rows.Children.Clear();
        _deleteAll.Visibility = entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var entry in entries) _rows.Children.Add(Row(entry));
        if (entries.Count == 0)
            _rows.Children.Add(new TextBlock { Text = Strings.T("Nothing Deleted"), Style = Style("SubtitleTextBlockStyle") });
    }

    private static Border Row(KeptMix entry)
    {
        var mix = entry.Mix;
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(MixCover(mix, 56));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(new TextBlock { Text = mix.Title, Style = Style("CardTitleTextStyle") });
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        line.Children.Add(MixMarks(mix with { Pinned = null }));
        var until = (entry.At + KeptMix.KeepFor).ToLocalTime().ToString("M", CultureInfo.CurrentCulture);
        line.Children.Add(new TextBlock { Text = $"{Songs(mix.Tracks.Count)} · {Strings.F("Kept until {0}", until)}", Style = Style("CardSubtitleTextStyle") });
        text.Children.Add(line);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var restore = new Button { Content = Strings.T("Restore") };
        AutomationProperties.SetName(restore, Strings.F("Restore “{0}”", mix.Title));
        AutomationProperties.SetAutomationId(restore, "DeletedRestore");
        restore.Click += (_, _) =>
        {
            Mixes.RestoreDeleted(entry);
            ShellPage.Current.ShowNotice(Strings.F("Restored “{0}”", mix.Title), InfoBarSeverity.Success);
        };
        var delete = new Button { Content = Strings.T("Delete Now") };
        AutomationProperties.SetName(delete, $"{Strings.T("Delete Now")}: {mix.Title}");
        AutomationProperties.SetAutomationId(delete, "DeletedDeleteNow");
        delete.Click += async (_, _) => await DeleteForGoodAsync([entry], Strings.F("Delete “{0}” for good?", mix.Title),
            Strings.T("It can't be restored after that. The songs stay on their services."), Strings.T("Delete Now"));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { restore, delete } };
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        return new Border
        {
            Child = grid,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        };
    }

    private static async Task DeleteForGoodAsync(IReadOnlyList<KeptMix> entries, string question, string detail, string action)
    {
        var dialog = new ContentDialog
        {
            Title = question,
            Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action,
            CloseButtonText = Strings.Get("Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) Mixes.DeleteForGood(entries);
    }
}
