using System.ComponentModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using static OpenMusic.App.Services.Strings;
using Format = OpenMusic.App.ViewModels.Format;

namespace OpenMusic.App.Controls;

// The songs inside a long set (iOS TracklistViews.swift): which one plays, marks on the progress bars, and a list to
// jump, search and add from. Only for what plays on this PC itself.

/// <summary>Under the song's title in Now Playing and full screen: the song inside the set that plays, the one before and
/// after it, and a click for all of them. Nothing for anything else.</summary>
internal sealed partial class TracklistRow : Grid
{
    private readonly TextBlock _song = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _place = new() { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _next;
    private readonly Button _all;
    private Tracklist? _list;
    private string? _listOf;
    private int _shown = -1;

    /// <param name="prefix">In front of the AutomationIds.</param>
    public TracklistRow(string prefix)
    {
        Visibility = Visibility.Collapsed;
        MinHeight = 46;
        Padding = new Thickness(4, 3, 4, 3);
        CornerRadius = new CornerRadius(8);
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var player = App.Services.Player;
        var previous = Step("", T("Previous Song in the Set"), prefix + "TracklistPrevious", () =>
        {
            if (_list is { } list) player.Seek(list.Previous(player.CurrentTime));
        });
        _next = Step("", T("Next Song in the Set"), prefix + "TracklistNext", () =>
        {
            if (_list?.Next(player.CurrentTime) is { } next) player.Seek(next);
        });
        _all = new Button
        {
            Style = Ui.Style("BarIconButtonStyle"),
            // The style is for icons: its font has no letters.
            FontFamily = new FontFamily("XamlAutoFontFamily"),
            FontSize = 14,
            Width = double.NaN,
            Height = double.NaN,
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Children = { _song, _place } },
        };
        AutomationProperties.SetAutomationId(_all, prefix + "Tracklist");
        ToolTipService.SetToolTip(_all, T("Tracklist"));
        _all.Click += (_, _) => TracklistFlyout.Show(_all);
        SetColumn(_all, 1);
        SetColumn(_next, 2);
        Children.Add(previous);
        Children.Add(_all);
        Children.Add(_next);
        Loaded += (_, _) =>
        {
            App.Services.PlayerViewModel.PropertyChanged += Player_PropertyChanged;
            TracklistStore.Shared.Changed += Store_Changed;
            Update();
        };
        Unloaded += (_, _) =>
        {
            App.Services.PlayerViewModel.PropertyChanged -= Player_PropertyChanged;
            TracklistStore.Shared.Changed -= Store_Changed;
        };
    }

    /// <summary>Came or went: the cover above makes room.</summary>
    public event Action? Toggled;

    public bool IsShown => Visibility == Visibility.Visible;

    private static Button Step(string glyph, string label, string id, Action run)
    {
        var button = new Button { Content = glyph, Style = Ui.Style("BarIconButtonStyle"), FontSize = 13, Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => run();
        return button;
    }

    private void Store_Changed(string id) => DispatcherQueue.TryEnqueue(() =>
    {
        _listOf = null;
        Update();
    });

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.HasTrack)) Update();
    }

    /// <summary>With every step of the player's time: cheap while the same song of the set goes on.</summary>
    private void Update()
    {
        var player = App.Services.Player;
        var id = player.Current?.Id;
        if (id != _listOf)
        {
            _listOf = id;
            _list = id is null ? null : TracklistStore.Shared.For(id);
            _shown = -1;
            var shows = _list is null ? Visibility.Collapsed : Visibility.Visible;
            if (shows != Visibility)
            {
                Visibility = shows;
                Toggled?.Invoke();
            }
        }
        if (_list is not { } list) return;
        var index = list.Index(player.CurrentTime) ?? 0;
        if (index == _shown) return;
        _shown = index;
        _song.Text = list.Entries[index].Text;
        _place.Text = F("{0} of {1} in the Set", index + 1, list.Entries.Count);
        _next.IsEnabled = index + 1 < list.Entries.Count;
        AutomationProperties.SetName(_all, $"{T("Tracklist")}: {_song.Text}, {_place.Text}");
    }
}

