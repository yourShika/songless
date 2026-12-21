using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class LibraryGridPage : Page, IRefreshable, IFindable
{
    public const string Albums = "albums";
    public const string Artists = "artists";
    public const string Recent = "recent";

    private string? _kind;

    public LibraryViewModel ViewModel { get; } = new();

    public LibraryGridPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        Controls.ListHelpers.AttachContextMenu(Grid, item => item is CardItem card ? Services.MediaMenus.For(card.Item, inLibrary: true) : null);
        _tools = new LibraryTools(ViewModel);
        // Loaded again: the new cards without losing the place in the grid.
        double? place = null;
        ViewModel.PropertyChanging += (_, e) =>
        {
            if (e.PropertyName == nameof(LibraryViewModel.Cards) && ViewModel.IsSameList) place = Controls.ListHelpers.Descendant<ScrollViewer>(Grid)?.VerticalOffset;
        };
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(LibraryViewModel.Cards) || place is not { } offset) return;
            place = null;
            if (offset <= 0) return;
            Grid.UpdateLayout();
            Controls.ListHelpers.Descendant<ScrollViewer>(Grid)?.ChangeView(null, offset, null, disableAnimation: true);
        };
        HeaderPanel.Children.Add(_tools);
        // Added or removed (a card's menu, an album or artist page): the grid as the library is now, next time it shows.
        MediaMenus.SavedChanged += (item, saved) =>
        {
            if (item is MediaItem.AlbumItem or MediaItem.ArtistItem) _kind = null;
            if (_kind is null && IsLoaded && Frame?.Content == this) _ = ReloadAsync();
        };
    }

    public Task RefreshAsync() => _tools.Refresh.RunAsync();

    public bool Find() => Controls.ListHelpers.FocusFind(Grid, _tools.FindBox);

    private async Task ReloadAsync()
    {
        var kind = ContentFrameKind;
        _kind = kind;
        await ViewModel.LoadCardsAsync(kind == Artists ? LibraryKind.Artists : LibraryKind.Albums, newestFirst: kind == Recent);
    }

    /// <summary>The kind the page shows (its heading's).</summary>
    private string ContentFrameKind { get; set; } = Albums;

    private readonly LibraryTools _tools;
    private int _version = -1;
    private string? _accounts;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var kind = e.Parameter as string ?? Albums;
        var accounts = LibraryViewModel.Signature;
        if (kind == _kind && _version == App.Services.SessionVersion && accounts == _accounts)
        {
            _ = ViewModel.FreshenAsync(shown: true);
            return;
        }
        _kind = kind;
        _version = App.Services.SessionVersion;
        _accounts = accounts;
        ContentFrameKind = kind;
        Heading.Text = kind switch { Artists => Strings.T("Artists"), Recent => Strings.T("Recently Added"), _ => Strings.T("Albums") };
        _tools.Reset(Heading.Text);
        await ViewModel.LoadCardsAsync(kind == Artists ? LibraryKind.Artists : LibraryKind.Albums, newestFirst: kind == Recent);
        _ = ViewModel.FreshenAsync();
    }

    /// <summary>The cards' size at this width: as many columns as fit at 156 px or more, widened to fill the row (about
    /// Home's 172 px at most window sizes), 16 px apart.</summary>
    private double _art = 172;

    private const double Gap = 16, MinimumArt = 156, TextHeight = 72, RowGap = 24;

    private void Grid_SizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e) => Fit(e.NewSize.Width);

    private void Fit(double width)
    {
        var usable = width - Grid.Padding.Left - Grid.Padding.Right;
        if (usable <= 0) return;
        // Each cell is a card plus the 16 px gap on its right (the panel lays out whole cells, the last gap too).
        var columns = Math.Max(2, Math.Floor(usable / (MinimumArt + Gap)));
        var cell = Math.Floor(usable / columns);
        _art = cell - Gap;
        if (Grid.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            panel.ItemWidth = cell;
            panel.ItemHeight = _art + TextHeight + RowGap;
            foreach (var child in panel.Children) Size(child as GridViewItem);
        }
    }

    private void Grid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        // The panel exists only once items arrive: fit it the first time it's there.
        if (Grid.ItemsPanelRoot is ItemsWrapGrid { ItemWidth: double.NaN }) Fit(Grid.ActualWidth);
        Size(args.ItemContainer as GridViewItem);
    }

    private void Size(GridViewItem? item)
    {
        if (item?.ContentTemplateRoot is not StackPanel card || card.Children.FirstOrDefault() is not Microsoft.UI.Xaml.FrameworkElement art) return;
        card.Width = _art;
        art.Width = art.Height = _art;
        // An artist's picture stays a circle at the widened size (win-6: a fixed 86 px radius made it a rounded square).
        if (item.Content is CardItem { IsArtist: true } && art is Grid round) round.CornerRadius = new Microsoft.UI.Xaml.CornerRadius(_art / 2);
    }

    private void Grid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CardItem card) ShellPage.Current.Open(card.Item);
    }
}
