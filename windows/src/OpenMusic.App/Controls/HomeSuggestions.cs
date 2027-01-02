using OpenMusic.App.Pages;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static OpenMusic.App.Services.Strings;
using Format = OpenMusic.App.ViewModels.Format;
using WrapGrid = OpenMusic.App.Pages.WrapGrid;

namespace OpenMusic.App.Controls;

/// <summary>
/// The top of Home, from this device alone: Continue Listening, then For You (Your Mix and Finds) and Release Radar. It is
/// there before the services answered, and when they don't. Each part has its switch in Settings › Suggestions. iOS:
/// HomeSuggestions.swift.
/// </summary>
public sealed partial class HomeSuggestions : StackPanel
{
    private readonly StackPanel _places = new(), _forYou = new(), _radar = new();
    private readonly HashSet<StackPanel> _due = [];
    private IReadOnlyList<string> _releases = [];
    private bool _shown;

    private static AppServices S => App.Services;

    /// <summary>The Recap's card (ShelvesPage.Recap.cs): first, or beside Continue Listening in a wide window.</summary>
    public Border Recap { get; } = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 24), VerticalAlignment = VerticalAlignment.Top };

    /// <summary>Wide, the parts stand two by two (the Recap and Continue Listening, For You and the services' first song
    /// shelf), so the width is used and songs show without scrolling (UX-02). Narrow, one under the other.</summary>
    private readonly Grid _top = new() { ColumnSpacing = 40 };
    private readonly Border _beside = new() { VerticalAlignment = VerticalAlignment.Top };
    private bool _wide;
    /// <summary>A shelf's heading stands this far below its top (ShelfHeaderMargin).</summary>
    private const double ShelfHeaderTop = 28;
    /// <summary>The song shelf beside For You keeps this width; more covers than fit then scroll.</summary>
    private const double BesideWidth = 320;

    public HomeSuggestions()
    {
        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _top.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 4; i++) _top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _top.Children.Add(Recap);
        _top.Children.Add(_places);
        _top.Children.Add(_forYou);
        _top.Children.Add(_beside);
        Children.Add(_top);
        Children.Add(_radar);
        Place();
        _top.SizeChanged += (_, _) => Fit();
        AutomationProperties.SetAutomationId(this, "HomeSuggestions");
        Loaded += (_, _) =>
        {
            S.Player.PropertyChanged += Player_PropertyChanged;
            DownloadCenter.Shared.OnlineChanged += PlacesChanged;
            S.Private.Changed += PlacesChanged;
            S.Mixes.Changed += PlacesChanged;
            S.Suggestions.DailyChanged += ForYouChanged;
            S.Suggestions.FindsChanged += ForYouChanged;
            S.Suggestions.RadarChanged += RadarChanged;
            if (_shown) DrawAll();
        };
        Unloaded += (_, _) =>
        {
            S.Player.PropertyChanged -= Player_PropertyChanged;
            DownloadCenter.Shared.OnlineChanged -= PlacesChanged;
            S.Private.Changed -= PlacesChanged;
            S.Mixes.Changed -= PlacesChanged;
            S.Suggestions.DailyChanged -= ForYouChanged;
            S.Suggestions.FindsChanged -= ForYouChanged;
            S.Suggestions.RadarChanged -= RadarChanged;
        };
    }

    /// <summary>Two by two or one under the other; <paramref name="beside"/> is the song shelf that stands beside For You
    /// (taken out of the page's shelves meanwhile), null for none.</summary>
    public void Arrange(bool wide, ShelfModel? beside)
    {
        _wide = wide;
        if (beside is null) _beside.Child = null;
        else if ((_beside.Child as ShelfView)?.Shelf != beside) _beside.Child = new ShelfView { Shelf = beside };
        Place();
    }

    private void Fit() => _forYou.MaxWidth = _wide && _beside.Child is not null && _top.ActualWidth > 0
        ? Math.Max(0, _top.ActualWidth - _top.ColumnSpacing - BesideWidth) : double.PositiveInfinity;

    /// <summary>Puts the parts in their cells; again when one of them came or went.</summary>
    public void Place()
    {
        static void Cell(FrameworkElement e, int row, int column, int span)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, column);
            Grid.SetColumnSpan(e, span);
        }
        var recap = Recap.Visibility == Visibility.Visible && Recap.Child is not null;
        var places = _places.Children.Count > 0;
        var forYou = _forYou.Children.Count > 0;
        _beside.Visibility = _beside.Child is null ? Visibility.Collapsed : Visibility.Visible;
        Fit();
        if (!_wide)
        {
            Cell(Recap, 0, 0, 2);
            Cell(_places, 1, 0, 2);
            Cell(_forYou, 2, 0, 2);
            Cell(_beside, 3, 0, 2);
            return;
        }
        // Continue Listening beside the Recap, its heading level with the card's top.
        Cell(Recap, 0, 0, places ? 1 : 2);
        Cell(_places, recap ? 0 : 1, recap ? 1 : 0, recap ? 1 : 2);
        _places.Margin = new Thickness(0, recap ? -4 : 0, 0, 0);
        Cell(_forYou, 2, 0, _beside.Child is null ? 2 : 1);
        Cell(_beside, 2, forYou ? 1 : 0, forYou ? 1 : 2);
        // Beside For You's heading, at the same height.
        _beside.Margin = new Thickness(0, forYou ? (places || recap ? 24 : 12) - ShelfHeaderTop : 0, 0, 0);
    }

    /// <summary>On Home only; its page also shows New Releases and Search.</summary>
    public void Show(bool home)
    {
        _shown = home;
        Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        if (home) DrawAll();
    }

    private void DrawAll()
    {
        Draw(DrawPlaces);
        Draw(DrawForYou);
        Draw(DrawRadar);
    }

    /// <summary>A part that can't be drawn stays out of sight: Home's own shelves come whatever happens here.</summary>
    private static void Draw(Action part)
    {
        try
        {
            part();
        }
        catch (Exception e)
        {
            Log.Error($"home: {part.Method.Name}: {e.GetType().Name}: {Log.Redact(e.Message)}");
        }
    }

    private void PlacesChanged() => Later(_places, DrawPlaces);
    private void ForYouChanged() => Later(_forYou, DrawForYou);
    private void RadarChanged() => Later(_radar, DrawRadar);

    private void Player_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerController.EarlierQueues) or nameof(PlayerController.CurrentIndex) or nameof(PlayerController.Queue)) PlacesChanged();
    }

    /// <summary>Once for a burst of changes.</summary>
    private void Later(StackPanel part, Action draw)
    {
        if (!_shown || !_due.Add(part)) return;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _due.Remove(part);
            if (_shown) Draw(draw);
        });
    }

    // MARK: Continue Listening

    private string _drawnPlaces = "";

    private void DrawPlaces()
    {
        var places = S.Settings.Values.ContinueListening ? S.Suggestions.Places(withPinned: true) : [];
        var saved = S.Settings.Values.ContinueListening && !DownloadCenter.Shared.IsOnline ? DownloadCenter.Shared.Store.Count : 0;
        // The same ones: the keyboard focus and the covers stay.
        var now = string.Join('\n', places.Select(p => $"{p.Title}|{p.Detail}|{p.Song.Id}|{(p.Pinned is { } m ? $"{m.Id} {string.Join(' ', m.Covers(160))}" : "")}")) + $"\n{saved > 0}";
        if (now == _drawnPlaces && _places.Children.Count > 0 == (places.Count + saved > 0))
        {
            // What a tile starts can be another queue of the same name.
            var tiles = _places.Children.OfType<WrapGrid>().FirstOrDefault()?.Children.OfType<Button>().ToList() ?? [];
            for (var i = 0; i < places.Count && i < tiles.Count; i++) tiles[i].Tag = places[i].Run;
            return;
        }
        _drawnPlaces = now;
        _places.Children.Clear();
        if (places.Count == 0 && saved == 0)
        {
            Place();
            return;
        }
        _places.Children.Add(Header(T("Continue Listening"), first: true));
        var grid = new WrapGrid { ItemWidth = 300, Spacing = 8, Stretch = true };
        foreach (var place in places)
            grid.Children.Add(Tile(place.Pinned is { } mix ? PageParts.MixCover(mix, 64) : new ArtworkView { Source = place.Song.Artwork?.Url(160), Pixels = 64, Width = 64, Height = 64 },
                place.Title, place.Detail, place.Run, "ContinuePlace"));
        if (saved > 0)
            grid.Children.Add(Tile(Glyph("", 64), T("Shuffle Downloads"), Format.SongCount(saved), () =>
                S.Player.Play([.. DownloadCenter.Shared.Store.All.Select(s => s.Track)], shuffled: true, context: new PlaybackContext(PlaybackContextKind.Playlist, T("Downloads"), "downloads")), "ShuffleDownloads"));
        _places.Children.Add(grid);
        Place();
    }

    /// <summary>A cover with two lines beside it; the whole tile is the button.</summary>
    private static Button Tile(FrameworkElement cover, string title, string detail, Action run, string id)
    {
        var grid = new Grid { ColumnSpacing = 12, Height = 64 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(cover);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(new TextBlock { Text = title, Style = PageParts.Style("CardTitleTextStyle") });
        text.Children.Add(new TextBlock { Text = detail, Style = PageParts.Style("CardSubtitleTextStyle") });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var button = new Button
        {
            Content = grid, Tag = run, Padding = new Thickness(0), CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }.AsCard();
        AutomationProperties.SetName(button, $"{title}, {detail}");
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, $"{title}\n{detail}");
        button.Click += (_, _) => (button.Tag as Action)?.Invoke();
        return button;
    }

    private static Grid Glyph(string glyph, double size) => new()
    {
        Width = size, Height = size,
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x2F, 0x8C, 0x88)),
        Children = { new FontIcon { Glyph = glyph, FontSize = size * 0.32, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } },
    };

    // MARK: For You

    private void DrawForYou()
    {
        _forYou.Children.Clear();
        var values = S.Settings.Values;
        var finds = values.Finds ? S.Suggestions.Found : [];
        var yearAgo = Pages.YearAgoPage.Day();
        // With the Recap: in December, and switched off with it.
        var ofYear = values.HomeStats ? S.Suggestions.OfYear : null;
        if (!values.DailyMix && finds.Count == 0 && yearAgo is null && ofYear is null)
        {
            Place();
            return;
        }
        _forYou.Children.Add(Header(T("For You"), first: _places.Children.Count == 0));
        // A row of covers like Home's other playlists; what the mix holds is on its page.
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        if (ofYear is not null)
            row.Children.Add(Card(ofYear.Tracks, ofYear.Title, Format.SongCount(ofYear.Tracks.Count), SuggestionCenter.YearText(ofYear),
                () => S.Player.Play(ofYear.Tracks, context: ofYear.Context), () => ShellPage.Current.Navigate("yearmix"), "HomeYearMix"));
        if (values.DailyMix)
        {
            var mix = S.Suggestions.Mix;
            row.Children.Add(Card(mix?.Tracks ?? [], T("Your Mix"), MixLine(mix), mix is null ? NoMixText() : MixText(mix),
                mix is null ? null : () => S.Suggestions.PlayMix(), () => ShellPage.Current.Navigate("yourmix"), "HomeYourMix"));
        }
        if (finds.Count > 0)
            row.Children.Add(Card(finds, T("Finds"), Format.SongCount(finds.Count),
                finds.Count == 1 ? T("1 song you heard to the end. Keep it?") : F("{0} songs you heard to the end. Keep them?", finds.Count),
                () => S.Player.Play(finds, context: new PlaybackContext(PlaybackContextKind.Other, T("Finds"), "finds")), () => ShellPage.Current.Navigate("finds"), "HomeFinds"));
        if (yearAgo is not null)
            row.Children.Add(Card(yearAgo.Songs, T("A Year Ago Today"), Pages.YearAgoPage.Line(yearAgo, shortDate: true), Format.SongCount(yearAgo.Songs.Count),
                () => Pages.YearAgoPage.Play(yearAgo, 0), () => ShellPage.Current.Navigate("yearago"), "HomeYearAgo"));
        _forYou.Children.Add(new ScrollViewer
        {
            Content = row, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        Place();
    }

    /// <summary>Under Your Mix: "40 songs · Today", or in a word why there is none.</summary>
    private static string MixLine(SuggestionCenter.DayMix? mix)
    {
        if (mix is null) return !S.Settings.Values.DailyMix ? T("Switched off") : S.Suggestions.IsMakingMix ? T("Being made…") : T("Coming soon");
        var songs = Format.SongCount(mix.Tracks.Count);
        return mix.IsToday ? songs + " · " + T("Today") : songs;
    }

    /// <summary>"40 songs, 13 of them new to you. With Queen, ABBA and Sanah."</summary>
    internal static string MixText(SuggestionCenter.DayMix mix)
    {
        var fresh = mix.Tracks.Count(mix.IsNew);
        var songs = Format.SongCount(mix.Tracks.Count);
        var text = fresh switch { 0 => songs + ".", 1 => F("{0}, one of them new to you.", songs), _ => F("{0}, {1} of them new to you.", songs, fresh) };
        var artists = mix.Tracks.Where(t => !mix.IsNew(t) && t.Artists.Count > 0).Select(t => t.Artists[0].Name).Distinct().Take(3).ToList();
        if (artists.Count == 3) text += " " + F("With {0}, {1} and {2}.", artists[0], artists[1], artists[2]);
        if (mix.IsToday) return text;
        var made = S.Settings.Values.DailyMix;
        if (made && !S.Suggestions.IsMakingMix && OwnAccord.Held is OwnAccord.Hold.Offline) return T("From another day. Today's comes when you're online.") + " " + text;
        // Switched off, there is no new one to wait for.
        return T("From another day.") + " " + (made ? WaitText() + " " : "") + text;
    }

    internal static string NoMixText() =>
        !S.Settings.Values.DailyMix ? T("Your Mix is switched off in Settings › Suggestions.")
        : S.Suggestions.KnowsTooLittle && !S.Suggestions.IsMakingMix ? T("Play or like a few songs first. Then there is a mix of them here every day, with new ones in it.")
        : WaitText();

    /// <summary>What today's mix waits for.</summary>
    private static string WaitText() =>
        // Also on a metered connection, when the listener opened its page.
        S.Suggestions.IsMakingMix ? T("Today's mix is being put together…")
        : OwnAccord.Held switch
        {
            OwnAccord.Hold.Private => T("No mix is made while Private Session is on."),
            OwnAccord.Hold.Offline => T("Today's mix comes when you're online."),
            OwnAccord.Hold.Metered => T("Today's mix waits for a connection without a data limit. Open Your Mix to make it now."),
            OwnAccord.Hold.EnergySaver => T("Today's mix waits while Energy Saver is on. Open Your Mix to make it now."),
            OwnAccord.Hold.Game => T("Today's mix waits until the game is over."),
            _ => T("Today's mix comes in a moment."),
        };

    /// <summary>A card as Home's playlists have them: the covers, the name and one line under it, Play on the covers while
    /// the pointer is there; the card opens the page. The longer text is its tooltip.</summary>
    private static Button Card(IReadOnlyList<Track> songs, string title, string line, string about, Action? play, Action open, string id)
    {
        var side = (double)Application.Current.Resources["CardArtworkSize"];
        var cover = new Grid { Width = side, Height = side, CornerRadius = new CornerRadius(8) };
        cover.Children.Add(PageParts.MixCover(new OpenMusic.Core.Library.Mix { Id = Guid.Empty, Title = "", Tracks = [.. songs] }, side));
        Button? playButton = null;
        if (play is not null)
        {
            playButton = new Button
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Padding = new Thickness(0), Margin = new Thickness(0, 0, 10, 10),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Style = PageParts.Style("AccentButtonStyle"),
                Content = new FontIcon { Glyph = MediaMenus.PlayGlyph, FontSize = 16 }, Opacity = 0, IsTabStop = false,
            };
            AutomationProperties.SetName(playButton, F("Play {0}", title));
            AutomationProperties.SetAutomationId(playButton, id + "Play");
            ToolTipService.SetToolTip(playButton, F("Play {0}", title));
            playButton.Click += (_, _) => play();
            cover.Children.Add(playButton);
        }
        var column = new StackPanel { Width = (double)Application.Current.Resources["CardWidth"], Padding = new Thickness(0, 0, 0, 6) };
        column.Children.Add(cover);
        // As high as its lines: a one-line title has its second line right under it, not after an empty one.
        column.Children.Add(new TextBlock { Text = title, Style = PageParts.Style("CardTwoLineTitleTextStyle"), Margin = new Thickness(0, 8, 0, 0), Height = double.NaN });
        column.Children.Add(new TextBlock { Text = line, Style = PageParts.Style("CardSubtitleTextStyle") });
        var card = new Button
        {
            Content = column, Padding = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(card, $"{title}. {about}");
        AutomationProperties.SetAutomationId(card, id);
        ToolTipService.SetToolTip(card, about);
        card.Click += (_, _) => open();
        if (playButton is not null)
        {
            card.PointerEntered += (_, _) => playButton.Opacity = 1;
            card.PointerExited += (_, _) => playButton.Opacity = 0;
            card.GotFocus += (_, _) => playButton.Opacity = 1;
            card.LostFocus += (_, _) => playButton.Opacity = 0;
        }
        return card;
    }

    // MARK: Release Radar

    private void DrawRadar()
    {
        var releases = S.Settings.Values.ReleaseRadar ? S.Suggestions.Releases.Take(20).ToList() : [];
        var ids = releases.Select(r => r.Item.Id).ToList();
        if (ids.SequenceEqual(_releases)) return;
        _releases = ids;
        _radar.Children.Clear();
        if (releases.Count == 0) return;
        var shelf = new Shelf("release-radar", T("Release Radar"), ShelfStyle.Carousel, [.. releases.Select(r => r.Item)]);
        var lines = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var release in releases) lines[release.Item.Id] = RadarPage.Line(release);
        _radar.Children.Add(new ShelfView
        {
            OpenAll = () => ShellPage.Current.Navigate("radar"),
            Shelf = new ShelfModel(shelf, item => new CardItem(item, lines[item.Id])),
        });
    }

    /// <summary>A part's heading, like a shelf's.</summary>
    private static TextBlock Header(string title, bool first)
    {
        var text = new TextBlock { Text = title, Style = PageParts.Style("ShelfTitleTextStyle"), Margin = new Thickness(0, first ? 12 : 24, 0, 10) };
        AutomationProperties.SetHeadingLevel(text, AutomationHeadingLevel.Level2);
        return text;
    }
}
