using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class SongsPage : Page
{
    public const string Songs = "songs";
    public const string Liked = "liked";

    private string? _kind;
    private int _version = -1;

    public LibraryViewModel ViewModel { get; } = new();

    private readonly LibraryTools _tools;
    private string? _accounts;

    public SongsPage()
    {
        InitializeComponent();
        OpenMusic.App.Services.Strings.Localize(this);
        // Find, Sort By and the service under the summary (they work on every service's songs at once).
        _tools = new LibraryTools(ViewModel);
        HeaderPanel.Children.Insert(2, _tools);
        // Rows start at the page inset (36 px, PagePadding): 28 here plus the row's own 8.
        SongsList.Padding = new Thickness(28, 0, 28, 24);
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibraryViewModel.Songs)) SongsList.Rows = ViewModel.Songs;
        };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var kind = e.Parameter as string ?? Songs;
        var accounts = LibraryViewModel.Signature;
        if (kind == _kind && _version == App.Services.SessionVersion && accounts == _accounts) return;
        _kind = kind;
        _version = App.Services.SessionVersion;
        _accounts = accounts;
        Heading.Text = kind == Liked ? Strings.T("Liked Songs") : Strings.T("Songs");
        _tools.Reset(Heading.Text);
        SongsList.Context = new PlaybackContext(kind == Liked ? PlaybackContextKind.LikedSongs : PlaybackContextKind.Library, Heading.Text);
        await ViewModel.LoadSongsAsync(kind == Liked ? LibraryKind.LikedSongs : LibraryKind.Songs);
        SongsList.Rows = ViewModel.Songs;
    }

    private void Play_Click(object sender, RoutedEventArgs e) =>
        App.Services.Player.Play(ViewModel.Songs.Select(r => r.Track).ToList(), shuffled: false, context: SongsList.Context);

    private void Shuffle_Click(object sender, RoutedEventArgs e) =>
        App.Services.Player.Play(ViewModel.Songs.Select(r => r.Track).ToList(), shuffled: true, context: SongsList.Context);
}
