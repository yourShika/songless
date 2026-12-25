using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class ArtistPage : Page, IRefreshable
{
    public Task RefreshAsync() => ViewModel.Hub is { } hub ? ViewModel.LoadAsync(hub.OriginPageId, force: true) : Task.CompletedTask;

    public ArtistViewModel ViewModel { get; } = new();

    public ArtistPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        TopSongs.Embedded = true;
        SizeChanged += (_, e) =>
        {
            var side = e.NewSize.Width < 760 ? 140 : 200;
            Portrait.Width = Portrait.Height = side;
            Portrait.CornerRadius = new CornerRadius(side / 2);
            // Narrow: the buttons only as wide as their names, so all of them fit.
            foreach (var button in Buttons.Children.OfType<Button>().Where(b => b != MoreButton)) button.MinWidth = side < 200 ? 0 : 112;
        };
        AutomationProperties.SetName(MoreButton, Strings.T("More"));
        ToolTipService.SetToolTip(MoreButton, Strings.T("More"));
        ViewModel.Redrawn += Draw;
        Draw();
        // Followed or unfollowed from a menu: the button says so.
        Loaded += (_, _) => MediaMenus.SavedChanged += OnSavedChanged;
        Unloaded += (_, _) => MediaMenus.SavedChanged -= OnSavedChanged;
    }

    private void OnSavedChanged(MediaItem item, bool saved)
    {
        if (item is MediaItem.ArtistItem) Draw();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string id) return;
        await ViewModel.LoadAsync(id);
        Draw();
    }

    /// <summary>Everything that follows the services as they arrive: the numbers, the switcher, Follow, the lists.</summary>
    private void Draw()
    {
        var hub = ViewModel.Hub;
        Loading.IsActive = hub is not null && hub.IsLoadingAny && hub.LoadedServices.Count == 0;
        Loading.Visibility = Loading.IsActive ? Visibility.Visible : Visibility.Collapsed;

        StatsPanel.Children.Clear();
        foreach (var stat in ViewModel.Stats)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(BrandMarks.For(stat.Service, 14));
            var text = ArtistViewModel.StatText(stat);
            row.Children.Add(new TextBlock { Text = text, Style = PageParts.Style("SecondaryBodyTextStyle"), VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(row, $"{stat.Service.DisplayName()}: {text}");
            StatsPanel.Children.Add(row);
        }

        DrawSwitcher(hub);
        FollowHost.Content = FollowButton();
        MoreButton.Visibility = ViewModel.Artist is null ? Visibility.Collapsed : Visibility.Visible;

        var songs = ViewModel.Songs;
        TopSongsHeader.Visibility = songs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        MoreSongs.Visibility = songs.Count > 10 ? Visibility.Visible : Visibility.Collapsed;
        MoreSongs.Content = ViewModel.ShowsAllSongs ? Strings.T("Show Less") : Strings.T("Show More");
        TopSongs.Context = ViewModel.Context;
        TopSongs.Rows = ViewModel.TopTracks;
        ShelfHost.Children.Clear();
        foreach (var shelf in ViewModel.Shelves) ShelfHost.Children.Add(new ShelfView { Context = ViewModel.Context, Shelf = shelf });
    }

    /// <summary>All, then each service that has the artist (still loading ones dimmed): shows that service's music.</summary>
    private void DrawSwitcher(ArtistHub? hub)
    {
        Switcher.Children.Clear();
        var services = hub?.SwitcherServices ?? [];
        Switcher.Visibility = services.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (services.Count < 2) return;
        var current = ViewModel.EffectiveSource;
        Switcher.Children.Add(ServiceChip.Make(Strings.T("All"), null, current is null, loading: false, "ArtistSource-all", () => Choose(null)));
        foreach (var service in services)
        {
            var chip = ServiceChip.Make(service.DisplayName(), service, current == service, hub!.Detail(service) is null, "ArtistSource-" + service.RawValue(), () => Choose(service));
            chip.IsEnabled = hub.Detail(service) is not null;
            Switcher.Children.Add(chip);
        }
    }

    private void Choose(ProviderId? service)
    {
        if (ViewModel.EffectiveSource != service) ViewModel.Choose(service);
    }

    /// <summary>One service: Follow / Following. All: a menu with each service the listener can follow on.</summary>
    private FrameworkElement? FollowButton()
    {
        var hub = ViewModel.Hub;
        var services = ViewModel.FollowServices;
        if (hub is null || services.Count == 0) return null;
        if (services.Count == 1)
        {
            var service = services[0];
            var followed = hub.IsFollowed(service) == true;
            var button = new Button { MinWidth = 112, Content = Label(followed ? MediaMenus.FollowingGlyph : MediaMenus.FollowGlyph, followed ? Strings.T("Following") : Strings.T("Follow")) };
            AutomationProperties.SetAutomationId(button, "ArtistFollow");
            AutomationProperties.SetName(button, $"{(followed ? Strings.T("Following") : Strings.T("Follow"))}, {service.DisplayName()}");
            ToolTipService.SetToolTip(button, followed ? Strings.F("Unfollow on {0}", service.DisplayName()) : Strings.F("Follow on {0}", service.DisplayName()));
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                await hub.ToggleFollowAsync(service);
                button.IsEnabled = true;
            };
            return button;
        }
        var all = services.All(s => hub.IsFollowed(s) == true);
        var menu = new MenuFlyout();
        foreach (var service in services)
        {
            var followed = hub.IsFollowed(service) == true;
            var item = new MenuFlyoutItem
            {
                Text = followed ? Strings.F("Unfollow on {0}", service.DisplayName()) : Strings.F("Follow on {0}", service.DisplayName()),
                Icon = new FontIcon { Glyph = followed ? MediaMenus.UnfollowGlyph : MediaMenus.FollowGlyph },
            };
            AutomationProperties.SetAutomationId(item, (followed ? "ArtistUnfollow-" : "ArtistFollow-") + service.RawValue());
            item.Click += async (_, _) => await hub.ToggleFollowAsync(service);
            menu.Items.Add(item);
        }
        var drop = new DropDownButton { MinWidth = 112, Flyout = menu, Content = Label(all ? MediaMenus.FollowingGlyph : MediaMenus.FollowGlyph, all ? Strings.T("Following") : Strings.T("Follow")) };
        AutomationProperties.SetAutomationId(drop, "ArtistFollow");
        AutomationProperties.SetName(drop, all ? Strings.T("Following") : Strings.T("Follow"));
        return drop;
    }

    private static StackPanel Label(string glyph, string text) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = text } },
    };

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Artist is { } artist) MediaMenus.ForArtistPage(artist).ShowAt(MoreButton);
    }

    private void MoreSongs_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ShowsAllSongs = !ViewModel.ShowsAllSongs;
        Draw();
    }
}
