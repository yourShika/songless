using System.Globalization;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;
using Color = Windows.UI.Color;

namespace OpenMusic.App.Pages;

/// <summary>
/// History › Stats (iOS StatsPage.swift): what was played, from every service and every device that shares the play log
/// through the hub, for a week, a month, this year or all time: minutes, songs, artists and the longest streak counting
/// up, minutes per service, top artists and songs, and when you listen. The yearly Recap sits on top once a year has
/// at least 10 plays.
/// </summary>
public sealed partial class StatsPage : Page
{
    private readonly StackPanel _content = new() { Padding = new Thickness(36, 20, 36, 32), MaxWidth = 1180, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _recaps = new() { Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
    private readonly SelectorBar _periods = new() { Margin = new Thickness(-12, 18, 0, 4) };
    private readonly StackPanel _body = new();
    private StatsPeriod _period = StatsPeriod.Month;
    private bool _redrawQueued;
    private double _width;

    public StatsPage()
    {
        InitializeComponent();
        Strings.Localize(this);
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(Title(Strings.T("Stats")));
        titles.Children.Add(Secondary(Strings.T("Songs you play are counted here, from every service and your other devices.")));
        header.Children.Add(titles);
        var history = new Button { Content = Strings.T("History"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(history, "StatsHistory");
        history.Click += (_, _) => ShellPage.Current.Navigate("history");
        Grid.SetColumn(history, 1);
        header.Children.Add(history);
        _content.Children.Add(header);
        _content.Children.Add(_recaps);
        foreach (var (period, title) in new[] { (StatsPeriod.Week, "Week"), (StatsPeriod.Month, "Month"), (StatsPeriod.Year, "Year"), (StatsPeriod.AllTime, "All Time") })
        {
            var item = new SelectorBarItem { Text = Strings.T(title), Tag = period, IsSelected = period == _period };
            AutomationProperties.SetAutomationId(item, "StatsPeriod-" + period);
            _periods.Items.Add(item);
        }
        AutomationProperties.SetName(_periods, Strings.T("Period"));
        _periods.SelectionChanged += (_, _) =>
        {
            if (_periods.SelectedItem?.Tag is StatsPeriod p && p != _period)
            {
                _period = p;
                DrawBody();
            }
        };
        _content.Children.Add(_periods);
        _content.Children.Add(_body);
        Content = new ScrollViewer { Content = _content };
        SizeChanged += (_, e) =>
        {
            // Two columns from 900 px; a change across that redraws.
            var wide = e.NewSize.Width >= 900;
            var was = _width >= 900;
            _width = e.NewSize.Width;
            if (wide != was && e.PreviousSize.Width > 0) DrawBody();
        };
        Loaded += (_, _) => App.Services.PlayLog.Changed += QueueRedraw;
        Unloaded += (_, _) => App.Services.PlayLog.Changed -= QueueRedraw;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is string p && Enum.TryParse<StatsPeriod>(p, true, out var period))
        {
            _period = period;
            foreach (var item in _periods.Items) item.IsSelected = item.Tag is StatsPeriod t && t == period;
        }
        Draw();
    }

    /// <summary>Plays arriving (here or from the hub) redraw once, a moment later.</summary>
    private void QueueRedraw()
    {
        if (_redrawQueued) return;
        _redrawQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _redrawQueued = false;
            Draw();
        });
    }

    private void Draw()
    {
        DrawRecaps();
        DrawBody();
    }

    private void DrawRecaps()
    {
        _recaps.Children.Clear();
        var years = ListeningStats.RecapYears(App.Services.PlayLog.Plays);
        if (years.Count == 0) return;
        _recaps.Children.Add(RecapBanner(years[0]));
        if (years.Count == 1) return;
        var older = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var year in years.Skip(1))
        {
            var y = year;
            var button = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = Strings.F("Recap {0}", y.ToString(CultureInfo.InvariantCulture)) } },
                },
            };
            AutomationProperties.SetAutomationId(button, $"Recap-{y}");
            button.Click += (_, _) => ShellPage.Current.ShowRecap(y);
            older.Children.Add(button);
        }
        _recaps.Children.Add(older);
    }

    /// <summary>The Recap's card on top (iOS RecapBanner): the year on its drifting colors, opening the Recap.</summary>
    private static Button RecapBanner(int year)
    {
        var grid = new Grid { Height = 190, CornerRadius = new CornerRadius(18) };
        grid.Children.Add(new RecapBackdrop());
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(24, 0, 24, 20), Spacing = 2 };
        text.Children.Add(new TextBlock { Text = Strings.T("YOUR RECAP"), FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Black, CharacterSpacing = 200, Opacity = 0.85, Foreground = RecapBackdrop.White });
        text.Children.Add(new TextBlock { Text = year.ToString(CultureInfo.InvariantCulture), FontSize = 60, FontWeight = Microsoft.UI.Text.FontWeights.Black, Foreground = RecapBackdrop.White, LineHeight = 64 });
        text.Children.Add(new TextBlock { Text = Strings.T("Your year in music, from every service"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = 0.9, Foreground = RecapBackdrop.White });
        grid.Children.Add(text);
        var play = new Border
        {
            Width = 52, Height = 52, CornerRadius = new CornerRadius(26), Background = RecapBackdrop.White,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 22, 22),
            Child = new FontIcon { Glyph = "", FontSize = 20, Foreground = new SolidColorBrush(RecapBackdrop.Palettes[0][0]) },
        };
        grid.Children.Add(play);
        var button = new Button
        {
            Content = grid, Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        AutomationProperties.SetName(button, Strings.F("Recap {0}", year.ToString(CultureInfo.InvariantCulture)));
        AutomationProperties.SetAutomationId(button, "RecapBanner");
        button.Click += (_, _) => ShellPage.Current.ShowRecap(year);
        return Motion.Rise(button, 0.05);
    }

    private void DrawBody()
    {
        _body.Children.Clear();
        var log = App.Services.PlayLog.Plays;
        var stats = ListeningStats.For(_period, log, DateTimeOffset.Now);
        if (stats.IsEmpty)
        {
            var empty = new StackPanel { Spacing = 6, Margin = new Thickness(0, 32, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            empty.Children.Add(new FontIcon { Glyph = "", FontSize = 40, Margin = new Thickness(0, 0, 0, 8), Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
            empty.Children.Add(new TextBlock { Text = Strings.T("Nothing Played Yet"), Style = Style("SubtitleTextBlockStyle"), HorizontalAlignment = HorizontalAlignment.Center });
            empty.Children.Add(new TextBlock { Text = Strings.T("Songs you play from now on are counted here, from every service."), Style = Style("SecondaryBodyTextStyle"), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            _body.Children.Add(empty);
            return;
        }
        var accent = Accent();
        var tiles = new WrapGrid { ItemWidth = 250, Spacing = 12, Stretch = true, Margin = new Thickness(0, 12, 0, 0) };
        tiles.Children.Add(Tile(stats.Minutes, Strings.T("Minutes"), "", accent, 0));
        tiles.Children.Add(Tile(stats.Songs, Strings.T("Songs"), "", Color.FromArgb(255, 0xFF, 0x2D, 0x55), 0.06));
        tiles.Children.Add(Tile(stats.Artists, Strings.T("Artists"), "", Color.FromArgb(255, 0xFF, 0x95, 0x00), 0.12));
        tiles.Children.Add(Tile(stats.Streak, Strings.T("Days in a Row"), "", Color.FromArgb(255, 0xFF, 0x3B, 0x30), 0.18));
        _body.Children.Add(tiles);

        var services = Box(Strings.T("Services"), StatsParts.ServiceBars(stats.Services, delay: 0.2));
        var hours = new StackPanel { Spacing = 10 };
        hours.Children.Add(StatsParts.HourChart(stats.Hours, accent, 130, delay: 0.2));
        hours.Children.Add(Secondary(StatsParts.KindSentence(ListeningStats.Kind(stats.Hours))));
        var when = Box(Strings.T("When You Listen"), hours);
        _body.Children.Add(Columns(services, when));
        _body.Children.Add(Columns(Box(Strings.T("Top Artists"), TopArtists(stats)), Box(Strings.T("Top Songs"), TopSongs(stats))));
    }

    /// <summary>The Songless sea green: deep on light, bright on dark.</summary>
    private Color Accent() => (Color)Application.Current.Resources[ActualTheme == ElementTheme.Light ? "SonglessSeaDeepColor" : "SonglessSeaColor"];

    private static Border Tile(int value, string label, string glyph, Color color, double delay)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18, Foreground = new SolidColorBrush(color), HorizontalAlignment = HorizontalAlignment.Left });
        stack.Children.Add(Motion.CountUp(new TextBlock { FontSize = 32, FontWeight = Microsoft.UI.Text.FontWeights.Bold }, value, 1.4, delay + 0.1));
        stack.Children.Add(new TextBlock { Text = label, Style = Style("SecondaryBodyTextStyle") });
        var tile = new Border
        {
            Child = stack, Padding = new Thickness(16, 14, 16, 14), CornerRadius = new CornerRadius(12),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetName(tile, $"{value.ToString("N0", CultureInfo.CurrentCulture)} {label}");
        return Motion.Rise(tile, delay);
    }

    private static StackPanel Box(string title, UIElement content)
    {
        var panel = new StackPanel { Spacing = 0 };
        panel.Children.Add(Section(title));
        var card = new Border
        {
            Child = content, Padding = new Thickness(18), CornerRadius = new CornerRadius(12),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], BorderThickness = new Thickness(1),
        };
        panel.Children.Add(card);
        return panel;
    }

    /// <summary>Side by side when the page is wide, else one under the other.</summary>
    private FrameworkElement Columns(FrameworkElement left, FrameworkElement right)
    {
        if (_width > 0 && _width < 900)
        {
            var stack = new StackPanel();
            stack.Children.Add(left);
            stack.Children.Add(right);
            return stack;
        }
        var grid = new Grid { ColumnSpacing = 20 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private static StackPanel TopArtists(ListeningStats stats)
    {
        var list = new StackPanel { Spacing = 10 };
        var i = 0;
        foreach (var artist in stats.TopArtists.Take(5))
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(Rank(++i));
            var art = new ArtworkView { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Source = artist.Artwork?.Url(88), Pixels = 88 };
            Grid.SetColumn(art, 1);
            row.Children.Add(art);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = artist.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = Strings.F("{0} plays · {1} min", artist.Plays, artist.Minutes), Style = Style("CardSubtitleTextStyle") });
            Grid.SetColumn(text, 2);
            row.Children.Add(text);
            AutomationProperties.SetName(row, $"{i}. {artist.Name}, {Strings.F("{0} plays · {1} min", artist.Plays, artist.Minutes)}");
            list.Children.Add(Motion.Rise(row, 0.15 + i * 0.05));
        }
        return list;
    }

    private static StackPanel TopSongs(ListeningStats stats)
    {
        var list = new StackPanel { Spacing = 2 };
        var songs = stats.TopSongs.Take(10).Select(s => s.Track).ToList();
        var context = StatsParts.Context(Strings.T("Top Songs"), "stats");
        for (var i = 0; i < songs.Count; i++)
        {
            var index = i;
            var song = stats.TopSongs[i];
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Rank(i + 1));
            var art = new ArtworkView { Width = 40, Height = 40, CornerRadius = new CornerRadius(6), Source = song.Track.Artwork?.Url(80), Pixels = 80 };
            Grid.SetColumn(art, 1);
            row.Children.Add(art);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = song.Track.DisplayTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = song.Track.ArtistLine, Style = Style("CardSubtitleTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 2);
            row.Children.Add(text);
            var count = new TextBlock { Text = $"{song.Plays}×", Style = Style("SecondaryBodyTextStyle"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(count, 3);
            row.Children.Add(count);
            var button = new Button
            {
                Content = row, Padding = new Thickness(6, 4, 10, 4), BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            AutomationProperties.SetName(button, $"{i + 1}. {song.Track.DisplayTitle}, {song.Track.ArtistLine}, {song.Plays}×");
            button.Click += (_, _) => App.Services.Player.Play(songs, startAt: index, context: context);
            button.ContextFlyout = MediaMenus.ForTrack(song.Track, () => (songs, index, context));
            list.Children.Add(Motion.Rise(button, 0.15 + i * 0.04));
        }
        return list;
    }

    private static TextBlock Rank(int rank) => new()
    {
        Text = rank.ToString(CultureInfo.CurrentCulture), FontWeight = Microsoft.UI.Text.FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
    };
}
