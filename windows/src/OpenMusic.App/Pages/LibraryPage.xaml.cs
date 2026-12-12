using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Color = Windows.UI.Color;
using static OpenMusic.App.Pages.PageParts;

namespace OpenMusic.App.Pages;

/// <summary>
/// Library: shortcuts into the service's library (Liked Songs, Songs, Albums, Artists, Recently Added), then the
/// listener's playlists: Songless's own first (they mix services), then each service account's. (New Releases and Radio
/// are things to discover, not the listener's: they're under Search.)
/// </summary>
public sealed partial class LibraryPage : Page
{
    private readonly StackPanel _content = new() { Padding = (Thickness)Application.Current.Resources["PagePadding"] };
    private readonly WrapGrid _playlists = new() { ItemWidth = 188, Spacing = 4, Justify = true };
    private int _generation;

    public LibraryPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        NavigationCacheMode = NavigationCacheMode.Disabled;
        Content = new ScrollViewer { Content = _content };
        Unloaded += (_, _) =>
        {
            App.Services.Mixes.Changed -= Redraw;
            MediaMenus.SavedChanged -= OnSavedChanged;
        };
        Loaded += (_, _) =>
        {
            App.Services.Mixes.Changed += Redraw;
            MediaMenus.SavedChanged += OnSavedChanged;
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => Redraw();

    private void Redraw() => _ = DrawAsync();

    /// <summary>A playlist added to or removed from a library: the lists as they are now.</summary>
    private void OnSavedChanged(MediaItem item, bool saved)
    {
        if (item is MediaItem.PlaylistItem) Redraw();
    }

    private async Task DrawAsync()
    {
        var generation = ++_generation;
        var services = App.Services;
        _content.Children.Clear();
        _content.Children.Add(Title(Strings.Get("Tab_Library", "Library")));

        var tiles = new WrapGrid { ItemWidth = 240, Spacing = 8, Stretch = true, Margin = new Thickness(0, 4, 0, 0) };
        var sea = Color.FromArgb(255, 0x2F, 0x8C, 0x88);
        void Tile(string glyph, string key, string english, Color tint, string tag) =>
            tiles.Children.Add(PageParts.Tile(glyph, Strings.Get(key, english), tint, () => ShellPage.Current.Navigate(tag)));
        // Liked Songs, Songs, Albums and Artists merge every signed-in service's library.
        if (ServiceSets.Library.Count > 0)
        {
            Tile("", "LikedSongs", "Liked Songs", Color.FromArgb(255, 0x6B, 0x4E, 0xE6), "liked");
            Tile("", "Songs", "Songs", sea, "songs");
            Tile("", "Albums", "Albums", Color.FromArgb(255, 0xC2, 0x6A, 0x3B), "albums");
            Tile("", "Artists", "Artists", Color.FromArgb(255, 0x3B, 0x7B, 0xC2), "artists");
            Tile("", "RecentlyAdded", "Recently Added", Color.FromArgb(255, 0x8C, 0x3B, 0x6E), "recent");
        }
        _content.Children.Add(tiles);

        var header = new Grid { Margin = new Thickness(0, 28, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var section = Section(Strings.Get("Playlists", "Playlists"));
        section.Margin = new Thickness(0);
        header.Children.Add(section);
        var create = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = Strings.Get("NewPlaylist_Title", "New Playlist") } },
            },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(create, "LibraryNewPlaylist");
        create.Click += async (_, _) => await ShellPage.Current.NewMixAsync();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        // Songless playlists deleted in the last 30 days, here or on another device.
        if (services.Mixes.RecentlyDeleted.Count > 0)
        {
            var deleted = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { new FontIcon { Glyph = "\uE74D", FontSize = 12 }, new TextBlock { Text = Strings.T("Recently Deleted") } },
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(deleted, "LibraryRecentlyDeleted");
            deleted.Click += (_, _) => ShellPage.Current.Navigate("deleted");
            actions.Children.Add(deleted);
        }
        actions.Children.Add(create);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        _content.Children.Add(header);

        _playlists.Children.Clear();
        _content.Children.Add(_playlists);
        foreach (var mix in services.Mixes.Sorted)
        {
            var m = mix;
            var card = Card(MixCover(m, 172), m.Title, Songs(m.Tracks.Count), () => ShellPage.Current.Navigate("mix", m.Id.ToString()), MixMarks(m));
            card.ContextFlyout = MediaMenus.ForMix(m);
            _playlists.Children.Add(card);
        }
        if (services.Mixes.All.Count == 0)
            _content.Children.Insert(_content.Children.Count - 1, Secondary(Strings.Get("Library_NoMixes",
                "Make a playlist here and put songs from YouTube Music, Spotify and SoundCloud in it, side by side.")));

        // Every signed-in service's own playlists, after Songless's.
        var failed = new List<string>();
        foreach (var service in LibraryPlaylists.Services)
        {
            try
            {
                var items = await LibraryPlaylists.LoadAsync(service);
                if (generation != _generation) return;
                foreach (var item in items)
                {
                    var p = item.Playlist;
                    var art = new Controls.ArtworkView { Source = p.Artwork?.Url(300), Pixels = 172, Width = 172, Height = 172, CornerRadius = new CornerRadius(8) };
                    var card = Card(art, p.Title, p.Owner ?? service.Id.DisplayName(), () => ShellPage.Current.Navigate("playlist", AppServices.PageId(p.Provider, p.ProviderID)), BrandMarks.For(service.Id, 11));
                    card.ContextFlyout = MediaMenus.For(item, inLibrary: true);
                    _playlists.Children.Add(card);
                }
            }
            catch (Exception e)
            {
                Log.Error($"library playlists ({service.Id.DisplayName()}): {e.Message}");
                if (generation != _generation) return;
                failed.Add(service.Id.DisplayName());
            }
        }
        // Say so, with Try Again, rather than leave a service's playlists silently missing.
        if (failed.Count > 0)
            ShellPage.Current.ShowPageError(Strings.F("Couldn't load your playlists on {0}", string.Join(", ", failed)),
                Strings.T("Check your connection, then try again."), Strings.T("Try Again"), () =>
                {
                    LibraryPlaylists.Forget();
                    Redraw();
                    return Task.CompletedTask;
                });
    }
}
