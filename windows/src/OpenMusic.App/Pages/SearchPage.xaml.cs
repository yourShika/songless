using OpenMusic.App.Services;
using OpenMusic.App.Controls;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class SearchPage : Page, IRefreshable
{
    private string _query = "";
    /// <summary>The scope is being set here, not picked by the listener.</summary>
    private bool _loading;
    private int _run;
    /// <summary>Results were shown once.</summary>
    private bool _drawn;

    public SearchViewModel ViewModel { get; } = new();

    public SearchPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        Songs.Embedded = true;
        Songs.MarksAnywhere = true;
        SizeChanged += (_, e) => Layout(e.NewSize.Width);
        BuildServices();
        AddYoursScope(); // win-n-data
        AddLyricsHits();
        AddOwn();
    }

    /// <summary>The service searches go to; it stays chosen for the next search.</summary>
    internal static ProviderId? LastService { get; set; }

    /// <summary>The one a search asks: the one chosen last (while it is shown and can be asked), else the Main Service.</summary>
    internal static ProviderId DefaultService => LastService is { } last && App.Services.MainService.Shows(last) && App.Services.ProviderFor(last).Capabilities.HasFlag(ProviderCapabilities.Search)
        ? last : App.Services.MainService.Main ?? App.Services.Provider.Id;

    private readonly StackPanel _services = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 8) };

    /// <summary>One pill per service that searches (YouTube Music, SoundCloud, Spotify), like the iPhone's service switch.
    /// None with Only This Service: the search shows that one.</summary>
    private void BuildServices()
    {
        var searchable = App.Services.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search) && App.Services.MainService.Shows(p.Id)).ToList();
        if (searchable.Count < 2) return;
        var chosen = DefaultService is var known && searchable.Any(p => p.Id == known) ? known : App.Services.Provider.Id;
        ViewModel.Service = chosen;
        foreach (var service in searchable)
        {
            var id = service.Id;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(BrandMarks.For(id, 14));
            content.Children.Add(new TextBlock { Text = id.DisplayName(), VerticalAlignment = VerticalAlignment.Center });
            var pill = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = content, IsChecked = id == chosen, CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 5, 14, 6) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(pill, $"SearchService-{id.RawValue()}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pill, id.DisplayName());
            pill.Click += async (_, _) =>
            {
                foreach (var other in _services.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>()) other.IsChecked = other == pill;
                if (ViewModel.Service == id) return;
                ViewModel.Service = id;
                LastService = id;
                if (_query.Length == 0 || _query.StartsWith("shelf:", StringComparison.Ordinal)) return;
                await Load(ChosenScope);
            };
            _services.Children.Add(pill);
        }
        PageBody.Children.Insert(1, _services);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        _query = e.Parameter as string ?? "";
        var isShelf = _query.StartsWith("shelf:", StringComparison.Ordinal);
        Scopes.Visibility = isShelf ? Visibility.Collapsed : Visibility.Visible;
        _services.Visibility = Scopes.Visibility;
        // Back to a search: its scope and service, and the place in it.
        var place = e.NavigationMode is NavigationMode.Back or NavigationMode.Forward ? Places.GetValueOrDefault(_query) : null;
        if (place is not null && !isShelf) Restore(place);
        if (!isShelf && IsYours) await LoadYours(); // win-n-data
        else await Load(ChosenScope);
        if (place is not { Offset: > 0 } || Scroller.VerticalOffset > 0) return;
        Scroller.UpdateLayout();
        Scroller.ChangeView(null, place.Offset, null, disableAnimation: true);
    }

    /// <summary>How a search was left (while the app runs).</summary>
    private sealed record Place(ProviderId Service, string? Scope, double Offset);

    private static readonly Dictionary<string, Place> Places = new(StringComparer.Ordinal);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (Places.Count > 100) Places.Clear();
        Places[_query] = new Place(ViewModel.Service, Scopes.SelectedItem?.Tag as string, Scroller.VerticalOffset);
    }

    private void Restore(Place place)
    {
        if (App.Services.MainService.Shows(place.Service)) ViewModel.Service = place.Service;
        foreach (var pill in _services.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>())
            pill.IsChecked = Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(pill) == $"SearchService-{ViewModel.Service.RawValue()}";
        if (Scopes.Items.FirstOrDefault(i => i.Tag as string == place.Scope) is not { IsSelected: false } scope) return;
        _loading = true;
        if (IsYours) LeaveYours();
        Scopes.SelectedItem = scope;
        _loading = false;
    }

    private SearchScope ChosenScope => Enum.TryParse<SearchScope>(Scopes.SelectedItem?.Tag as string, out var scope) ? scope : SearchScope.All;

    private bool IsShelf => _query.StartsWith("shelf:", StringComparison.Ordinal);

    /// <summary>F5: asks the service again.</summary>
    public async Task RefreshAsync()
    {
        if (_query.Length == 0 || (!IsShelf && IsYours)) return;
        await Load(ChosenScope, again: true);
    }

    private async Task Load(SearchScope scope, bool again = false)
    {
        var run = ++_run;
        // The title at once; older results stay, dimmed, until the new ones are there.
        if (!IsShelf) Heading.Text = Strings.F("Results for “{0}”", _query);
        var own = ShowOwn(scope);
        var load = ViewModel.LoadAsync(_query, scope, again, own);
        if (!load.IsCompleted)
        {
            // The first search has nothing to dim yet, not even headings.
            if (!_drawn) TopRow.Visibility = Visibility.Collapsed;
            ShowBusy(true);
        }
        await load;
        if (run != _run) return; // another scope or service was picked meanwhile
        _drawn = true;
        ShowBusy(false);
        if (IsShelf) Heading.Text = ViewModel.Query == _query ? "" : ViewModel.Query;
        var top = ViewModel.Top;
        TopPanel.Visibility = top is null ? Visibility.Collapsed : Visibility.Visible;
        if (top is not null)
        {
            TopArt.Source = top.Artwork;
            TopArt.CornerRadius = new CornerRadius(top.IsArtist ? 60 : 8);
            TopTitle.Text = top.Title;
            TopSubtitle.Text = top.Item switch
            {
                MediaItem.ArtistItem => Strings.T("Artist"),
                MediaItem.AlbumItem a => $"{Format.AlbumKind(a.Album.Kind)} · {a.Album.ArtistLine}",
                MediaItem.TrackItem t => $"{Strings.T("Song")} · {t.Track.ArtistLine}",
                MediaItem.PlaylistItem p => $"{Strings.T("Playlist")} · {p.Playlist.Owner}",
                _ => "",
            };
            // BUG-23: the card is read as what it shows.
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TopCard, TopSubtitle.Text.Length > 0 ? $"{top.Title}, {TopSubtitle.Text}" : top.Title);
        }
        SongsPanel.Visibility = ViewModel.Songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Songs.Context = new PlaybackContext(PlaybackContextKind.Search, ViewModel.Query);
        Songs.Rows = ViewModel.Songs;
        JoinOwn(own);
        TopRow.Visibility = top is null && ViewModel.Songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShelfHost.Children.Clear();
        foreach (var shelf in ViewModel.Shelves) ShelfHost.Children.Add(new ShelfView { Shelf = shelf });
        Empty.Visibility = ViewModel.IsEmpty && own.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Layout(ActualWidth);
        if (!IsShelf && scope is SearchScope.All or SearchScope.Songs) _ = LoadLyricsHitsAsync(5);
        else ClearLyricsHits();
    }

    private void ShowBusy(bool busy)
    {
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TopRow.Opacity = ShelfHost.Opacity = Empty.Opacity = EmptyNote.Opacity = busy ? 0.4 : 1;
    }

    /// <summary>Wide: the top result beside the songs. Narrow (or no top result): one column.</summary>
    private void Layout(double width)
    {
        var hasTop = TopPanel.Visibility == Visibility.Visible;
        var stacked = width < 820 || !hasTop;
        TopColumn.Width = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(320);
        SongsColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(SongsPanel, stacked && hasTop ? 1 : 0);
        Grid.SetColumn(SongsPanel, stacked ? 0 : 1);
        SongsPanel.Margin = new Thickness(0, stacked && hasTop ? 20 : 0, 0, 0);
        TopCard.MaxWidth = stacked ? 420 : double.PositiveInfinity;
        TopCard.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
    }

    private async void Scopes_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_loading || _query.Length == 0) return;
        // win-n-data: Your Music searches what's yours; any other scope goes back to the service.
        if (IsYours)
        {
            _run++;
            ShowBusy(false);
            await LoadYours();
            return;
        }
        if (LastScope == YoursTag) LeaveYours();
        await Load(ChosenScope);
    }

    private void TopCard_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Top is { } top) ShellPage.Current.Open(top.Item);
    }
}
