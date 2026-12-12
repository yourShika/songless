using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Suggestions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Finds: the songs Songless suggested and the listener heard to the end. Keep puts one among the liked songs or in
/// a playlist, Not for Me takes it off the list; both with Undo (iOS <c>FindsPage</c>).</summary>
public sealed partial class FindsPage : Page
{
    private const int AtOnce = 50;

    private readonly StackPanel _rows = new() { Spacing = 4, Margin = new Thickness(0, 16, 0, 0) };
    private readonly Button _play;
    private int _count = AtOnce;

    private static SuggestionCenter Suggestions => App.Services.Suggestions;
    private static PlaybackContext Context => new(PlaybackContextKind.Other, T("Finds"), "finds");

    public FindsPage()
    {
        InitializeComponent();
        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(Title(T("Finds")));
        titles.Children.Add(Secondary(T("Songs from radio, Shuffle & Discover and Your Mix that you heard to the end. Keep the ones you like.")));
        header.Children.Add(titles);
        _play = YourMixPage.Act(MediaMenus.PlayGlyph, T("Play"), "FindsPlay", () => Play(0), accent: true);
        _play.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_play, 1);
        header.Children.Add(_play);
        Content = new ScrollViewer { Content = new StackPanel { Padding = new Thickness(36, 20, 36, 24), Children = { header, _rows } } };
        AutomationProperties.SetAutomationId(_rows, "FindsPage");
        Loaded += (_, _) => Suggestions.FindsChanged += Draw;
        Unloaded += (_, _) => Suggestions.FindsChanged -= Draw;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Draw();

    private static void Play(int index)
    {
        var songs = Suggestions.Found;
        if (index < songs.Count) App.Services.Player.Play(songs, startAt: index, context: Context);
    }

    private IReadOnlyList<Track> _drawn = [];

    private void Draw()
    {
        var songs = Suggestions.Found;
        _play.Visibility = songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_rows.Children.Count > 0 && songs.Count > 0 && songs.SequenceEqual(_drawn)) return;
        _drawn = songs;
        _rows.Children.Clear();
        foreach (var song in songs.Take(_count)) _rows.Children.Add(Row(song));
        if (songs.Count > _count)
        {
            var more = new HyperlinkButton { Content = T("Show More") };
            more.Click += (_, _) => { _count += AtOnce; _drawn = []; Draw(); };
            _rows.Children.Add(more);
        }
        if (songs.Count > 0) return;
        _rows.Children.Add(new TextBlock { Text = T("No Finds Yet"), Style = Style("SubtitleTextBlockStyle") });
        _rows.Children.Add(Secondary(App.Services.Settings.Values.Finds
            ? T("Let a radio, Shuffle & Discover or Your Mix play. New songs you hear to the end show up here.")
            : T("Finds are switched off in Settings › Suggestions.")));
    }

    private static Border Row(Track song)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cover = new Grid { Width = 48, Height = 48, CornerRadius = new CornerRadius(4) };
        cover.Children.Add(new ArtworkView { Source = song.Artwork?.Url(120), Pixels = 48 });
        var play = new Button
        {
            Width = 48, Height = 48, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Content = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
                Child = new FontIcon { Glyph = MediaMenus.PlayGlyph, FontSize = 11, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            },
        };
        AutomationProperties.SetName(play, F("Play {0}", song.DisplayTitle));
        AutomationProperties.SetAutomationId(play, "FindPlay");
        play.Click += (_, _) => Play(Math.Max(0, Suggestions.Found.ToList().FindIndex(t => t.Id == song.Id)));
        cover.Children.Add(play);
        grid.Children.Add(cover);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = song.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        if (TrackList.ServiceMark(song.Provider) is UIElement mark) line.Children.Add(mark);
        line.Children.Add(new TextBlock { Text = song.ArtistLine, Style = Style("CardSubtitleTextStyle") });
        text.Children.Add(line);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var keep = new Button { Content = T("Keep") };
        AutomationProperties.SetName(keep, $"{T("Keep")}: {song.DisplayTitle}");
        AutomationProperties.SetAutomationId(keep, "FindKeep");
        keep.Click += (_, _) => Keep(song, keep);
        var gone = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Style = Style("BarIconButtonStyle") };
        AutomationProperties.SetName(gone, $"{T("Not for Me")}: {song.DisplayTitle}");
        AutomationProperties.SetAutomationId(gone, "FindGone");
        ToolTipService.SetToolTip(gone, T("Not for Me"));
        gone.Click += (_, _) => LetGo(song);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { keep, gone } };
        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        return new Border
        {
            Child = grid, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            ContextFlyout = MediaMenus.ForTrack(song, () => (Suggestions.Found, Math.Max(0, Suggestions.Found.ToList().FindIndex(t => t.Id == song.Id)), Context)),
        };
    }

    /// <summary>Among the liked songs, or in a playlist: the list lets go of it once that is done.</summary>
    private static void Keep(Track song, Button at)
    {
        if (!MediaMenus.CanLikeOn(song.Provider))
        {
            _ = MediaMenus.AddToPlaylistAsync([song]);
            return;
        }
        var menu = new MenuFlyout();
        var like = new MenuFlyoutItem { Text = T("Like"), Icon = new FontIcon { Glyph = MediaMenus.LikeGlyph } };
        like.Click += async (_, _) =>
        {
            if (await MediaMenus.SetLikedAsync(song, true)) Suggestions.Decide([song], FindState.Kept);
        };
        var add = new MenuFlyoutItem { Text = T("Add to Playlist") + "…", Icon = new FontIcon { Glyph = MediaMenus.AddToPlaylistGlyph } };
        add.Click += (_, _) => _ = MediaMenus.AddToPlaylistAsync([song]);
        menu.Items.Add(like);
        menu.Items.Add(add);
        menu.ShowAt(at);
    }

    private static void LetGo(Track song)
    {
        var before = Suggestions.Decide([song], FindState.Gone);
        App.Services.Undo.Register(T("Finds"), () => Suggestions.PutBack(before));
        ShellPage.Current.ShowNotice(F("“{0}” is off the list", song.DisplayTitle), InfoBarSeverity.Informational, T("Undo"), () => ShellPage.Current.Undo());
    }
}
