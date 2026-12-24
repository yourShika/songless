using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using static OpenMusic.App.Services.Strings;
using Format = OpenMusic.App.ViewModels.Format;

namespace OpenMusic.App.Pages;

/// <summary>An album or an artist in Your Files, with a header as the services' albums have it. The parameter is the list's
/// <see cref="PlaybackContext.Id"/>.</summary>
public sealed partial class OwnListPage : Page
{
    private static OwnFiles Own => App.Services.Own;

    private readonly ArtworkView _cover = new() { Pixels = 400 };
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly HyperlinkButton _artist = new() { Padding = new Thickness(0) };
    private readonly TextBlock _artistText = new() { Style = Ui.Style("SubtitleTextBlockStyle"), FontWeight = Microsoft.UI.Text.FontWeights.Normal };
    private readonly TextBlock _about = new() { Style = Ui.Style("SecondaryBodyTextStyle") };
    private readonly TrackList _list = new() { Padding = new Thickness(28, 0, 28, 24) };
    private string _id = "";
    private string _shown = "";
    private PlaybackContext? _context;
    private IReadOnlyList<OwnSong> _songs = [];

    public OwnListPage()
    {
        InitializeComponent();
        var header = new Grid { ColumnSpacing = 28, Margin = new Thickness(8, 28, 8, 20) };
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.Children.Add(_cover);
        _artist.Content = _artistText.Painted((t, brush) => t.Foreground = brush("AccentTextFillColorPrimaryBrush"));
        _artist.Click += (_, _) => _ = MediaMenus.GoToArtistAsync(_songs[0].Track);
        AutomationProperties.SetAutomationId(_artist, "OwnListArtist");
        var play = PageAction(T("Play"), MediaMenus.PlayGlyph, "OwnListPlay", () => Play(shuffled: false));
        play.Style = Ui.Style("AccentButtonStyle");
        var more = new Button { Content = "\uE712", FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["SymbolThemeFontFamily"] };
        AutomationProperties.SetName(more, T("More"));
        AutomationProperties.SetAutomationId(more, "OwnListMore");
        ToolTipService.SetToolTip(more, T("More"));
        more.Click += (_, _) =>
        {
            if (_context is { } context) ListHelpers.ShowMenu(MediaMenus.ForOwn(_title.Text, context, _songs, null), more, null);
        };
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom, Spacing = 4,
            Children =
            {
                _title, _artist, _about,
                new FlowPanel { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 14, 0, 0), Children = { play, PageAction(T("Shuffle"), MediaMenus.ShuffleGlyph, "OwnListShuffle", () => Play(shuffled: true)), more } },
            },
        };
        header.Children.Add(text);
        _list.Header = header;
        Content = _list;
        AutomationProperties.SetAutomationId(header, "OwnListPage");
        SizeChanged += (_, e) =>
        {
            HeaderLayout.Apply(e.NewSize.Width, _cover, text, _title);
            Round();
        };
        Loaded += (_, _) => Own.Changed += Draw;
        Unloaded += (_, _) => Own.Changed -= Draw;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _id = e.Parameter as string ?? "";
        Draw();
    }

    private static Button PageAction(string text, string glyph, string id, Action run)
    {
        var button = new Button { MinWidth = 112, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = text } } } };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => run();
        return button;
    }

    private bool IsArtist => _context?.Kind == PlaybackContextKind.Artist;

    /// <summary>The first layout gives the cover its size.</summary>
    private void Round() => _cover.CornerRadius = new CornerRadius(!IsArtist ? 8 : double.IsNaN(_cover.Width) ? 0 : _cover.Width / 2);

    private void Draw()
    {
        var key = _id[(_id.LastIndexOf(':') + 1)..];
        var album = _id.Contains(":album:", StringComparison.Ordinal) ? Own.Album(key) : null;
        var artist = _id.Contains(":artist:", StringComparison.Ordinal) ? Own.Artist(key) : null;
        if (album is null && artist is null)
        {
            // Its last song was removed, or got other names.
            _songs = [];
            _shown = "";
            _list.Rows = [];
            _title.Text = _context?.Title ?? T("Your Files");
            _about.Text = Format.SongCount(0);
            _artist.Visibility = Visibility.Collapsed;
            return;
        }
        _songs = album?.Songs ?? artist!.Songs;
        _context = album is not null ? OwnFiles.ContextOf(album) : OwnFiles.ContextOf(artist!);
        _title.Text = _context.Title;
        _artistText.Text = album?.Artist ?? "";
        // Several artists have no page of their own.
        _artist.Visibility = album?.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _artist.IsEnabled = album is not null && Own.ArtistOf(_songs[0].Track) is { } who && album.Artist == who.Name;
        _about.Text = string.Join(" · ", new[] { album?.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture), Format.Songs(_songs.Count, _songs.Sum(s => s.Seconds)) }.OfType<string>());
        _cover.Source = OwnFilesPage.CoverOf(_songs)?.Url(600);
        Round();
        var shown = string.Join('\n', _songs.Select(s => $"{s.Id}|{s.ShownTitle}|{s.Number}|{string.Join(',', s.ShownArtists)}"));
        if (shown == _shown) return;
        _shown = shown;
        _list.Numbered = album is not null;
        _list.Context = _context;
        _list.Replace([.. _songs.Select((s, i) => new TrackRow(s.Track, i, showNumber: album is not null) { ShowArtist = album is not null && s.Track.ArtistLine != album.Artist })]);
    }

    private void Play(bool shuffled)
    {
        if (_songs.Count > 0) App.Services.Player.Play([.. _songs.Select(s => s.Track)], shuffled: shuffled, context: _context);
    }
}
