using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace OpenMusic.App.Pages;

public sealed partial class SongsPage : Page, IRefreshable, IFindable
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
        // The column heads, under all of it.
        SongsList.Sortable = true;
        // An order picked in Sort and Filter is the one shown.
        _tools.SortPicked += SongsList.ClearSort;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(LibraryViewModel.Songs)) return;
            if (ViewModel.IsSameList) SongsList.Replace(ViewModel.Songs);
            else SongsList.Rows = ViewModel.Songs;
        };
        Loaded += (_, _) =>
        {
            DownloadCenter.Shared.OnlineChanged += ViewModel.ConnectionChanged;
            ViewModel.ConnectionChanged(); // it may have changed while another page was shown
        };
        Unloaded += (_, _) => DownloadCenter.Shared.OnlineChanged -= ViewModel.ConnectionChanged;
    }

    public Task RefreshAsync() => _tools.Refresh.RunAsync();

    public bool Find() => SongsList.Focus(_tools.FindBox);

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var kind = e.Parameter as string ?? Songs;
        var accounts = LibraryViewModel.Signature;
        if (kind == _kind && _version == App.Services.SessionVersion && accounts == _accounts)
        {
            _ = ViewModel.FreshenAsync(shown: true);
            return;
        }
        _kind = kind;
        _version = App.Services.SessionVersion;
        _accounts = accounts;
        Heading.Text = kind == Liked ? Strings.T("Liked Songs") : Strings.T("Songs");
        _tools.Reset(Heading.Text);
        SongsList.ClearSort();
        SongsList.Context = new PlaybackContext(kind == Liked ? PlaybackContextKind.LikedSongs : PlaybackContextKind.Library, Heading.Text);
        await ViewModel.LoadSongsAsync(kind == Liked ? LibraryKind.LikedSongs : LibraryKind.Songs);
        _ = ViewModel.FreshenAsync();
    }

    /// <summary>The songs as listed: found, and in the order picked.</summary>
    private IReadOnlyList<Track> Shown => SongsList.SortedTracks ?? ViewModel.Songs.Select(r => r.Track).ToList();

    private void Play_Click(object sender, RoutedEventArgs e) =>
        App.Services.Player.Play(Shown, shuffled: false, context: SongsList.Context);

    private void Shuffle_Click(object sender, RoutedEventArgs e) =>
        App.Services.Player.Play(Shown, shuffled: true, context: SongsList.Context);
}
