using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>
/// History: the songs the listener heard, newest first, from every service (iOS HistoryTab), by day with the time each
/// was played; a recording heard on several services is one row a day. A song counts after 30 s (or half its length).
/// Double-click one to play the history from there; Remove from History (or Delete) takes songs out, Clear History all of
/// them (and, if wanted, every play in Stats), each with Undo.
/// </summary>
public sealed partial class HistoryPage : Page
{
    private readonly StackPanel _content = new() { Padding = new Thickness(36, 20, 36, 24) };
    private readonly TextBlock _summary = Secondary("");
    private readonly Button _clear = new();
    private readonly StackPanel _empty = new() { Spacing = 6, Margin = new Thickness(0, 24, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _days = new() { Spacing = 4 };
    /// <summary>What each row stands for: the songs of the same recording, by the shown one's id (History has each id once).</summary>
    private readonly Dictionary<string, List<string>> _heard = new(StringComparer.Ordinal);
    private readonly PlaybackContext _context = new(PlaybackContextKind.Playlist, Strings.Get("Tab_History", "History"), "history");

    public HistoryPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(Title(Strings.Get("Tab_History", "History")));
        titles.Children.Add(_summary);
        header.Children.Add(titles);
        _clear.Content = Strings.T("Clear History");
        _clear.VerticalAlignment = VerticalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_clear, "ClearHistory");
        _clear.Click += async (_, _) => await AskClearAsync();
        // win-n-data: Stats (and the Recap) open from here, as on the iPhone.
        var stats = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = "\uE9D2", FontSize = 14 }, new TextBlock { Text = Strings.T("Stats") } } },
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(stats, "HistoryStats");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stats, Strings.T("Stats"));
        stats.Click += (_, _) => ShellPage.Current.Navigate("stats");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { stats, _clear } };
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        _content.Children.Add(header);
        _empty.Children.Add(new TextBlock { Text = Strings.Get("History_EmptyTitle", "No History Yet"), Style = Style("SubtitleTextBlockStyle") });
        _empty.Children.Add(Secondary(Strings.Get("History_EmptyDetail", "Songs you play show up here, from every service.")));
        _content.Children.Add(_empty);
        _content.Children.Add(_days);
        Content = new ScrollViewer { Content = _content };
        Loaded += (_, _) =>
        {
            App.Services.Player.PropertyChanged += Player_PropertyChanged;
            App.Services.PlayLog.Changed += ShowClear;
            App.Services.PlayImports.Changed += ShowClear;
            ShowClear();
        };
        Unloaded += (_, _) =>
        {
            App.Services.Player.PropertyChanged -= Player_PropertyChanged;
            App.Services.PlayLog.Changed -= ShowClear;
            App.Services.PlayImports.Changed -= ShowClear;
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Draw();

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerController.RecentlyPlayed)) DispatcherQueue.TryEnqueue(Draw);
    }

    /// <summary>Clear is there for the list, and without one for plays that still count in Stats (the list was cleared
    /// before, or they came from another device).</summary>
    private void ShowClear()
    {
        var history = App.Services.Player.RecentlyPlayed.Count > 0;
        _clear.Content = history ? Strings.T("Clear History") : Strings.T("Clear Statistics");
        _clear.Visibility = history || !App.Services.PlayLog.IsEmpty || !App.Services.PlayImports.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Draw()
    {
        var played = App.Services.Player.RecentlyPlayed;
        _days.Children.Clear();
        _empty.Visibility = played.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowClear();
        var today = DateTimeOffset.Now.Date;
        var main = App.Services.MainService.Main;
        // The shown copy, and when the recording was heard last.
        _heard.Clear();
        var days = played.GroupBy(p => p.PlayedAt.ToLocalTime().Date).Select(day =>
        {
            var heard = day.ToList();
            var rows = OpenMusic.Core.Library.HeardOnce.Rows([.. heard.Select(p => p.Track)], main);
            foreach (var row in rows) _heard[heard[row.Shown].Track.Id] = [.. row.Places.Select(p => heard[p].Track.Id)];
            return (Date: day.Key, Rows: rows.Select(r => (heard[r.Shown].Track, heard[r.Places[0]].PlayedAt)).ToList());
        }).ToList();
        var todayCount = days.Where(d => d.Date == today).Sum(d => d.Rows.Count);
        _summary.Text = played.Count == 0 ? "" : $"{Songs(days.Sum(d => d.Rows.Count))} · {Strings.Format("History_Today", "{0} today", todayCount)}";
        _summary.Visibility = played.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        // One list per day; each plays the whole history from the row, as one list did.
        var all = days.SelectMany(d => d.Rows).Select(r => r.Track).ToList();
        var index = 0;
        foreach (var day in days)
        {
            var heading = Section(DayName(day.Date));
            heading.Margin = new Thickness(0, 20, 0, 4);
            _days.Children.Add(heading);
            var rows = new ObservableCollection<TrackRow>();
            foreach (var (track, at) in day.Rows)
            {
                var time = at.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
                var album = track.Album?.Title;
                rows.Add(new TrackRow(track, index++) { ShowArtist = true, Album = string.IsNullOrEmpty(album) ? time : $"{time} · {album}" });
            }
            var list = new TrackList
            {
                Embedded = true,
                MarksAnywhere = true,
                Context = _context,
                PlayFrom = row => (all, row.Index),
                RemoveRows = (Strings.T("Remove from History"), Remove),
            };
            list.Rows = rows;
            _days.Children.Add(list);
        }
    }

    /// <summary>"Today", "Yesterday", the weekday this week, else the date.</summary>
    private static string DayName(DateTime day)
    {
        var today = DateTime.Today;
        if (day == today) return Strings.T("Today");
        if (day == today.AddDays(-1)) return Strings.T("Yesterday");
        var culture = CultureInfo.CurrentCulture;
        return Controls.RecapText.Capital(day > today.AddDays(-7) ? day.ToString("dddd", culture) : day.ToString(day.Year == today.Year ? "M" : "D", culture));
    }

    private void Remove(IReadOnlyList<TrackRow> rows)
    {
        var player = App.Services.Player;
        var log = App.Services.PlayLog;
        var before = player.RecentlyPlayed.ToList();
        var ids = rows.SelectMany(r => _heard.TryGetValue(r.Track.Id, out var same) ? same : [r.Track.Id]).ToHashSet();
        player.RemoveFromHistory(ids);
        var plays = log.Forget(before.Where(p => ids.Contains(p.Track.Id)));
        App.Services.Undo.Register(Strings.T("Remove from History"), () =>
        {
            player.MergeHistory(before);
            log.Restore(plays);
        });
        var what = rows.Count == 1 ? rows[0].Title : Strings.F("{0} songs", rows.Count);
        ShellPage.Current.ShowNotice(Strings.F("Removed “{0}” from History", what), InfoBarSeverity.Informational, Strings.T("Undo"), () => ShellPage.Current.Undo());
    }

    private static async Task PutBackAsync(Task<IReadOnlyList<OpenMusic.Core.Library.ImportedHistory>> imported) => await App.Services.PlayImports.PutBackAsync(await imported);

    /// <summary>Clear History: the list only, or the statistics with it (iOS HistoryTab).</summary>
    private async Task AskClearAsync()
    {
        if (App.Services.Player.RecentlyPlayed.Count == 0)
        {
            if (await Dialogs.ShowAsync(ClearStatisticsDialog()) == ContentDialogResult.Primary) Clear(statistics: true);
            return;
        }
        var answer = await Dialogs.ShowAsync(ClearDialog());
        if (answer != ContentDialogResult.None) Clear(statistics: answer == ContentDialogResult.Secondary);
    }

    private static ContentDialog ClearDialog() => new()
    {
        Title = Strings.T("Clear your listening history?"),
        Content = new TextBlock
        {
            Text = Strings.T("History Only: Stats and Recap stay as they are. History and Statistics: every play counted so far is removed too, also on the devices that share a hub with this one. Your playlists, likes and downloads stay."),
            TextWrapping = TextWrapping.Wrap,
        },
        PrimaryButtonText = Strings.T("History Only"),
        SecondaryButtonText = Strings.T("History and Statistics"),
        CloseButtonText = Strings.Get("Cancel", "Cancel"),
        DefaultButton = ContentDialogButton.Close,
    };

    private static ContentDialog ClearStatisticsDialog() => new()
    {
        Title = Strings.T("Clear your statistics?"),
        Content = new TextBlock
        {
            Text = Strings.T("Every play counted so far is removed, also on the devices that share a hub with this one. Your playlists, likes and downloads stay."),
            TextWrapping = TextWrapping.Wrap,
        },
        PrimaryButtonText = Strings.T("Clear Statistics"),
        CloseButtonText = Strings.Get("Cancel", "Cancel"),
        DefaultButton = ContentDialogButton.Close,
    };

    private void Clear(bool statistics)
    {
        var player = App.Services.Player;
        var log = App.Services.PlayLog;
        var before = player.RecentlyPlayed.ToList();
        var plays = log.Plays.ToList();
        player.ClearHistory();
        // Imported listening histories are statistics too.
        var imports = App.Services.PlayImports;
        var imported = statistics && !imports.IsEmpty ? imports.AllAsync() : null;
        if (statistics) log.ForgetAll();
        if (imported is not null) _ = imports.ClearAsync();
        App.Services.Undo.Register(before.Count > 0 ? Strings.T("Clear History") : Strings.T("Clear Statistics"), () =>
        {
            player.MergeHistory(before);
            if (statistics) log.Restore(plays);
            if (imported is not null) _ = PutBackAsync(imported);
        });
        ShellPage.Current.ShowNotice(before.Count > 0 ? Strings.T("Cleared History") : Strings.T("Cleared Statistics"), InfoBarSeverity.Informational, Strings.T("Undo"), () => ShellPage.Current.Undo());
    }
}
