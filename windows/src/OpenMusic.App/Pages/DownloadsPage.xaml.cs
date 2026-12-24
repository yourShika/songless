using System.Collections.ObjectModel;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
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
    /// <summary>Everything above the songs. It is the list's header, so the list scrolls by itself and only makes the rows
    /// that are on screen: hundreds of songs, and new ones every moment while another device sends its own.</summary>
    private readonly StackPanel _content = new() { Padding = new Thickness(8, 20, 8, 0) };
    private readonly TextBlock _summary = Secondary("");
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly InfoBar _paused = new() { Severity = InfoBarSeverity.Warning, IsClosable = false, Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel _pending = new() { Spacing = 4 };
    private readonly StackPanel _empty = new() { Spacing = 6, Margin = new Thickness(0, 24, 0, 0) };
    private readonly TextBlock _savedHeading = Section(Strings.T("Downloaded"));
    private readonly TrackList _list;
    private readonly PlaybackContext _context = new(PlaybackContextKind.Playlist, Strings.T("Downloads"), "downloads");
    private readonly TextBlock _folder = Secondary("");
    private ObservableCollection<TrackRow>? _rows;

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
        _content.Children.Add(SmartCard());

        _content.Children.Add(_pending);

        _empty.Children.Add(new TextBlock { Text = Strings.T("No Downloads"), Style = Style("SubtitleTextBlockStyle") });
        _empty.Children.Add(Secondary(Strings.T("Right-click a song, album or playlist and choose Download to listen without the internet.")));
        _content.Children.Add(_empty);

        _savedHeading.Margin = new Thickness(0, 20, 0, 4);
        _content.Children.Add(_savedHeading);
        _list = new TrackList
        {
            Header = _content,
            Footer = _folder,
            Padding = new Thickness(28, 0, 28, 24),
            Context = _context,
            PlayFrom = PlayFrom,
            RemoveRows = (Strings.T("Remove Download"), Remove),
        };
        _folder.Margin = new Thickness(8, 20, 8, 0);
        _folder.IsTextSelectionEnabled = true;
        Content = _list;
        AutomationProperties.SetAutomationId(_content, "DownloadsPage");
        Loaded += (_, _) => Center.Changed += Redraw;
        Loaded += (_, _) => GameMode.Changed += Redraw;
        Unloaded += (_, _) => GameMode.Changed -= Redraw;
        Unloaded += (_, _) => Center.Changed -= Redraw;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _rows = null;
        Draw();
    }

    private bool _redraws;

    /// <summary>Draws once for everything that changes until then.</summary>
    private void Redraw()
    {
        if (_redraws) return;
        _redraws = DispatcherQueue.TryEnqueue(() =>
        {
            _redraws = false;
            Draw();
        });
    }

    private static (IReadOnlyList<Track> Tracks, int Index) PlayFrom(TrackRow row)
    {
        var tracks = Center.Store.All.Select(s => s.Track).ToList();
        return (tracks, Math.Max(0, tracks.FindIndex(t => t.Id == row.Track.Id)));
    }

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
        DrawSmart();
        _paused.IsOpen = Center.PausedUntil is { } until;
        if (Center.PausedUntil is { } resume)
        {
            _paused.Title = Strings.T("Downloads are paused");
            _paused.Message = Strings.F("YouTube asks to confirm this isn't a bot. Downloads go on at {0}.", resume.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture));
        }
        else if (GameMode.Active && pending.Any(p => !p.Running))
        {
            _paused.Title = Strings.T("Game Mode is on");
            _paused.Message = Strings.T("The next downloads start when the game is over.");
            _paused.IsOpen = true;
        }
        DrawPending(pending, failed);

        DrawSaved(songs);
    }

    /// <summary>So many changes at once and the list is made anew.</summary>
    private const int ManyChanges = 60;

    /// <summary>The saved songs, newest first. Only rows that came, went or say something else change: the others stay, with
    /// the place in the list and the selection.</summary>
    private void DrawSaved(IReadOnlyList<DownloadedSong> songs)
    {
        if (_rows is { } rows)
        {
            var wanted = songs.ToDictionary(s => s.Id, Line, StringComparer.Ordinal);
            var gone = Enumerable.Range(0, rows.Count).Where(i => wanted.GetValueOrDefault(rows[i].Track.Id) != rows[i].Album).ToList();
            if (gone.Count + songs.Count - (rows.Count - gone.Count) <= ManyChanges)
            {
                for (var i = gone.Count - 1; i >= 0; i--) rows.RemoveAt(gone[i]);
                var isInOrder = true;
                for (var i = 0; i < songs.Count && isInOrder; i++)
                {
                    if (i < rows.Count && rows[i].Track.Id == songs[i].Id) continue;
                    // One that is further down got a new date: rare enough for a new list.
                    isInOrder = rows.Count < songs.Count;
                    if (isInOrder) rows.Insert(i, Row(songs[i]));
                }
                if (isInOrder && rows.Count == songs.Count) return;
            }
        }
        _list.Replace(_rows = new ObservableCollection<TrackRow>(songs.Select(Row)));

        TrackRow Row(DownloadedSong song) => new(song.Track, 0) { ShowArtist = true, HidesDownloaded = true, Album = Line(song) };
    }

    /// <summary>What a row says beside the song: size, album and where it came from.</summary>
    private static string Line(DownloadedSong song)
    {
        // It isn't played; Download in its menu gets the song itself.
        if (Center.Store.HoldsAnotherVersion(song.Id)) return Strings.T("This download holds another version of the song.");
        var album = song.Track.Album?.Title;
        var mark = Center.Smart.IsSmart(song.Track) ? " · " + Strings.T("Smart Download") : "";
        var from = song.Source is not { } source ? "" : " · " + Strings.F("from {0}", source.Provider.DisplayName());
        if (DownloadCenter.FromDevice(song.FromDevice) is { } device) from += " · " + device;
        return DownloadCenter.FormatBytes(song.Bytes) + mark + (string.IsNullOrEmpty(album) ? "" : $" · {album}") + from;
    }

    private readonly TextBlock _pendingHeading = new() { Style = Style("SubtitleTextBlockStyle") };
    private readonly Grid _pendingHead = new() { Margin = new Thickness(0, 20, 0, 4), Visibility = Visibility.Collapsed };
    private readonly StackPanel _pendingRows = new() { Spacing = 4 };
    private readonly TextBlock _pendingMore = Secondary("");
    private readonly TextBlock _failedHeading = Section(Strings.T("Couldn't Download"));
    private readonly StackPanel _failedRows = new() { Spacing = 4 };
    private readonly Dictionary<string, SongRow> _pendingById = [], _failedById = [];

    /// <summary>A song on its way or failed, as long as it's listed: its row stays, only what it says changes, so a click
    /// on its buttons (and the keyboard focus) isn't lost to the next bit of progress.</summary>
    private sealed record SongRow(Track Track, Grid View, TextBlock Detail, ProgressBar? Bar)
    {
        public void Say(string status, double progress = 0, bool running = false)
        {
            var detail = string.Join(" · ", new[] { Track.ArtistLine, Track.Provider.DisplayName(), status }.Where(s => s.Length > 0));
            if (Detail.Text != detail) Detail.Text = detail;
            if (Bar is null) return;
            Bar.IsIndeterminate = running && progress <= 0;
            Bar.Value = progress * 100;
            Bar.Opacity = running ? 1 : 0.4;
        }
    }

    private void BuildPending()
    {
        _pendingHead.ColumnDefinitions.Add(new ColumnDefinition());
        _pendingHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _pendingHead.Children.Add(_pendingHeading);
        var cancelAll = new HyperlinkButton { Content = Strings.T("Cancel All"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(cancelAll, "DownloadsCancelAll");
        cancelAll.Click += (_, _) => Center.CancelAll();
        Grid.SetColumn(cancelAll, 1);
        _pendingHead.Children.Add(cancelAll);
        _failedHeading.Margin = new Thickness(0, 20, 0, 4);
        foreach (var part in new UIElement[] { _pendingHead, _pendingRows, _pendingMore, _failedHeading, _failedRows }) _pending.Children.Add(part);
    }

    private void DrawPending(IReadOnlyList<(Track Track, double Progress, bool Running)> pending, IReadOnlyList<(Track Track, string Message)> failed)
    {
        if (_pending.Children.Count == 0) BuildPending();
        _pendingHead.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _pendingHeading.Text = Strings.F("Downloading ({0})", pending.Count);
        var shown = pending.Take(30).ToList();
        Sync(_pendingRows, _pendingById, shown.Select(p => p.Track).ToList(), PendingRow);
        foreach (var (track, progress, running) in shown)
            _pendingById[DownloadStore.SongId(track)].Say(running ? string.Join(" · ", new[] { Center.ComesFrom(track), $"{(int)Math.Round(progress * 100)} %" }.OfType<string>()) : Strings.T("Waiting"), progress, running);
        _pendingMore.Visibility = pending.Count > 30 ? Visibility.Visible : Visibility.Collapsed;
        _pendingMore.Text = Strings.F("and {0} more", pending.Count - 30);

        _failedHeading.Visibility = failed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var lost = failed.Take(30).ToList();
        Sync(_failedRows, _failedById, lost.Select(f => f.Track).ToList(), FailedRow);
        foreach (var (track, message) in lost) _failedById[DownloadStore.SongId(track)].Say(message);
    }

    /// <summary>Takes out the rows of songs that left, puts new ones in at their place, and leaves the others alone. The
    /// keyboard focus goes from a row that left to the one now in its place.</summary>
    private static void Sync(StackPanel panel, Dictionary<string, SongRow> rows, IReadOnlyList<Track> songs, Func<Track, SongRow> make)
    {
        var wanted = songs.Select(DownloadStore.SongId).ToHashSet();
        var focusAt = -1;
        foreach (var (id, row) in rows.Where(r => !wanted.Contains(r.Key)).ToList())
        {
            if (panel.XamlRoot is { } root && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is DependencyObject focused && ListHelpers.IsInside(focused, row.View))
                focusAt = panel.Children.IndexOf(row.View);
            panel.Children.Remove(row.View);
            rows.Remove(id);
        }
        for (var i = 0; i < songs.Count; i++)
        {
            // As the queue tells songs apart: a stand-in and the song with the same video are two.
            var id = DownloadStore.SongId(songs[i]);
            if (!rows.TryGetValue(id, out var row)) panel.Children.Insert(i, (rows[id] = make(songs[i])).View);
            else if (panel.Children.IndexOf(row.View) is var at && at != i) panel.Children.Move((uint)at, (uint)i);
        }
        if (focusAt < 0 || panel.Children.Count == 0) return;
        var next = (Grid)panel.Children[Math.Min(focusAt, panel.Children.Count - 1)];
        next.UpdateLayout();
        ListHelpers.Descendant<Button>(next)?.Focus(FocusState.Programmatic);
    }

    private static SongRow PendingRow(Track track)
    {
        var bar = new ProgressBar { Width = 160, VerticalAlignment = VerticalAlignment.Center };
        var cancel = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6) };
        AutomationProperties.SetName(cancel, Strings.T("Cancel Download"));
        ToolTipService.SetToolTip(cancel, Strings.T("Cancel Download"));
        cancel.Click += (_, _) => Center.Cancel(track);
        return Row(track, bar, bar, cancel);
    }

    private static SongRow FailedRow(Track track)
    {
        var retry = new Button { Content = Strings.T("Try Again") };
        retry.Click += (_, _) => Center.Download([track]);
        var dismiss = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6) };
        AutomationProperties.SetName(dismiss, Strings.T("Dismiss"));
        dismiss.Click += (_, _) => Center.DismissFailure(track);
        return Row(track, null, retry, dismiss);
    }

    /// <summary>A pending or failed song: title and artist, a status line, and controls on the right.</summary>
    private static SongRow Row(Track track, ProgressBar? bar, params FrameworkElement[] right)
    {
        var grid = new Grid { Style = Style("OpenMusicCardGridStyle") };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = track.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis });
        var detail = new TextBlock { Style = Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        text.Children.Add(detail);
        grid.Children.Add(text);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var r in right) controls.Children.Add(r);
        Grid.SetColumn(controls, 1);
        grid.Children.Add(controls);
        return new SongRow(track, grid, detail, bar);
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
            Content = Strings.F("{0} songs ({1}) go from this PC. The songs stay on their services and in your playlists.", store.Count, DownloadCenter.FormatBytes(store.TotalBytes)),
            PrimaryButtonText = Strings.T("Remove All"),
            CloseButtonText = Strings.T("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        Center.RemoveAll();
    }
}
