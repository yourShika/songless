using System.Collections.ObjectModel;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>
/// Downloads: the songs saved for offline listening, newest first, with their size and the total; what's downloading
/// now (with progress, Cancel) and what couldn't be saved (Retry). Double-click plays the downloads from that song;
/// Remove Download (or Delete) takes songs off the PC. The iPhone's DownloadsPages.
/// </summary>
public sealed partial class DownloadsPage : Page
{
    private readonly StackPanel _content = new() { Padding = new Thickness(36, 20, 36, 24) };
    private readonly TextBlock _summary = Secondary("");
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly InfoBar _paused = new() { Severity = InfoBarSeverity.Warning, IsClosable = false, Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel _pending = new() { Spacing = 4 };
    private readonly StackPanel _empty = new() { Spacing = 6, Margin = new Thickness(0, 24, 0, 0) };
    private readonly TextBlock _savedHeading = Section(Strings.T("Downloaded"));
    private readonly TrackList _list;
    private readonly PlaybackContext _context = new(PlaybackContextKind.Playlist, Strings.T("Downloads"), "downloads");
    private readonly TextBlock _folder = Secondary("");
    private string _shape = "";

    private static DownloadCenter Center => DownloadCenter.Shared;

    public DownloadsPage()
    {
        InitializeComponent();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(Title(Strings.T("Downloads")));
        titles.Children.Add(_summary);
        header.Children.Add(titles);
        _actions.Children.Add(ActionButton(Strings.T("Play"), "", "DownloadsPlay", () => PlayAll(shuffled: false), accent: true));
        _actions.Children.Add(ActionButton(Strings.T("Shuffle"), "", "DownloadsShuffle", () => PlayAll(shuffled: true)));
        _actions.Children.Add(ActionButton(Strings.T("Remove All…"), "", "DownloadsRemoveAll", () => _ = RemoveAllAsync()));
        Grid.SetColumn(_actions, 1);
        header.Children.Add(_actions);
        _content.Children.Add(header);
        _content.Children.Add(_paused);

        _content.Children.Add(_pending);

        _empty.Children.Add(new TextBlock { Text = Strings.T("No Downloads"), Style = Style("SubtitleTextBlockStyle") });
        _empty.Children.Add(Secondary(Strings.T("Right-click a song, album or playlist and choose Download to listen without the internet.")));
        _content.Children.Add(_empty);

        _savedHeading.Margin = new Thickness(0, 20, 0, 4);
        _content.Children.Add(_savedHeading);
        _list = new TrackList
        {
            Embedded = true,
            Context = _context,
            PlayFrom = row => (Center.Store.All.Select(s => s.Track).ToList(), row.Index),
            RemoveRows = (Strings.T("Remove Download"), Remove),
        };
        _content.Children.Add(_list);
        _folder.Margin = new Thickness(0, 20, 0, 0);
        _folder.IsTextSelectionEnabled = true;
        _content.Children.Add(_folder);
        Content = new ScrollViewer { Content = _content };
        AutomationProperties.SetAutomationId(_content, "DownloadsPage");
        Loaded += (_, _) => Center.Changed += Redraw;
        Unloaded += (_, _) => Center.Changed -= Redraw;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _shape = "";
        Draw();
    }

    private void Redraw() => DispatcherQueue.TryEnqueue(Draw);

    private static Button ActionButton(string text, string glyph, string id, Action run, bool accent = false)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        content.Children.Add(new TextBlock { Text = text });
        var button = new Button { Content = content };
        if (accent) button.Style = Style("AccentButtonStyle");
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => run();
        return button;
    }

