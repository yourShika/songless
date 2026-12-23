using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class ShelvesPage : Page, Services.IRefreshable
{
    public const string Home = "home";
    public const string New = "new";
    /// <summary>Search with nothing typed yet: a prompt and the provider's explore shelves to browse.</summary>
    public const string Browse = "browse";

    /// <summary>The first time any shelves page has drawn (the launch splash opens then).</summary>
    public static event Action? Drawn;

    public bool IsHome => (_kind ?? Home) == Home;

    private string? _kind;
    private int _version = -1;
    /// <summary>The merged services' accounts the page was drawn for (another service signing in or out loads it again).</summary>
    private string? _accounts;
    private IReadOnlyList<ShelfModel>? _drawn;

    public ShelvesViewModel ViewModel { get; } = new();

    public ShelvesPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShelvesViewModel.Shelves)) Draw();
        };
        _refresh = new Services.RefreshButton(() => ViewModel.LoadAsync(_kind ?? Home, refresh: true, again: _drawn is not null));
        _refresh.View.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_refresh.View, 1);
        HeadingRow.Children.Add(_refresh.View);
        WatchRecap();
        SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= WideHome;
            if (wide == _wide) return;
            _wide = wide;
            Arrange();
        };
    }

    /// <summary>From this width (the page's, which the window gives it) Home stands two by two at the top.</summary>
    private const double WideHome = 820;
    private bool _wide;

    /// <summary>Wide Home: the services' first shelf, when it's songs, stands beside For You instead of under it.</summary>
    private void Arrange()
    {
        var shelves = _drawn;
        var beside = _wide && IsHome && shelves is [{ Style: OpenMusic.Core.ShelfStyle.TrackList } first, ..] ? first : null;
        Suggestions.Arrange(_wide && IsHome, beside);
        if (shelves is null) return;
        if (beside is not null) ShelfHost.ItemsSource = shelves.Skip(1).ToList();
        else if (!ReferenceEquals(ShelfHost.ItemsSource, shelves)) ShelfHost.ItemsSource = shelves;
    }

    private readonly Services.RefreshButton _refresh;

    public Task RefreshAsync() => _refresh.RunAsync();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var kind = e.Parameter as string ?? Home;
        // The recent searches change between visits, even when the shelves don't.
        if (kind == Browse) DrawBrowseExtras();
        Suggestions.Show(kind == Home);
        var accounts = ShelvesViewModel.Signature(kind);
        // Cached page, same screen and accounts: already drawn (when that failed, it's loaded like a new one). The greeting is the hour's, and shelves kept for long (or
        // not complete) are asked for again behind what's shown.
        if (kind == _kind && _version == App.Services.SessionVersion && accounts == _accounts && (_drawn is not null || ViewModel.IsLoading))
        {
            if (kind == Home) Heading.Text = Greeting();
            if (ViewModel.IsDue(kind)) _ = ViewModel.LoadAsync(kind, again: _drawn is not null);
            return;
        }
        if (kind != _kind) Scroller.ChangeView(null, 0, null, disableAnimation: true);
        _kind = kind;
        _version = App.Services.SessionVersion;
        _accounts = accounts;
        DrawRecap();
        Heading.Text = kind switch
        {
            New => Services.Strings.T("New Releases"),
            Browse => Services.Strings.Get("Tab_Search", "Search"),
            _ => Greeting(),
        };
        BrowseHint.Text = Services.Strings.T("Type in the search box above to find songs, albums, artists and playlists. Or browse:");
        BrowseHint.Visibility = kind == Browse ? Visibility.Visible : Visibility.Collapsed;
        BrowseExtras.Visibility = kind == Browse ? Visibility.Visible : Visibility.Collapsed;
        if (kind == Browse) DispatcherQueue.TryEnqueue(() => ShellPage.Current?.FocusSearch());
        ShelfHost.ItemsSource = null;
        _drawn = null;
        // A spinner only when there's nothing to show yet (first launch, or a new account).
        var load = ViewModel.LoadAsync(kind);
        if (!load.IsCompleted && ViewModel.Shelves.Count == 0 || _drawn is null) Loading.IsActive = true;
        await load;
        Loading.IsActive = false;
    }

    private static bool _loggedFirstDraw;

    private void Draw()
    {
        var shelves = ViewModel.Shelves;
        if (ReferenceEquals(shelves, _drawn)) return;
        if (!_loggedFirstDraw && shelves.Count > 0)
        {
            _loggedFirstDraw = true;
            Services.Log.Info($"timing: {Heading.Text} drawn at {App.SinceLaunch:F0} ms ({shelves.Count} shelves{(ViewModel.IsRefreshing ? ", from the disk cache" : "")})");
        }
        // Refreshed while the listener reads further down: the page stays there.
        var offset = _drawn is null ? 0 : Scroller.VerticalOffset;
        _drawn = shelves;
        Loading.IsActive = false;
        Arrange();
        if (offset > 0)
        {
            ShelfHost.UpdateLayout();
            Scroller.ChangeView(null, offset, null, disableAnimation: true);
        }
        if (shelves.Count > 0) Drawn?.Invoke();
    }

    /// <summary>Browse's own part above the shelves: New Releases and Radio, then the recent searches, each removable.</summary>
    private void DrawBrowseExtras()
    {
        var T = Services.Strings.T;
        BrowseExtras.Children.Clear();
        var tiles = new WrapGrid { ItemWidth = 240, Spacing = 8, Stretch = true };
        tiles.Children.Add(PageParts.Tile("\uE789", T("New Releases"), Windows.UI.Color.FromArgb(255, 0xB8, 0x8A, 0x1E), () => ShellPage.Current.Navigate("new")));
        if (Services.ServiceSets.Suggesting(OpenMusic.Core.ProviderCapabilities.Home | OpenMusic.Core.ProviderCapabilities.Radio).Count > 0)
            tiles.Children.Add(PageParts.Tile("\uEC05", T("Radio"), Windows.UI.Color.FromArgb(255, 0x3F, 0x6B, 0x6F), () => ShellPage.Current.Navigate("radio")));
        BrowseExtras.Children.Add(tiles);

        var recent = App.Services.Settings.Values.RecentSearches;
        if (recent.Count == 0) return;
        var header = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = PageParts.Section(T("Recent Searches"));
        title.Margin = new Thickness(0);
        header.Children.Add(title);
        var clear = new HyperlinkButton { Content = T("Clear"), VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(clear, T("Clear Recent Searches"));
        clear.Click += (_, _) =>
        {
            App.Services.Settings.ClearRecentSearches();
            DrawBrowseExtras();
        };
        Grid.SetColumn(clear, 1);
        header.Children.Add(clear);
        BrowseExtras.Children.Add(header);
        var list = new StackPanel { Spacing = 2, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var query in recent.Take(10))
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var open = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 12,
                    Children = { new FontIcon { Glyph = "\uE81C", FontSize = 14 }, new TextBlock { Text = query, TextTrimming = TextTrimming.CharacterEllipsis } },
                },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, query);
            open.Click += (_, _) =>
            {
                App.Services.Settings.AddRecentSearch(query);
                ShellPage.Current.Navigate("search", query);
            };
            var remove = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["BarIconButtonStyle"] };
            var label = Services.Strings.F("Remove “{0}” from Recent Searches", query);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, label);
            ToolTipService.SetToolTip(remove, T("Remove"));
            remove.Click += (_, _) =>
            {
                App.Services.Settings.RemoveRecentSearch(query);
                DrawBrowseExtras();
            };
            Grid.SetColumn(remove, 1);
            row.Children.Add(open);
            row.Children.Add(remove);
            list.Children.Add(row);
        }
        BrowseExtras.Children.Add(list);
    }

    /// <summary>Home's heading greets by the time of day, as on the iPhone.</summary>
    private static string Greeting()
    {
        var hour = DateTime.Now.Hour;
        return hour switch
        {
            >= 5 and < 12 => Services.Strings.Get("Greeting_Morning", "Good Morning"),
            >= 12 and < 18 => Services.Strings.Get("Greeting_Afternoon", "Good Afternoon"),
            _ => Services.Strings.Get("Greeting_Evening", "Good Evening"),
        };
    }
}
