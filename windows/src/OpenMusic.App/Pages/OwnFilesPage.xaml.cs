using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Windows.ApplicationModel.DataTransfer;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;
using Format = OpenMusic.App.ViewModels.Format;

namespace OpenMusic.App.Pages;

/// <summary>
/// Your Files: the listener's own music files. Songs (the last added first), albums, artists, and the folders they come from
/// with what was not taken (OwnFilesPage.Folders.cs). Files and folders come in by button or by dropping them anywhere here.
/// Sorting and grouping run off the UI thread; while files are read the lists follow every second or so.
/// </summary>
public sealed partial class OwnFilesPage : Page, IFindable, IRefreshable
{
    private enum View { Songs, Albums, Artists, Folders }
    private enum Only { All, Unsure, Nameless }

    private static AppServices S => App.Services;
    private static OwnFiles Own => App.Services.Own;

    private readonly StackPanel _header = new();
    private readonly Border _songsHeader = new() { Padding = new Thickness(8, 20, 8, 8) }, _cardsHeader = new() { Padding = new Thickness(0, 20, 0, 16) };
    private readonly TextBlock _summary = Secondary("");
    private readonly FlowPanel _actions = new() { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _play, _shuffle;
    private readonly StackPanel _empty = new() { Spacing = 8, Margin = new Thickness(0, 24, 0, 0) };
    private readonly Button _music;
    private readonly Border _reading = new() { Style = Ui.Style("OpenMusicCardStyle"), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _readingText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _readingBar = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly InfoBar _result = new() { Margin = new Thickness(0, 14, 0, 0) };
    private readonly Grid _tools = new() { ColumnSpacing = 8, Margin = new Thickness(0, 14, 0, 0) };
    private readonly SelectorBar _views = new() { Margin = new Thickness(-12, 0, 0, 0) };
    private readonly TextBox _find = new() { MinWidth = 140, MaxWidth = 240, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _filters = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ToggleButton _unsure, _nameless;
    private readonly TextBlock _about = Secondary("");
    private readonly TextBlock _none = new() { Style = Style("SubtitleTextBlockStyle"), Margin = new Thickness(0, 24, 0, 0), Visibility = Visibility.Collapsed };

    private View _view;
    private Only _only;
    /// <summary>The rows made so far, with the song each was made from.</summary>
    private Dictionary<string, (OwnSong Song, TrackRow Row)> _made = new(StringComparer.Ordinal);
    private ObservableCollection<TrackRow> _rows = [];
    /// <summary>What a card opens, by its id.</summary>
    private Dictionary<string, (string Title, PlaybackContext Context, IReadOnlyList<OwnSong> Songs)> _lists = [];
    private string _shownCards = "";
    private DispatcherTimerLite? _typed;

    public OwnFilesPage()
    {
        InitializeComponent();
        AutomationProperties.SetAutomationId(_header, "OwnFilesPage");
        _header.Children.Add(Title(T("Your Files")));
        _header.Children.Add(_summary);
        _play = Do(T("Play"), MediaMenus.PlayGlyph, "OwnPlay", () => PlayAll(shuffled: false), accent: true);
        _shuffle = Do(T("Shuffle"), MediaMenus.ShuffleGlyph, "OwnShuffle", () => PlayAll(shuffled: true));
        _music = Do(T("Your Music Folder"), "\uE8D6", "OwnMusicFolder", () => _ = AddAsync(OwnFiles.MusicFolder is { } path ? [path] : []));
        foreach (var part in new[] { _play, _shuffle, Do(T("Add Files…"), "\uE8E5", "OwnAddFiles", async () => await AddAsync(await OwnFiles.PickFilesAsync())),
            Do(T("Add Folder…"), "\uE8F4", "OwnAddFolder", async () => await AddAsync(await OwnFiles.PickFolderAsync() is { } path ? [path] : [])), _music }) _actions.Children.Add(part);

        _empty.Children.Add(new FontIcon { Glyph = BrandMarks.YourFilesGlyph, FontSize = 40, HorizontalAlignment = HorizontalAlignment.Left }.Colored("TextFillColorTertiaryBrush"));
        _empty.Children.Add(new TextBlock { Text = T("Music files from this device, next to your music services."), Style = Style("SubtitleTextBlockStyle"), TextWrapping = TextWrapping.Wrap });
        _empty.Children.Add(Secondary(T("Drop music files or folders here")));
        _header.Children.Add(_empty);
        _header.Children.Add(_actions);

        BuildReading();
        _header.Children.Add(_reading);
        _result.Closed += (_, _) => _added = [];
        _header.Children.Add(_result);

        foreach (var (view, text) in new[] { (View.Songs, T("Songs")), (View.Albums, T("Albums")), (View.Artists, T("Artists")), (View.Folders, T("Folders")) })
        {
            var item = new SelectorBarItem { Text = text, Tag = view, IsSelected = view == View.Songs };
            AutomationProperties.SetAutomationId(item, "OwnView-" + view);
            _views.Items.Add(item);
        }
        _views.SelectionChanged += (_, _) =>
        {
            if (_views.SelectedItem?.Tag is View view && view != _view) Show(view);
        };
        _tools.ColumnDefinitions.Add(new ColumnDefinition());
        _tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tools.Children.Add(_views);
        _find.PlaceholderText = F("Find in {0}", T("Your Files"));
        AutomationProperties.SetName(_find, _find.PlaceholderText);
        AutomationProperties.SetAutomationId(_find, "OwnFind");
        _find.TextChanged += (_, _) =>
        {
            _typed?.Cancel();
            _typed = DispatcherTimerLite.After(TimeSpan.FromMilliseconds(120), RedrawNow);
        };
        Grid.SetColumn(_find, 1);
        _tools.Children.Add(_find);
        _header.Children.Add(_tools);
        _unsure = Pill("OwnToCheck", Only.Unsure);
        _nameless = Pill("OwnDetailsMissing", Only.Nameless);
        _filters.Children.Add(_unsure);
        _filters.Children.Add(_nameless);
        _header.Children.Add(_filters);
        _header.Children.Add(_about);
        _header.Children.Add(_none);
        AutomationProperties.SetLiveSetting(_readingText, AutomationLiveSetting.Polite);

        _songsHeader.Child = _header;
        SongList.Header = _songsHeader;
        SongList.Sortable = true;
        SongList.Context = OwnFiles.ContextOfAll;
        SongList.Rows = _rows;
        CardList.Header = _cardsHeader;
        FolderHeader.Padding = new Thickness(0, 20, 0, 8);
        CardFit.Attach(CardList);
        ListHelpers.AttachContextMenu(CardList, item => item is CardItem card && _lists.GetValueOrDefault(card.Item.Id) is { Context: not null } list
            ? MediaMenus.ForOwn(list.Title, list.Context, list.Songs, () => Open(list.Context)) : null);
        TakeDrops();
        Loaded += (_, _) =>
        {
            Own.Changed += Redraw;
            Own.Progressed += Progressed;
            S.Private.Changed += DrawLookup;
            Redraw();
        };
        Unloaded += (_, _) =>
        {
            Own.Changed -= Redraw;
            Own.Progressed -= Progressed;
            S.Private.Changed -= DrawLookup;
        };
    }

    /// <summary>Parameter: words to find (Search › Show All), or null.</summary>
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.NavigationMode != NavigationMode.New) return;
        if (e.Parameter is string { Length: > 0 } words)
        {
            _only = Only.All;
            Select(View.Songs);
            _find.Text = words;
        }
        else if (_find.Text.Length > 0) _find.Text = "";
    }

    /// <summary>What was added last is news only until the listener goes on.</summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e) => _result.IsOpen = false;

    /// <summary>F5: looks through the folders.</summary>
    public async Task RefreshAsync() => await CheckAsync();

    public bool Find() => _tools.Visibility == Visibility.Visible && _view != View.Folders && ListHelpers.FocusFind(_view == View.Songs ? (ListViewBase)ListHelpers.Descendant<ListView>(SongList)! : CardList, _find);

    private static Button Do(string text, string glyph, string id, Action run, bool accent = false)
    {
        var button = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = text } } } };
        if (accent) button.Style = Style("AccentButtonStyle");
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => run();
        return button;
    }

    private ToggleButton Pill(string id, Only only)
    {
        var pill = new ToggleButton { CornerRadius = new CornerRadius(16), Padding = new Thickness(14, 5, 14, 6), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(pill, id);
        pill.Click += (_, _) =>
        {
            _only = pill.IsChecked == true ? only : Only.All;
            if (_view != View.Songs) Select(View.Songs);
            RedrawNow();
        };
        return pill;
    }

    // MARK: Views

    private void Select(View view) => _views.SelectedItem = _views.Items.First(i => i.Tag is View v && v == view);

    private void Show(View view)
    {
        _view = view;
        if (view != View.Songs) _only = Only.All;
        Border to = view switch { View.Songs => _songsHeader, View.Folders => FolderHeader, _ => _cardsHeader };
        if (_header.Parent is Border from && from != to)
        {
            // The keyboard stays on the view just picked: moving the header takes it out for a moment.
            var isOnViews = XamlRoot is not null && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is DependencyObject at && ListHelpers.IsInside(at, _views);
            from.Child = null;
            to.Child = _header;
            if (isOnViews) DispatcherQueue.TryEnqueue(() => _views.SelectedItem?.Focus(FocusState.Programmatic));
        }
        SongList.Visibility = Shown(view == View.Songs);
        CardList.Visibility = Shown(view is View.Albums or View.Artists);
        FolderScroll.Visibility = Shown(view == View.Folders);
        _find.Visibility = Shown(view != View.Folders);
        RedrawNow();
    }

#if DEBUG
    internal void ShowView(string view) => Select(Enum.Parse<View>(view));
    internal void ScrollFolders(double to) => FolderScroll.ChangeView(null, to, null, true);
    internal void FindWords(string words) => _find.Text = words;
    internal void ShowRowMenu(Track track) => ListHelpers.ShowMenu(MediaMenus.ForTrack(track), _find, null);
#endif

    private static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    // MARK: Drawing

    private bool _drawing, _again;
    /// <summary>The listener asked for something else: no pause after what is being drawn.</summary>
    private bool _now;
    private TaskCompletionSource? _pause;

    /// <summary>For another view, search or filter: also while files are read it doesn't wait for the next turn.</summary>
    private void RedrawNow()
    {
        _now = true;
        Redraw();
        _pause?.TrySetResult();
    }

    /// <summary>Draws once for everything that changes until then.</summary>
    private async void Redraw()
    {
        _again = true;
        if (_drawing || !IsLoaded) return;
        _drawing = true;
        try
        {
            while (_again && IsLoaded)
            {
                _again = _now = false;
                await DrawAsync();
                // Songs come in four times a second while files are read. The lists needn't, and a long one less often still.
                if (Own.Reading is null || _now) continue;
                _pause = new TaskCompletionSource();
                await Task.WhenAny(_pause.Task, Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(1200 + _made.Count, 1200, 6000))));
                _pause = null;
            }
        }
        catch (Exception e)
        {
            Log.Error("your files: couldn't draw", e);
        }
        finally
        {
            _drawing = false;
        }
    }

    private async Task DrawAsync()
    {
        var library = Own.Library;
        var all = library.Shown.ToList();
        var (hasSongs, hasFolders) = (all.Count > 0, library.Roots.Count > 0);
        _summary.Text = hasSongs ? Format.Songs(all.Count, all.Sum(s => s.Seconds)) : "";
        _summary.Visibility = Shown(hasSongs);
        _play.Visibility = _shuffle.Visibility = Shown(hasSongs);
        _empty.Visibility = Shown(!hasSongs && !hasFolders);
        _music.Visibility = Shown(!hasSongs && !Own.HasMusicFolder && OwnFiles.MusicFolder is not null);
        _tools.Visibility = Shown(hasSongs || hasFolders);
        // Nothing to list yet, but folders to say something about.
        if (!hasSongs && hasFolders && _view != View.Folders && Own.Reading is null) Select(View.Folders);
        else if (!hasSongs && !hasFolders && _view != View.Songs) Select(View.Songs);
        DrawReading();

        var unsure = all.Where(IsUnsure).ToList();
        var nameless = all.Where(IsNameless).ToList();
        if (_only == Only.Unsure && unsure.Count == 0 || _only == Only.Nameless && nameless.Count == 0) _only = Only.All;
        Fill(_unsure, T("To Check"), unsure.Count, _only == Only.Unsure);
        Fill(_nameless, T("Details Missing"), nameless.Count, _only == Only.Nameless);
        _filters.Visibility = Shown(_view == View.Songs && unsure.Count + nameless.Count > 0);
        _about.Text = _only switch
        {
            Only.Unsure => T("Songless isn't sure about these. Choose the right match, or leave them as they are."),
            Only.Nameless => T("The file doesn't say who the artist is, so Songless doesn't look for a match by itself."),
            _ => "",
        };
        _about.Visibility = Shown(_about.Text.Length > 0 && _view == View.Songs);
        if (_view == View.Folders)
        {
            _none.Visibility = Visibility.Collapsed;
            await DrawFoldersAsync(all);
            return;
        }

        var words = _find.Text.Trim();
        HashSet<string>? found = words.Length == 0 ? null : [.. library.Search(words).Select(s => s.Id)];
        var count = _view == View.Songs ? await DrawSongsAsync(_only switch { Only.Unsure => unsure, Only.Nameless => nameless, _ => all }, found) : await DrawCardsAsync(all, found, _view == View.Artists);
        _none.Text = T("No results");
        _none.Visibility = Shown(count == 0 && hasSongs);

        static void Fill(ToggleButton pill, string text, int count, bool isOn)
        {
            pill.Content = $"{text} · {count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)}";
            pill.Visibility = Shown(count > 0);
            pill.IsChecked = isOn;
        }
    }

    private static bool IsUnsure(OwnSong song) => song.Link is null && song.Maybe.Count > 0;
    private static bool IsNameless(OwnSong song) => song.Link is null && !song.ShownArtists.Any(a => a.Trim().Length > 0);

    /// <summary>So many changes at once and the list is made anew.</summary>
    private const int ManyChanges = 60;

    private async Task<int> DrawSongsAsync(IReadOnlyList<OwnSong> songs, HashSet<string>? found)
    {
        var made = _made;
        var (wanted, all) = await Task.Run(() =>
        {
            var rows = new List<TrackRow>(songs.Count);
            var next = new Dictionary<string, (OwnSong, TrackRow)>(made, StringComparer.Ordinal);
            foreach (var song in OwnShelves.Sorted(songs, OwnSort.Added, OwnFiles.Culture))
            {
                if (found?.Contains(song.Id) == false) continue;
                if (!next.TryGetValue(song.Id, out var known) || !LooksTheSame(known.Item1, song)) next[song.Id] = known = (song, new TrackRow(song.Track, 0));
                rows.Add(known.Item2);
            }
            return (rows, next);
        });
        _made = all;
        if (wanted.Count == _rows.Count && wanted.SequenceEqual(_rows)) return wanted.Count;
        var here = wanted.ToHashSet();
        var gone = _rows.Count(r => !here.Contains(r));
        if (_rows.Count > 0 && gone + wanted.Count - (_rows.Count - gone) <= ManyChanges)
            Core.Support.ListSync.Apply(_rows, wanted, r => r.Track.Id, r => r.Track.Id, ReferenceEquals, (r, _) => r);
        else SongList.Replace(_rows = new ObservableCollection<TrackRow>(wanted));
        return wanted.Count;
    }

    private static bool LooksTheSame(OwnSong a, OwnSong b) => ReferenceEquals(a, b)
        || a.ShownTitle == b.ShownTitle && a.Album == b.Album && a.Seconds == b.Seconds && a.Link?.Song?.Id == b.Link?.Song?.Id && a.ShownArtists.SequenceEqual(b.ShownArtists);

    private async Task<int> DrawCardsAsync(IReadOnlyList<OwnSong> songs, HashSet<string>? found, bool artists)
    {
        var (cards, lists) = await Task.Run(() =>
        {
            var lists = new Dictionary<string, (string, PlaybackContext, IReadOnlyList<OwnSong>)>(StringComparer.Ordinal);
            var cards = new List<CardItem>();
            if (artists)
                foreach (var artist in OwnShelves.Artists(songs, OwnFiles.Culture).Where(a => IsFound(a.Songs)))
                {
                    var card = new CardItem(MediaItem.Of(new Artist { Provider = ProviderId.Local, ProviderID = artist.Key, Name = artist.Name, Artwork = CoverOf(artist.Songs) }), Format.SongCount(artist.Songs.Count));
                    lists[card.Item.Id] = (artist.Name, OwnFiles.ContextOf(artist), artist.Songs);
                    cards.Add(card);
                }
            else
                foreach (var album in OwnShelves.Albums(songs, OwnFiles.Culture).Where(a => IsFound(a.Songs)))
                {
                    var card = new CardItem(MediaItem.Of(new Album { Provider = ProviderId.Local, ProviderID = album.Key, Title = album.Title, Artists = [new ArtistRef(null, album.Artist)], Artwork = CoverOf(album.Songs) }), album.Artist);
                    lists[card.Item.Id] = (album.Title, OwnFiles.ContextOf(album), album.Songs);
                    cards.Add(card);
                }
            return (cards, lists);
        });
        _lists = lists;
        // The same cards: nothing to redraw, and the place in the grid stays.
        var shown = string.Join('\n', cards.Select(c => $"{c.Item.Id}|{c.Title}|{c.Subtitle}|{c.Artwork}"));
        if (shown == _shownCards && CardList.ItemsSource is not null) return cards.Count;
        _shownCards = shown;
        ListHelpers.KeepScroll(CardList, () => CardList.ItemsSource = cards);
        return cards.Count;

        bool IsFound(IReadOnlyList<OwnSong> songs) => found is null || songs.Any(s => found.Contains(s.Id));
    }

    /// <summary>The first song's with a cover of its own, else the first one's.</summary>
    internal static Artwork? CoverOf(IReadOnlyList<OwnSong> songs) => (songs.FirstOrDefault(s => s.Cover is not null) ?? songs.FirstOrDefault(s => s.Link?.Song?.Artwork is not null) ?? songs[0]).Track.Artwork;

    private void CardList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CardItem card && _lists.GetValueOrDefault(card.Item.Id) is { Context: { } context }) Open(context);
    }

    private static void Open(PlaybackContext context) => ShellPage.Current.Navigate("ownlist", context.Id);

    private void PlayAll(bool shuffled)
    {
        var tracks = SongList.SortedTracks is { } sorted && _view == View.Songs ? sorted : _view == View.Songs && _rows.Count > 0 ? [.. _rows.Select(r => r.Track)] : Own.SongsOf(OwnFiles.ContextId);
        if (tracks.Count > 0) S.Player.Play(tracks, shuffled: shuffled, context: OwnFiles.ContextOfAll);
    }

    // MARK: Adding

    private bool _isAdding;
    private IReadOnlyList<Track> _added = [];

    /// <summary>Adds files and folders and says what came of it.</summary>
    internal async Task AddAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var known = Own.Library.Roots.Count;
        var report = await RunAsync(() => Own.AddAsync(paths));
        if (report is null) return;
        if (report is { Added.Count: 0, Refused: 0, IsFull: false, WasStopped: false })
        {
            // One folder that was there already is another matter than songs that were.
            var text = report.Seen == 0 && report.There > 0 && Own.Library.Roots.Count == known ? T("This folder is already in Your Files.")
                : report.There + report.Seen > 0 ? T("Nothing new: these songs are already in Your Files.") : T("No music in this folder.");
            Say(text, InfoBarSeverity.Informational, []);
        }
        else SayWhat(report);
    }

    internal async Task CheckAsync()
    {
        if (Own.Library.Roots.Count == 0) return;
        if (await RunAsync(Own.CheckAsync) is { Added.Count: > 0 } report) SayWhat(report);
    }

    private async Task<OwnFiles.Report?> RunAsync(Func<Task<OwnFiles.Report>> run)
    {
        _isAdding = true;
        _result.IsOpen = false;
        try
        {
            return await run();
        }
        catch (Exception e)
        {
            Log.Error("your files: adding", e);
            return null;
        }
        finally
        {
            _isAdding = false;
            Redraw();
        }
    }

    private void SayWhat(OwnFiles.Report report)
    {
        var parts = new List<string>();
        if (report.Added.Count > 0 || report is { Refused: 0, IsFull: false }) parts.Add(F("{0} songs added", Count(report.Added.Count)));
        if (report.Refused > 0) parts.Add(F("{0} files not added", Count(report.Refused)));
        if (report.IsFull) parts.Add(T("Your Files holds 20,000 songs at most."));
        Say(string.Join(" · ", parts), report.IsFull || report.Added.Count == 0 ? InfoBarSeverity.Warning : report.Refused > 0 ? InfoBarSeverity.Informational : InfoBarSeverity.Success,
            [.. report.Added.Select(Own.Library.Track).OfType<Track>()], showsRefused: report.Refused > 0);
    }

    private void Say(string text, InfoBarSeverity severity, IReadOnlyList<Track> added, bool showsRefused = false)
    {
        _added = added;
        _result.Message = text;
        _result.Severity = severity;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        if (added.Count > 0)
        {
            var add = new DropDownButton { Content = T("Add to Playlist") };
            AutomationProperties.SetAutomationId(add, "OwnResultPlaylist");
            var menu = new MenuFlyout();
            menu.Opening += (_, _) => MediaMenus.FillPlaylists(menu, _added);
            add.Flyout = menu;
            buttons.Children.Add(add);
        }
        if (showsRefused)
        {
            var which = new Button { Content = T("Not Added") };
            AutomationProperties.SetAutomationId(which, "OwnResultRefused");
            which.Click += (_, _) => Select(View.Folders);
            buttons.Children.Add(which);
        }
        _result.Content = buttons.Children.Count > 0 ? buttons : null;
        _result.IsOpen = true;
    }

    private void TakeDrops()
    {
        Body.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = T("Your Files");
        };
        Body.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var hold = e.GetDeferral();
            IReadOnlyList<string> paths;
            try { paths = [.. (await e.DataView.GetStorageItemsAsync()).Select(i => i.Path).Where(p => p.Length > 0)]; }
            finally { hold.Complete(); }
            await AddAsync(paths);
        };
    }

    // MARK: Reading

    private void BuildReading()
    {
        var stop = new Button { Content = T("Cancel") };
        AutomationProperties.SetAutomationId(stop, "OwnStop");
        stop.Click += (_, _) => Own.Stop();
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _readingText, _readingBar } });
        Grid.SetColumn(stop, 1);
        grid.Children.Add(stop);
        _reading.Child = grid;
        AutomationProperties.SetName(_readingBar, T("Checking your folders…"));
    }

    private long _progressedAt;

    private void Progressed()
    {
        var now = Environment.TickCount64;
        // Every few files would be a hundred times a second.
        if (Own.Reading is { Of: > 0 } r && r.Done < r.Of && now - _progressedAt < 100) return;
        _progressedAt = now;
        DrawReading();
        if (_view == View.Folders) DrawLookup();
        if (Own.Reading is null) RedrawNow();
    }

    private void DrawReading()
    {
        // A quiet look at the folders shows only once it has files to read.
        var reading = Own.Reading is { } r && (r.ByHand || r.Of > 0) ? r : null;
        _reading.Visibility = Shown(reading is not null);
        foreach (var button in _actions.Children.OfType<Button>().Where(b => b != _play && b != _shuffle)) button.IsEnabled = !_isAdding && reading is null;
        if (reading is null) return;
        _readingText.Text = reading.Of == 0 ? T("Checking your folders…") : F("{0} of {1} read", Number(reading.Done), Number(reading.Of));
        _readingBar.IsIndeterminate = reading.Of == 0;
        _readingBar.Maximum = Math.Max(1, reading.Of);
        _readingBar.Value = reading.Done;

        static string Number(int n) => n.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
    }
}