/// <summary>Where each song of a set starts, on a progress slider. Like <see cref="FlowMarkerOverlay"/> it lies in the
/// slider's cell and lets every pointer through.</summary>
internal sealed class TracklistMarks
{
    // WinUI's horizontal slider: the thumb's center runs from half its width to the width less that.
    private const double ThumbWidth = 18;
    /// <summary>Closer together they would make a solid bar.</summary>
    private const double MinGap = 4;
    private readonly Slider _slider;
    private readonly Canvas _canvas = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private (string? Id, double Width, double Length) _drawn;

    public static void Attach(Slider slider) => _ = new TracklistMarks(slider);

    private TracklistMarks(Slider slider)
    {
        _slider = slider;
        AutomationProperties.SetAccessibilityView(_canvas, AccessibilityView.Raw);
        // At once where there is a place already: moved while it loads, the slider would be unloaded after it.
        Place();
        slider.SizeChanged += (_, _) => Update();
        slider.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Primitives.RangeBase.MaximumProperty, (_, _) => Update());
        slider.Loaded += (_, _) =>
        {
            Place();
            App.Services.PlayerViewModel.PropertyChanged -= Player_PropertyChanged;
            App.Services.PlayerViewModel.PropertyChanged += Player_PropertyChanged;
            TracklistStore.Shared.Changed -= Store_Changed;
            TracklistStore.Shared.Changed += Store_Changed;
            Update();
        };
        slider.Unloaded += (_, _) =>
        {
            // Late news of a move: it is back already.
            if (slider.IsLoaded) return;
            App.Services.PlayerViewModel.PropertyChanged -= Player_PropertyChanged;
            TracklistStore.Shared.Changed -= Store_Changed;
        };
    }

    private void Player_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerViewModel.Title) or nameof(PlayerViewModel.HasTrack)) Update();
    }

    private void Store_Changed(string id) => _slider.DispatcherQueue.TryEnqueue(() =>
    {
        _drawn = default;
        Update();
    });

    private void Place()
    {
        if (_canvas.Parent is not null || _slider.Parent is not Panel parent) return;
        if (parent is Grid grid)
        {
            Grid.SetColumn(_canvas, Grid.GetColumn(_slider));
            Grid.SetRow(_canvas, Grid.GetRow(_slider));
            _canvas.Margin = _slider.Margin;
            grid.Children.Insert(grid.Children.IndexOf(_slider) + 1, _canvas);
            return;
        }
        var index = parent.Children.IndexOf(_slider);
        parent.Children.RemoveAt(index);
        var cell = new Grid { Margin = _slider.Margin };
        _slider.Margin = new Thickness(0);
        cell.Children.Add(_slider);
        cell.Children.Add(_canvas);
        parent.Children.Insert(index, cell);
    }

    private void Update()
    {
        var now = (App.Services.Player.Current?.Id, _slider.ActualWidth, _slider.Maximum);
        if (now == _drawn) return;
        _drawn = now;
        _canvas.Children.Clear();
        _canvas.Visibility = Visibility.Collapsed;
        if (now.Id is null || now.ActualWidth < ThumbWidth * 2 || now.Maximum <= 0 || TracklistStore.Shared.For(now.Id) is not { } list) return;
        var last = double.NegativeInfinity;
        var fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF));
        foreach (var entry in list.Entries)
        {
            var share = entry.Start / now.Maximum;
            var x = ThumbWidth / 2 + share * (now.ActualWidth - ThumbWidth);
            if (share is <= 0.001 or >= 0.999 || x - last < MinGap) continue;
            last = x;
            var tick = new Rectangle { Width = 1.5, Height = 9, RadiusX = 0.75, RadiusY = 0.75, Fill = fill };
            Canvas.SetLeft(tick, x - 0.75);
            Canvas.SetTop(tick, _slider.ActualHeight / 2 - 4.5);
            _canvas.Children.Add(tick);
        }
        _canvas.Visibility = Visibility.Visible;
    }
}

/// <summary>All songs of the set: a click plays from there, the field finds one, the plus looks for it on the service to
/// add it to a playlist or play it later.</summary>
internal static class TracklistFlyout
{
    private const double Width = 400;

