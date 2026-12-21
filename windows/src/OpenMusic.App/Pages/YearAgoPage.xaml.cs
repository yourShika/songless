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
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>A Year Ago Today: what was played on this day a year ago (or the days around it), most played first (iOS
/// <c>YearAgoPage</c>).</summary>
public sealed partial class YearAgoPage : Page
{
    private readonly StackPanel _rows = new() { Spacing = 4, Margin = new Thickness(0, 16, 0, 0) };
    private readonly TextBlock _line;

    public YearAgoPage()
    {
        InitializeComponent();
        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(Title(T("A Year Ago Today")));
        _line = Secondary("");
        titles.Children.Add(_line);
        header.Children.Add(titles);
        var play = YourMixPage.Act(MediaMenus.PlayGlyph, T("Play"), "YearAgoPlay", () => Play(Day(), 0), accent: true);
        play.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(play, 1);
        header.Children.Add(play);
        Content = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(36, 20, 36, 24), Children = { header, _rows } } };
        AutomationProperties.SetAutomationId(_rows, "YearAgoPage");
    }

    internal static YearAgo.Result? Day() => YearAgo.Songs(App.Services.PlayLog.Plays, DateTimeOffset.Now);

    /// <summary>"16 December 2025" or "Around 16 December 2025".</summary>
    internal static string Line(YearAgo.Result day, bool shortDate = false)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        // Home's card is narrow: the date alone ("20. Dezember 2025"), which was always cut off there; the page says
        // "around" and the weekday.
        if (shortDate) return day.Day.ToString(System.Text.RegularExpressions.Regex.Replace(culture.DateTimeFormat.LongDatePattern, @"dddd,?\s*|,?\s*dddd", "").Trim(), culture);
        var date = day.Day.ToString("D", culture);
        return day.Around ? F("Around {0}", date) : date;
    }

    internal static void Play(YearAgo.Result? day, int index)
    {
        if (day is { Songs.Count: > 0 } && index < day.Songs.Count)
            App.Services.Player.Play(day.Songs, startAt: index, context: new PlaybackContext(PlaybackContextKind.Other, T("A Year Ago Today"), "yearAgo"));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var day = Day();
        _rows.Children.Clear();
        _line.Text = day is null ? "" : Line(day);
        if (day is null) return;
        for (var i = 0; i < day.Songs.Count; i++) _rows.Children.Add(Row(day, i));
    }

    private static Button Row(YearAgo.Result day, int index)
    {
        var song = day.Songs[index];
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var cover = new Grid { Width = 48, Height = 48, CornerRadius = new CornerRadius(4) };
        cover.Children.Add(new ArtworkView { Source = song.Artwork?.Url(120), Pixels = 48 });
        grid.Children.Add(cover);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = song.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        if (TrackList.ServiceMark(song.Provider) is UIElement mark) line.Children.Add(mark);
        line.Children.Add(new TextBlock { Text = song.ArtistLine, Style = Style("CardSubtitleTextStyle") });
        text.Children.Add(line);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var row = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(8, 4, 8, 4),
        };
        AutomationProperties.SetName(row, F("Play {0}", song.DisplayTitle));
        row.Click += (_, _) => Play(day, index);
        row.ContextFlyout = MediaMenus.ForTrack(song);
        return row;
    }
}
