using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class ShelvesPage : Page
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
    private IReadOnlyList<ShelfModel>? _drawn;

    public ShelvesViewModel ViewModel { get; } = new();

    public ShelvesPage()
    {
        InitializeComponent();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShelvesViewModel.Shelves)) Draw();
        };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var kind = e.Parameter as string ?? Home;
        if (kind == _kind && _version == App.Services.SessionVersion) return; // cached page, same screen and account: already drawn
        if (kind != _kind) Scroller.ChangeView(null, 0, null, disableAnimation: true);
        _kind = kind;
        _version = App.Services.SessionVersion;
        Heading.Text = kind switch
        {
            New => Services.Strings.Get("Tab_New", "New"),
            Browse => Services.Strings.Get("Tab_Search", "Search"),
            _ => Greeting(),
        };
        BrowseHint.Text = Services.Strings.T("Type in the search box above to find songs, albums, artists and playlists. Or browse:");
        BrowseHint.Visibility = kind == Browse ? Visibility.Visible : Visibility.Collapsed;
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
        _drawn = shelves;
        Loading.IsActive = false;
        ShelfHost.ItemsSource = shelves;
        if (shelves.Count > 0) Drawn?.Invoke();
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