    public static void Show(FrameworkElement at)
    {
        var player = App.Services.Player;
        if (player.Current is not { } set || TracklistStore.Shared.For(set.Id) is not { } list) return;
        var pages = new Grid { Width = Width };
        var flyout = new Flyout { Content = pages, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top };
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, Width + 40));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 620.0));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollModeProperty, ScrollMode.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        flyout.FlyoutPresenterStyle = style;

        var title = new TextBlock { Text = T("Tracklist"), Style = Ui.Style("SubtitleTextBlockStyle") };
        var query = new AutoSuggestBox { PlaceholderText = T("Search the Tracklist"), QueryIcon = new SymbolIcon(Symbol.Find) };
        AutomationProperties.SetAutomationId(query, "TracklistSearch");
        AutomationProperties.SetName(query, T("Search the Tracklist"));
        var rows = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, MaxHeight = 430, Margin = new Thickness(-8, 0, -8, 0) };
        AutomationProperties.SetAutomationId(rows, "TracklistSongs");
        AutomationProperties.SetName(rows, T("Tracklist"));
        var none = new TextBlock { Text = T("No results"), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), Visibility = Visibility.Collapsed };
        var main = new StackPanel { Spacing = 10, Children = { title, query, rows, none } };
        pages.Children.Add(main);

        void Fill()
        {
            var words = YourMusicResults.Words(query.Text);
            var now = list.Index(player.CurrentTime);
            rows.Items.Clear();
            for (var i = 0; i < list.Entries.Count; i++)
                if (words.Count == 0 || YourMusicResults.Matches(words, list.Entries[i].Text))
                    rows.Items.Add(Row(list.Entries[i], i + 1, i == now, entry => ShowMatches(pages, main, entry)));
            none.Visibility = rows.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        query.TextChanged += (_, _) => Fill();
        rows.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is not FrameworkElement { Tag: TracklistEntry entry } || player.Current?.Id != set.Id) return;
            player.Seek(entry.Start);
            if (!player.IsPlaying) player.Resume();
            Fill();
        };
        Fill();
        rows.Loaded += (_, _) =>
        {
            // The song that plays in the middle of the list.
            if (list.Index(player.CurrentTime) is not (> 3 and var now)) return;
            rows.UpdateLayout();
            Scroller(rows)?.ChangeView(null, (now - 3) * 48, null, disableAnimation: true);
        };
        flyout.ShowAt(at);
    }

    private static ScrollViewer? Scroller(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as ScrollViewer ?? Scroller(child)) is { } found) return found;
        }
        return null;
    }

    private static Grid Row(TracklistEntry entry, int number, bool playing, Action<TracklistEntry> find)
    {
        var secondary = Ui.Style("OpenMusicSecondaryCaptionStyle");
        FrameworkElement mark = playing
            ? new FontIcon { Glyph = "", FontSize = 14 }
            : new TextBlock { Text = number.ToString(System.Globalization.CultureInfo.CurrentCulture), Style = secondary, HorizontalAlignment = HorizontalAlignment.Center };
        mark.VerticalAlignment = VerticalAlignment.Center;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = entry.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = playing ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal });
        if (entry.Artist is { } artist) text.Children.Add(new TextBlock { Text = artist, Style = secondary, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        var time = new TextBlock { Text = Format.Time(entry.Start), Style = secondary, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(time, 2);
        var row = new Grid { Tag = entry, ColumnSpacing = 10, MinHeight = 48, HorizontalAlignment = HorizontalAlignment.Stretch, Children = { mark, text, time } };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        if (entry.SearchText is not null)
        {
            var add = new Button { Content = "", Style = Ui.Style("BarIconButtonStyle"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var label = F("Find “{0}” as a song", entry.Title);
            AutomationProperties.SetName(add, label);
            AutomationProperties.SetAutomationId(add, $"TracklistAdd{number}");
            ToolTipService.SetToolTip(add, T("Add to a Playlist"));
            add.Click += (_, _) => find(entry);
            Grid.SetColumn(add, 3);
            row.Children.Add(add);
        }
        AutomationProperties.SetName(row, string.Join(", ", new[] { number.ToString(System.Globalization.CultureInfo.CurrentCulture), entry.Title, entry.Artist, time.Text, playing ? T("Playing") : null }.Where(s => s is not null)));
        AutomationProperties.SetHelpText(row, T("Plays the set from here"));
        return row;
    }

    /// <summary>The songs a service has for this name; searched only now. A click opens the song's menu: add it to a
    /// playlist, play it next.</summary>
    private static void ShowMatches(Grid pages, FrameworkElement main, TracklistEntry entry)
    {
        var body = new StackPanel { Spacing = 10 };
        var back = new Button { Content = "", Style = Ui.Style("BarIconButtonStyle") };
        AutomationProperties.SetName(back, T("Back"));
        AutomationProperties.SetAutomationId(back, "TracklistBack");
        back.Click += (_, _) =>
        {
            pages.Children.Remove(body);
            main.Visibility = Visibility.Visible;
        };
        var title = new TextBlock { Text = entry.Title, Style = Ui.Style("SubtitleTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(title, 1);
        var head = new Grid { ColumnSpacing = 8, Children = { back, title } };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var hint = new TextBlock { Text = T("The tracklist only has names. Pick the right song to add it to a playlist."), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        var state = new StackPanel { Spacing = 8 };
        body.Children.Add(head);
        body.Children.Add(hint);
        body.Children.Add(state);
        main.Visibility = Visibility.Collapsed;
        pages.Children.Add(body);
        back.Loaded += (_, _) => back.Focus(FocusState.Programmatic);

        async Task Load()
        {
            state.Children.Clear();
            state.Children.Add(new ProgressBar { IsIndeterminate = true });
            try
            {
                var service = App.Services.ProviderFor(Pages.SearchPage.LastService ?? App.Services.Provider.Id);
                var found = (await service.SearchAsync(entry.SearchText ?? entry.Text, SearchScope.Songs)).Tracks;
                state.Children.Clear();
                if (found.Count == 0)
                {
                    state.Children.Add(new TextBlock { Text = T("This song wasn't found."), TextWrapping = TextWrapping.Wrap });
                    return;
                }
                var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, MaxHeight = 430, Margin = new Thickness(-8, 0, -8, 0) };
                AutomationProperties.SetAutomationId(list, "TracklistMatches");
                AutomationProperties.SetName(list, T("Songs That Match"));
                foreach (var track in found.Take(12)) list.Items.Add(Match(track));
                list.ItemClick += (_, e) =>
                {
                    if (e.ClickedItem is FrameworkElement { Tag: Track track } row) MediaMenus.ForTrack(track).ShowAt(row);
                };
                state.Children.Add(list);
            }
            catch (Exception e)
            {
                Log.Info($"tracklist: search failed ({e.GetType().Name}: {e.Message})");
                var again = new Button { Content = T("Try Again") };
                again.Click += (_, _) => _ = Load();
                state.Children.Clear();
                state.Children.Add(new TextBlock { Text = e.Message, TextWrapping = TextWrapping.Wrap });
                state.Children.Add(again);
            }
        }
        _ = Load();
    }

    private static Grid Match(Track track)
    {
        var secondary = Ui.Style("OpenMusicSecondaryCaptionStyle");
        var art = new ArtworkView { Width = 40, Height = 40, Pixels = 80, Source = track.Artwork?.Url(120), CornerRadius = new CornerRadius(4) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = track.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = track.ArtistLine, Style = secondary, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        var length = new TextBlock { Text = track.Duration is { } d ? Format.Time(d) : "", Style = secondary, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(length, 2);
        var row = new Grid { Tag = track, ColumnSpacing = 10, Padding = new Thickness(0, 5, 0, 5), HorizontalAlignment = HorizontalAlignment.Stretch, Children = { art, text, length } };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ContextFlyout = MediaMenus.ForTrack(track);
        AutomationProperties.SetName(row, $"{track.DisplayTitle}, {track.ArtistLine}, {length.Text}");
        return row;
    }
}
