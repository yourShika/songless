using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class AlbumPage : Page, IRefreshable
{
    public Task RefreshAsync() => ViewModel.RefreshAsync();

    public AlbumViewModel ViewModel { get; } = new();

    public AlbumPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        Songs.Numbered = true;
        Cover.Translation = new System.Numerics.Vector3(0, 0, 16);
        Cover.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
        Songs.Embedded = true;
        SizeChanged += (_, e) => HeaderLayout.Apply(e.NewSize.Width, Cover, HeaderText, TitleText);
        Loaded += (_, _) =>
        {
            ViewModel.PlayState.Attach();
            Services.MediaMenus.SavedChanged += OnSavedChanged;
        };
        Unloaded += (_, _) =>
        {
            ViewModel.PlayState.Detach();
            Services.MediaMenus.SavedChanged -= OnSavedChanged;
        };
        ViewModel.ShownChanged += ShowAlbum;
        ViewModel.ChipsChanged += DrawChips;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AlbumViewModel.Tracks)) ShowPlayable();
        };
        ShowPlayable();
    }

    /// <summary>Without songs (the album didn't load) Play and Shuffle are grey, as Flow is (win-10).</summary>
    private void ShowPlayable() => PlayButton.IsEnabled = ShuffleButton.IsEnabled = ViewModel.Tracks.Count > 0;

    private void OnSavedChanged(MediaItem item, bool saved)
    {
        if (ViewModel.Album is { } album && item.Id == MediaItem.Of(album).Id) DrawLibraryButton();
    }

    /// <summary>The copy shown: its songs, the more-by shelf, its library button.</summary>
    private void ShowAlbum()
    {
        Songs.Context = ViewModel.Context;
        Songs.Rows = ViewModel.Tracks;
        MoreBy.Shelf = ViewModel.MoreByArtist;
        MoreBy.Visibility = ViewModel.MoreByArtist is null ? Visibility.Collapsed : Visibility.Visible;
        DrawLibraryButton();
        // The download row (n of m on this PC, Keep Downloaded) for the copy shown.
        if (_downloadRow is not null) HeaderText.Children.Remove(_downloadRow);
        _downloadRow = null;
        if (ViewModel.Album is { } album)
        {
            _downloadRow = new Controls.CollectionDownloadRow(OpenMusic.Core.Library.KeptCollection.Of(album),
                () => ViewModel.Tracks.Select(r => r.Track).ToList(), () => Services.MediaMenus.AllTracksAsync(album));
            HeaderText.Children.Add(_downloadRow);
        }
    }

    private Controls.CollectionDownloadRow? _downloadRow;

    private void DrawChips()
    {
        ServiceChips.Children.Clear();
        var services = ViewModel.ChipServices;
        ServiceChips.Visibility = services.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (services.Count < 2) return;
        foreach (var service in services)
        {
            var chip = ServiceChip.Make(service.DisplayName(), service, ViewModel.Shown == service, ViewModel.Switching == service,
                "AlbumService-" + service.RawValue(), () => _ = ViewModel.SelectAsync(service));
            AutomationProperties.SetHelpText(chip, Strings.F("Shows this album from {0}", service.DisplayName()));
            ToolTipService.SetToolTip(chip, Strings.F("Shows this album from {0}", service.DisplayName()));
            ServiceChips.Children.Add(chip);
        }
    }

    /// <summary>Add to Library / Remove from Library for the copy shown, when its service says whether it's in.</summary>
    private void DrawLibraryButton()
    {
        var item = ViewModel.Album is { } album ? MediaItem.Of(album) : null;
        var saved = item is null || !Services.MediaMenus.CanSave(item) ? null : Services.MediaMenus.IsSaved(item, Services.MediaMenus.SavedFlag(ViewModel.Album!.Extra));
        LibraryButton.Visibility = saved is null ? Visibility.Collapsed : Visibility.Visible;
        if (saved is not { } inLibrary) return;
        LibraryIcon.Glyph = inLibrary ? Services.MediaMenus.RemoveFromLibraryGlyph : Services.MediaMenus.AddToLibraryGlyph;
        LibraryText.Text = inLibrary ? Strings.T("Remove from Library") : Strings.T("Add to Library");
        AutomationProperties.SetName(LibraryButton, LibraryText.Text);
        LibraryButton.Tag = inLibrary;
    }

    private async void Library_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Album is not { } album || LibraryButton.Tag is not bool inLibrary) return;
        LibraryButton.IsEnabled = false;
        await Services.MediaMenus.SetSavedAsync(MediaItem.Of(album), !inLibrary);
        LibraryButton.IsEnabled = true;
    }

    private void Play_Click(object sender, RoutedEventArgs e) => ViewModel.PlayState.Press();

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not string id) return;
        await ViewModel.LoadAsync(id);
    }

    private void Artist_Click(object sender, RoutedEventArgs e) => ViewModel.OpenArtist();

    /// <summary>The whole album description, which the page cuts at three lines.</summary>
    private async void MoreSummary_Click(object sender, RoutedEventArgs e)
    {
        var text = new TextBlock { Text = ViewModel.Summary, TextWrapping = TextWrapping.Wrap, LineHeight = 22, IsTextSelectionEnabled = true };
        var panel = new StackPanel { Spacing = 12, MaxWidth = 560 };
        panel.Children.Add(text);
        if (ViewModel.Footnote.Length > 0) panel.Children.Add(new TextBlock { Text = ViewModel.Footnote, Style = Ui.Style("OpenMusicSecondaryCaptionStyle") });
        var dialog = new ContentDialog
        {
            Title = ViewModel.Title,
            Content = new ScrollViewer { Content = panel, MaxHeight = 480 },
            CloseButtonText = Strings.T("Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        await Services.Dialogs.ShowAsync(dialog);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Album is { } album) Services.MediaMenus.ForAlbum(album).ShowAt((FrameworkElement)sender);
    }
}
