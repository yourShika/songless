using OpenMusic.App.Services;
using OpenMusic.App.Controls;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class SearchPage : Page
{
    private string _query = "";
    private bool _loading;

    public SearchViewModel ViewModel { get; } = new();

    public SearchPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        Songs.Embedded = true;
        SizeChanged += (_, e) => Layout(e.NewSize.Width);
        BuildServices();
        AddYoursScope(); // win-n-data
    }

    /// <summary>The service searches go to; it stays chosen for the next search.</summary>
    internal static ProviderId? LastService { get; set; }

    private readonly StackPanel _services = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 8) };

    /// <summary>One pill per service that searches (YouTube Music, SoundCloud, Spotify), like the iPhone's service switch.</summary>
    private void BuildServices()
    {
        var searchable = App.Services.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search)).ToList();
        if (searchable.Count < 2) return;
        var chosen = LastService is { } last && searchable.Any(p => p.Id == last) ? last : App.Services.Provider.Id;
        ViewModel.Service = chosen;
        foreach (var service in searchable)
        {
            var id = service.Id;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(BrandMarks.For(id, 14));
            content.Children.Add(new TextBlock { Text = id.DisplayName(), VerticalAlignment = VerticalAlignment.Center });
            var pill = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = content, IsChecked = id == chosen, CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 5, 14, 6) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(pill, $"SearchService-{id.RawValue()}");
            pill.Click += async (_, _) =>
            {
                foreach (var other in _services.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>()) other.IsChecked = other == pill;
                if (ViewModel.Service == id) return;
                ViewModel.Service = id;
                LastService = id;
                if (_query.Length == 0 || _query.StartsWith("shelf:", StringComparison.Ordinal)) return;
                var scope = Enum.TryParse<SearchScope>(Scopes.SelectedItem?.Tag as string, out var s) ? s : SearchScope.All;
                await Load(scope);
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
        if (!isShelf && IsYours) await LoadYours(); // win-n-data
        else await Load(SearchScope.All);
    }

    private async Task Load(SearchScope scope)
    {
        _loading = true;
        await ViewModel.LoadAsync(_query, scope);
        _loading = false;
        Heading.Text = _query.StartsWith("shelf:", StringComparison.Ordinal) ? ViewModel.Query : Strings.F("Results for “{0}”", _query);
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
        }
        SongsPanel.Visibility = ViewModel.Songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Songs.Context = new PlaybackContext(PlaybackContextKind.Search, ViewModel.Query);
        Songs.Rows = ViewModel.Songs;
        TopRow.Visibility = top is null && ViewModel.Songs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShelfHost.Children.Clear();
        foreach (var shelf in ViewModel.Shelves) ShelfHost.Children.Add(new ShelfView { Shelf = shelf });
        Empty.Visibility = ViewModel.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        Layout(ActualWidth);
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
            await LoadYours();
            return;
        }
        if (LastScope == YoursTag) LeaveYours();
        var scope = Enum.TryParse<SearchScope>(sender.SelectedItem?.Tag as string, out var s) ? s : SearchScope.All;
        await Load(scope);
    }

    private void TopCard_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Top is { } top) ShellPage.Current.Open(top.Item);
    }
}
