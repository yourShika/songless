using OpenMusic.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class PlaylistPage : Page, Services.IRefreshable, Services.IFindable
{
    public PlaylistViewModel ViewModel { get; } = new();

    public PlaylistPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        // Set once the header exists: the filter box goes under it, the column heads under that.
        Songs.Filterable = true;
        Songs.Sortable = true;
        // A row plays the whole playlist from there, sorted rows as sorted.
        Songs.PlayWhole = (tracks, index) => ViewModel.PlayFrom(tracks, index);
        Songs.PlaySorted = (sorted, all) => ViewModel.PlaySorted(sorted, all);
        ViewModel.SortedOrder = () => Songs.SortedTracks;
        Songs.NeedsAll += () => _ = ViewModel.LoadAllAsync();
        // Rows start at the page inset (36 px, PagePadding): 28 here plus the row's own 8; the header adds 8 to match.
        Songs.Padding = new Thickness(28, 0, 28, 24);
        SizeChanged += (_, e) => HeaderLayout.Apply(e.NewSize.Width, Cover, HeaderText, TitleText);
        Loaded += (_, _) =>
        {
            ViewModel.PlayState.Attach();
            Services.MediaMenus.SavedChanged += OnSavedChanged;
        };
        Unloaded += (_, _) =>
        {
            ViewModel.PlayState.Detach();
            ViewModel.Detach();
            Services.MediaMenus.SavedChanged -= OnSavedChanged;
        };
        // Long playlists load their next page as the list nears its end.
        Songs.NearEnd += () => _ = ViewModel.LoadMoreAsync();
        Songs.Removed += () => _ = ViewModel.ReloadAsync();
        Songs.Rows = ViewModel.Tracks;
        // Without songs (the playlist didn't load) Play and Shuffle are grey, as Flow is (win-10).
        ViewModel.Tracks.CollectionChanged += (_, _) => ShowPlayable();
        ShowPlayable();
        // win-flow: the playlist's Flow switch, after Shuffle.
        var flow = Controls.FlowToggle.Make(Songs, () => ViewModel.Context);
        Buttons.Children.Insert(2, flow);
        _refresh = new Services.RefreshButton(() => ViewModel.RefreshAsync());
        Buttons.Children.Add(_refresh.View);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaylistViewModel.Playlist))
            {
                Songs.Context = ViewModel.Context;
                Songs.Playlist = ViewModel.Playlist;
                Controls.FlowToggle.Sync(flow, Songs, ViewModel.Context);
            }
        };
    }

    private void ShowPlayable() => PlayButton.IsEnabled = ShuffleButton.IsEnabled = ViewModel.Tracks.Count > 0;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string id) return;
        await ViewModel.LoadAsync(id);
        DrawLibraryButton();
        if (ViewModel.Playlist is { } playlist)
            HeaderText.Children.Add(new Controls.CollectionDownloadRow(OpenMusic.Core.Library.KeptCollection.Of(playlist),
                () => ViewModel.Tracks.Select(r => r.Track).ToList(), () => Services.MediaMenus.AllTracksAsync(playlist)));
    }

    private readonly Services.RefreshButton _refresh;

    public Task RefreshAsync() => _refresh.RunAsync();

    public bool Find() => Songs.FocusFilter();

    private void Play_Click(object sender, RoutedEventArgs e) => ViewModel.PlayState.Press();

    private void OnSavedChanged(OpenMusic.Core.MediaItem item, bool saved)
    {
        if (ViewModel.Playlist is { } p && item.Id == OpenMusic.Core.MediaItem.Of(p).Id) DrawLibraryButton();
    }

    /// <summary>Add to Library / Remove from Library for someone else's playlist, when its service says whether it's in.</summary>
    private void DrawLibraryButton()
    {
        var item = ViewModel.Playlist is { } p ? OpenMusic.Core.MediaItem.Of(p) : null;
        var saved = item is null || !Services.MediaMenus.CanSave(item) ? null : Services.MediaMenus.IsSaved(item, Services.MediaMenus.SavedFlag(ViewModel.Playlist!.Extra));
        LibraryButton.Visibility = saved is null ? Visibility.Collapsed : Visibility.Visible;
        if (saved is not { } inLibrary) return;
        LibraryIcon.Glyph = inLibrary ? Services.MediaMenus.RemoveFromLibraryGlyph : Services.MediaMenus.AddToLibraryGlyph;
        LibraryText.Text = Services.Strings.T(inLibrary ? "Remove from Library" : "Add to Library");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LibraryButton, LibraryText.Text);
        LibraryButton.Tag = inLibrary;
    }

    private async void Library_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Playlist is not { } p || LibraryButton.Tag is not bool inLibrary) return;
        LibraryButton.IsEnabled = false;
        await Services.MediaMenus.SetSavedAsync(OpenMusic.Core.MediaItem.Of(p), !inLibrary);
        LibraryButton.IsEnabled = true;
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Playlist is { } p) Services.MediaMenus.ForPlaylist(p).ShowAt((FrameworkElement)sender);
    }
}