    private void Draw()
    {
        var store = Center.Store;
        var songs = store.All;
        var pending = Center.Pending;
        var failed = Center.FailedSongs;
        _summary.Text = songs.Count == 0 ? "" : $"{Songs(songs.Count)} · {DownloadCenter.FormatBytes(store.TotalBytes)}";
        _summary.Visibility = songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _actions.Visibility = songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = songs.Count == 0 && pending.Count == 0 && failed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _savedHeading.Visibility = songs.Count > 0 && (pending.Count > 0 || failed.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        _folder.Text = Strings.F("Saved in {0}", store.Folder);
        _paused.IsOpen = Center.PausedUntil is { } until;
        if (Center.PausedUntil is { } resume)
        {
            _paused.Title = Strings.T("Downloads are paused");
            _paused.Message = Strings.F("YouTube asks to confirm this isn't a bot. Downloads go on at {0}.", resume.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture));
        }
        DrawPending(pending, failed);

        // The saved list only changes when a song was saved or removed: keep it (and its scroll and selection) otherwise.
        var shape = string.Join('|', songs.Select(s => s.Id));
        if (shape == _shape) return;
        _shape = shape;
        var rows = new ObservableCollection<TrackRow>();
        var index = 0;
        foreach (var song in songs)
        {
            var size = DownloadCenter.FormatBytes(song.Bytes);
            var album = song.Track.Album?.Title;
            var from = song.Source is null ? "" : " · " + Strings.F("from {0}", ProviderId.YouTubeMusic.DisplayName());
            rows.Add(new TrackRow(song.Track, index++) { ShowArtist = true, Album = (string.IsNullOrEmpty(album) ? size : $"{size} · {album}") + from });
        }
        _list.Rows = rows;
        _list.Visibility = songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void DrawPending(IReadOnlyList<(Track Track, double Progress, bool Running)> pending, IReadOnlyList<(Track Track, string Message)> failed)
    {
        _pending.Children.Clear();
        if (pending.Count > 0)
        {
            var heading = new Grid { Margin = new Thickness(0, 20, 0, 4) };
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            heading.Children.Add(new TextBlock { Text = Strings.F("Downloading ({0})", pending.Count), Style = Style("SubtitleTextBlockStyle") });
            var cancelAll = new HyperlinkButton { Content = Strings.T("Cancel All"), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(cancelAll, "DownloadsCancelAll");
            cancelAll.Click += (_, _) => Center.CancelAll();
            Grid.SetColumn(cancelAll, 1);
            heading.Children.Add(cancelAll);
            _pending.Children.Add(heading);
            foreach (var (track, progress, running) in pending.Take(30))
            {
                var bar = new ProgressBar { Value = progress * 100, IsIndeterminate = running && progress <= 0, Width = 160, VerticalAlignment = VerticalAlignment.Center, Opacity = running ? 1 : 0.4 };
                var cancel = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6) };
                AutomationProperties.SetName(cancel, Strings.T("Cancel Download"));
                ToolTipService.SetToolTip(cancel, Strings.T("Cancel Download"));
                var t = track;
                cancel.Click += (_, _) => Center.Cancel(t);
                _pending.Children.Add(Row(track, running ? Strings.F("{0} %", (int)Math.Round(progress * 100)) : Strings.T("Waiting"), bar, cancel));
            }
            if (pending.Count > 30) _pending.Children.Add(Secondary(Strings.F("and {0} more", pending.Count - 30)));
        }
        if (failed.Count > 0)
        {
            var heading = Section(Strings.T("Couldn't Download"));
            heading.Margin = new Thickness(0, 20, 0, 4);
            _pending.Children.Add(heading);
            foreach (var (track, message) in failed.Take(30))
            {
                var t = track;
                var retry = new Button { Content = Strings.T("Try Again") };
                retry.Click += (_, _) => Center.Download([t]);
                var dismiss = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6) };
                AutomationProperties.SetName(dismiss, Strings.T("Dismiss"));
                dismiss.Click += (_, _) => Center.DismissFailure(t);
                _pending.Children.Add(Row(track, message, retry, dismiss));
            }
        }
    }

    /// <summary>A pending or failed song: title and artist, a status line, and controls on the right.</summary>
    private static Grid Row(Track track, string status, params FrameworkElement[] right)
    {
        var grid = new Grid { Style = Style("OpenMusicCardGridStyle") };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = track.Title, TextTrimming = TextTrimming.CharacterEllipsis });
        var detail = string.Join(" · ", new[] { track.ArtistLine, track.Provider.DisplayName(), status }.Where(s => s.Length > 0));
        text.Children.Add(new TextBlock { Text = detail, Style = Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        grid.Children.Add(text);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var r in right) controls.Children.Add(r);
        Grid.SetColumn(controls, 1);
        grid.Children.Add(controls);
        return grid;
    }

    private void PlayAll(bool shuffled)
    {
        var tracks = Center.Store.All.Select(s => s.Track).ToList();
        if (tracks.Count > 0) App.Services.Player.Play(tracks, shuffled: shuffled, context: _context);
    }

    private static void Remove(IReadOnlyList<TrackRow> rows)
    {
        foreach (var row in rows) Center.Remove(row.Track);
        var what = rows.Count == 1 ? rows[0].Title : Strings.F("{0} songs", rows.Count);
        ShellPage.Current.ShowNotice(Strings.F("Removed the download of “{0}”", what), InfoBarSeverity.Informational);
    }

    private async Task RemoveAllAsync()
    {
        var store = Center.Store;
        var dialog = new ContentDialog
        {
            Title = Strings.T("Remove All Downloads?"),
            Content = Strings.F("{0} ({1}) go from this PC. The songs stay on their services and in your playlists.", Songs(store.Count), DownloadCenter.FormatBytes(store.TotalBytes)),
            PrimaryButtonText = Strings.T("Remove All"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        Center.RemoveAll();
    }
}
