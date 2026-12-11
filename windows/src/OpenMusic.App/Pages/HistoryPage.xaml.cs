using System.Collections.ObjectModel;
using System.ComponentModel;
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
/// History: the songs the listener heard, newest first, from every service (iOS HistoryTab). A song counts after 30 s
/// (or half its length). Click one to play the history from there.
/// </summary>
public sealed partial class HistoryPage : Page
{
    private readonly TrackList _list = new();
    private readonly TextBlock _summary = Secondary("");
    private readonly StackPanel _empty = new() { Spacing = 6, Margin = new Thickness(8, 24, 8, 0), Visibility = Visibility.Collapsed };

    public HistoryPage()
    {
        InitializeComponent();
        var header = new StackPanel { Padding = new Thickness(8, 20, 8, 12) };
        header.Children.Add(Title(Strings.Get("Tab_History", "History")));
        header.Children.Add(_summary);
        _empty.Children.Add(new TextBlock { Text = Strings.Get("History_EmptyTitle", "No History Yet"), Style = Style("SubtitleTextBlockStyle") });
        _empty.Children.Add(Secondary(Strings.Get("History_EmptyDetail", "Songs you play show up here, from every service.")));
        header.Children.Add(_empty);
        _list.Header = header;
        _list.Padding = new Thickness(28, 0, 28, 24);
        _list.Context = new PlaybackContext(PlaybackContextKind.Playlist, Strings.Get("Tab_History", "History"), "history");
        Content = _list;
        Loaded += (_, _) => App.Services.Player.PropertyChanged += Player_PropertyChanged;
        Unloaded += (_, _) => App.Services.Player.PropertyChanged -= Player_PropertyChanged;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Draw();

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerController.RecentlyPlayed)) DispatcherQueue.TryEnqueue(Draw);
    }

    private void Draw()
    {
        var played = App.Services.Player.RecentlyPlayed;
        var rows = new ObservableCollection<TrackRow>(played.Select((p, i) => new TrackRow(p.Track, i) { ShowArtist = true }));
        _list.Rows = rows;
        _empty.Visibility = played.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var today = DateTimeOffset.Now.Date;
        var todayCount = played.Count(p => p.PlayedAt.ToLocalTime().Date == today);
        _summary.Text = played.Count == 0 ? "" : $"{Songs(played.Count)} · {Strings.Format("History_Today", "{0} today", todayCount)}";
        _summary.Visibility = played.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
