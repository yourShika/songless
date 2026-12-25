using System.Collections.ObjectModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace OpenMusic.App.Controls;

public sealed partial class TrackList : UserControl
{
    private IReadOnlyList<TrackRow> _rows = [];
    private IReadOnlyList<TrackRow> _shown = [];
    private bool _numbered;
    private bool _filterable;
    private object? _pageHeader;
    private string _filter = "";
    private TextBox? _filterBox;

    /// <summary>The songs being dragged out of a list now (in-process: the pane's playlists and Playing Next take them).</summary>
    public static IReadOnlyList<Track>? Dragged { get; private set; }

    public static string ExplicitName => Strings.T("Explicit");
    public static string MoreName => Strings.T("More");

    public TrackList()
    {
        InitializeComponent();
        AutomationProperties.SetName(List, Strings.T("Songs"));
        // A UserControl doesn't apply its own Padding: it belongs to the list (and its header), so pages can inset rows.
        RegisterPropertyChangedCallback(PaddingProperty, (_, _) => List.Padding = Padding);
        ListHelpers.AttachContextMenu(List, item => item is TrackRow row ? MenuFor(row) : null);
        ListHelpers.OnNearEnd(List, () => NearEnd?.Invoke());
        WatchFlowSettings(); // win-flow
    }

    /// <summary>The playlist these rows belong to: its songs' menus offer Remove from Playlist when it's editable, and
    /// when the service can, rows can be dragged into a new order (saved on the service).</summary>
    internal Playlist? Playlist
    {
        get => _playlist;
        set
        {
            _playlist = value;
            UpdateReorder();
        }
    }

    private Playlist? _playlist;

    /// <summary>The Songless playlist these rows belong to: their menus offer Remove from Playlist, and rows can be
    /// dragged into a new order.</summary>
    internal Guid? Mix
    {
        get => _mix;
        set
        {
            _mix = value;
            UpdateReorder();
        }
    }

    private Guid? _mix;

    /// <summary>A song was removed from <see cref="Playlist"/> through its menu.</summary>
    public event Action? Removed;

    /// <summary>What playing a row plays, when it isn't these rows (History's days are lists of one long history): the
    /// songs and where to start for <c>row</c>.</summary>
    internal Func<TrackRow, (IReadOnlyList<Track> Tracks, int Index)>? PlayFrom { get; set; }

    /// <summary>A Remove action of the page's own (History's Remove from History): its label, and what it does to the
    /// rows (the selection, or the row the menu is for). Delete runs it too.</summary>
    internal (string Label, Action<IReadOnlyList<TrackRow>> Run)? RemoveRows { get; set; }

    /// <summary>Puts one row's song in another's place (Other Versions), first in its menu after the playing ones.</summary>
    internal (string Label, Action<TrackRow> Run)? ReplaceRow { get; set; }

    /// <summary>The list's own scroller came near its end (load the next page).</summary>
    public event Action? NearEnd;

    /// <summary>Album style: track numbers instead of covers, no album column.</summary>
    public bool Numbered
    {
        get => _numbered;
        set
        {
            _numbered = value;
            List.ItemTemplate = (DataTemplate)Resources[_flow ? "FlowTemplate" : value ? "NumberedTemplate" : "CoverTemplate"];
        }
    }

    /// <summary>Content above the rows. Setting it makes the list the page's (virtualized) scroller.</summary>
    public object? Header
    {
        get => _pageHeader;
        set
        {
            _pageHeader = value;
            ComposeHeader();
            ScrollViewer.SetVerticalScrollMode(List, ScrollMode.Enabled);
        }
    }

    /// <summary>Content below the rows, scrolled with them.</summary>
    public object? Footer
    {
        get => List.Footer;
        set => List.Footer = value;
    }

    /// <summary>A Filter box under the header narrows the rows to those whose title, artist or album has the text.</summary>
    public bool Filterable
    {
        get => _filterable;
        set
        {
            _filterable = value;
            ComposeHeader();
        }
    }

    private void ComposeHeader()
    {
        if (!_filterable && !_sortable)
        {
            List.Header = _pageHeader;
            return;
        }
        if (_filterBox is null && _filterable)
        {
            _filterBox = new TextBox { PlaceholderText = Strings.T("Filter the List"), Width = 240, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetName(_filterBox, Strings.T("Filter the List"));
            AutomationProperties.SetAutomationId(_filterBox, "TrackFilter");
            _filterBox.TextChanged += (_, _) =>
            {
                _filter = _filterBox.Text.Trim();
                ApplyFilter();
            };
        }
        // The page's header (a UIElement), the box below it, right-aligned like a toolbar, and the column heads. One panel
        // for good: the parts are put in as the page asks for them. The header leaves the list first: an element has one
        // parent.
        if (_headerParts is null)
        {
            List.Header = null;
            _headerParts = new StackPanel();
        }
        else _headerParts.Children.Clear();
        if (_pageHeader is UIElement element) _headerParts.Children.Add(element);
        if (_filterBox is not null) _headerParts.Children.Add(_filterBox);
        if (_sortable) _headerParts.Children.Add(_columns ??= MakeColumns());
        List.Header ??= _headerParts;
    }

    private StackPanel? _headerParts;

    /// <summary>Lists inside a page's own scroller don't scroll themselves.</summary>
    public bool Embedded
    {
        set
        {
            ScrollViewer.SetVerticalScrollMode(List, value ? ScrollMode.Disabled : ScrollMode.Enabled);
            ScrollViewer.SetVerticalScrollBarVisibility(List, value ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        }
    }

    /// <summary>What a song started here plays from, and which song the rows mark (<see cref="Page"/>).</summary>
    internal PlaybackContext? Context
    {
        get => _context;
        set
        {
            _context = value;
            // A playlist's page learns it after its rows.
            NowPlayingMarker.Track(_rows, Page);
        }
    }

    private PlaybackContext? _context;

    /// <summary>A search, History or Other Versions: nothing one goes back to and plays on, so the rows mark their song
    /// wherever it plays from. Set before <see cref="Rows"/>.</summary>
    internal bool MarksAnywhere { get; set; }

    private PlaybackContext? Page => MarksAnywhere ? null : _context;

    public IReadOnlyList<TrackRow> Rows
    {
        get => _rows;
        set
        {
            if (_rows is System.Collections.Specialized.INotifyCollectionChanged old) old.CollectionChanged -= Rows_CollectionChanged;
            _rows = value;
            NowPlayingMarker.Track(value, Page);
            SongMarks.Track(value);
            if (value is System.Collections.Specialized.INotifyCollectionChanged live) live.CollectionChanged += Rows_CollectionChanged;
            ApplyFilter();
        }
    }

    private void Rows_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is { } added)
        {
            NowPlayingMarker.Mark(added.OfType<TrackRow>(), Page);
            SongMarks.Mark(added.OfType<TrackRow>());
        }
        if (_rows.Count < 2) UpdateColumns();
        // A filtered or sorted view is a copy: rows loaded later (the next page) join it, a page's songs at once.
        if (IsNarrowed) ApplyLater();
        else UpdateFlowRows(); // win-flow
    }

    private void ApplyFilter()
    {
        // A list of its own while filtered or sorted, so later changes can go into it one by one (ApplyLater).
        _shown = IsNarrowed ? new ObservableCollection<TrackRow>(Narrowed()) : _rows;
        List.ItemsSource = _shown;
        UpdateColumns();
        UpdateReorder();
        UpdateFlowRows(); // win-flow
    }

    /// <summary>The rows the filter leaves, in the order sorted by.</summary>
    private List<TrackRow> Narrowed()
    {
        return Sorted(_rows).Where(r => _filter.Length == 0 || Contains(r.Title) || Contains(r.Artist) || Contains(r.Album)).ToList();

        bool Contains(string text) => text.Contains(_filter, StringComparison.CurrentCultureIgnoreCase);
    }

    /// <summary>A Songless playlist's rows reorder by dragging, while all of them show.</summary>
    private void UpdateReorder()
    {
        var reorder = (_mix is { } own && MediaMenus.TakesSongs(own) || MediaMenus.CanReorder(_playlist)) && !IsNarrowed && _rows is ObservableCollection<TrackRow>;
        List.CanReorderItems = reorder;
        List.AllowDrop = reorder;
    }

    public static Visibility Not(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>No gap before a title without the explicit mark (its column is empty then).</summary>
    public static double BadgeGap(bool explicitMark) => explicitMark ? 6 : 0;

    /// <summary>The small mark of the service a row plays from, in lists that mix services (null: none).</summary>
    public static object? ServiceMark(ProviderId? service)
    {
        if (service is not { } id) return null;
        var mark = BrandMarks.For(id, 11);
        mark.Margin = new Thickness(0, 0, 5, 0);
        ToolTipService.SetToolTip(mark, id.DisplayName());
        return mark;
    }

    /// <summary>A row's service, and the others that have the same song when the list shows it once (null: none). For one of the
    /// listener's files that isn't here: the service it plays from, or what is wrong.</summary>
    public static object? RowMarks(ProviderId? service, Track track, OwnFiles.Mark? own)
    {
        if (own is { From: { } from }) return ServiceMark(from);
        if (own is { Trouble: { } trouble })
            return new TextBlock { Text = trouble.TrimEnd('.') + (track.Artists.Count > 0 ? " ·" : ""), Margin = new Thickness(0, 0, 4, 0), MaxWidth = 260, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
        if (service is not { } id) return null;
        var also = OpenMusic.Core.Library.SameSongs.AlsoOn(track);
        return also.Count == 0 ? ServiceMark(id) : ServiceMarks([id, .. also.Where(s => s != id)]);
    }

    /// <summary>A card's service marks side by side (null: none).</summary>
    public static object? ServiceMarks(IReadOnlyList<ProviderId> services)
    {
        if (services.Count == 0) return null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(0, 0, 5, 0) };
        foreach (var id in services)
        {
            var mark = BrandMarks.For(id, 11);
            ToolTipService.SetToolTip(mark, id.DisplayName());
            AutomationProperties.SetName(mark, id.DisplayName());
            row.Children.Add(mark);
        }
        return row;
    }

    public static Visibility VisibleIfText(string text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    public static int TitleSpan(string album) => string.IsNullOrEmpty(album) ? 2 : 1;

    /// <summary>The playing row's title is semibold, beside its playing indicator.</summary>
    public static Windows.UI.Text.FontWeight Weight(bool current) => current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

    // MARK: Playing

    private void List_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source || ListHelpers.Ancestor<Button>(source) is not null) return;
        if (ListHelpers.Ancestor<ListViewItem>(source)?.Content is TrackRow row) Play(row);
    }

    private void List_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (HandleListKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Delete && Selected is { Count: > 0 } selection)
        {
            // On a button above the songs (Cancel, on the Downloads page) it isn't meant for the songs selected below.
            if (RemoveRows is not null && IsInHeader(e.OriginalSource as DependencyObject)) return;
            e.Handled = RemoveSelected(selection);
            return;
        }
        if (e.Key != VirtualKey.Enter) return;
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        var row = (focused is null ? null : ListHelpers.Ancestor<ListViewItem>(focused)?.Content as TrackRow) ?? List.SelectedItem as TrackRow;
        if (row is null) return;
        Play(row);
        e.Handled = true;
    }

    private bool IsInHeader(DependencyObject? element)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, List.Header)) return true;
        return false;
    }

    /// <summary>Delete takes the selected songs out of the list they're in, where that's the listener's to change.</summary>
    private bool RemoveSelected(IReadOnlyList<TrackRow> selection)
    {
        if (RemoveRows is { } remove) remove.Run(selection);
        else if (_mix is { } mix) MediaMenus.RemoveFromMix(selection.Select(r => r.Track).ToList(), mix, Removed);
        // A playlist on a service: as its menu's Remove from Playlist (which asks first).
        else return MediaMenus.RemoveFromPlaylist(selection.Select(r => r.Track).ToList(), _playlist, Removed);
        return true;
    }

    /// <summary>Plays the rows shown from <paramref name="row"/>, on the device that plays now. The song already playing (or
    /// paused) from this list doesn't start over: it pauses or goes on.</summary>
    private void Play(TrackRow row)
    {
        if (!Transport.ToggleIfCurrent(row.Track, Page)) PlayFromRow(row);
    }

    private void PlayFromRow(TrackRow row)
    {
        if (PlaySorted is { } sorted && _sort != TrackSort.None)
        {
            sorted(() => NarrowedFrom(row), _filter.Length == 0);
            return;
        }
        var (tracks, index) = Source(row);
        // All of a service's playlist, the pages not loaded yet too; filtered or sorted, what's shown.
        if (PlayWhole is { } whole && !IsNarrowed) whole(tracks, index);
        else App.Services.Player.Play(tracks, startAt: index, context: Context);
    }

    private (IReadOnlyList<Track> Tracks, int Index) Source(TrackRow row)
    {
        if (PlayFrom is { } from) return from(row);
        var shown = _shown.ToList();
        return (shown.Select(r => r.Track).ToList(), Math.Max(0, shown.IndexOf(row)));
    }

    // MARK: Menus

    private IReadOnlyList<TrackRow> Selected => List.SelectedItems.OfType<TrackRow>().ToList();

    /// <summary>The selection's menu when the row is one of several selected; else the song's own.</summary>
    private MenuFlyout MenuFor(TrackRow row)
    {
        var selected = Selected;
        var many = selected.Count > 1 && selected.Contains(row);
        IReadOnlyList<TrackRow> rows = many ? _shown.Where(selected.Contains).ToList() : [row];
        var menu = many
            ? MediaMenus.ForTracks(rows.Select(r => r.Track).ToList(), Context, Playlist, Removed, Mix)
            : MediaMenus.ForTrack(row.Track, () =>
            {
                var (tracks, index) = Source(row);
                return (tracks, index, Context);
            }, Playlist, Removed, Mix, PlayWhole is null ? null : () => PlayFromRow(row));
        if (ReplaceRow is { } replace && !many)
            menu.Opening += (_, _) =>
            {
                var item = new MenuFlyoutItem { Text = replace.Label, Icon = new FontIcon { Glyph = "\uE8AB" } };
                AutomationProperties.SetAutomationId(item, "MenuReplace");
                item.Click += (_, _) => replace.Run(row);
                menu.Items.Insert(Math.Min(1, menu.Items.Count), item);
            };
        if (RemoveRows is { } remove)
        {
            // After the menu filled itself (its handler was added first).
            menu.Opening += (_, _) =>
            {
                var item = new MenuFlyoutItem { Text = remove.Label, Icon = new FontIcon { Glyph = MediaMenus.RemoveGlyph } };
                AutomationProperties.SetAutomationId(item, "MenuRemoveRows");
                item.Click += (_, _) => remove.Run(rows);
                var separator = menu.Items.OfType<MenuFlyoutSeparator>().LastOrDefault();
                menu.Items.Insert(separator is null ? menu.Items.Count : menu.Items.IndexOf(separator), item);
            };
        }
        return menu;
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TrackRow row } button) return;
        ListHelpers.ShowMenu(MenuFor(row), button, null);
    }

    private void Row_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SetMoreVisible(sender, true);
        // A finger has no hover: its tap on the cover selects the row, as it did.
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) Hover((sender as FrameworkElement)?.DataContext as TrackRow);
    }

    private void Row_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        SetMoreVisible(sender, false);
        Hover(null);
    }

    private static void SetMoreVisible(object row, bool visible)
    {
        if (row is Grid grid && grid.Children.OfType<Button>().LastOrDefault() is { } more) more.Opacity = visible ? 1 : 0;
    }

    // MARK: Dragging

    private int _dragFrom = -1;

    private void List_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var rows = e.Items.OfType<TrackRow>().ToList();
        Dragged = rows.Select(r => r.Track).ToList();
        _dragFrom = rows.Count == 1 && _rows is IList<TrackRow> list ? list.IndexOf(rows[0]) : -1;
        // Text for anything outside the app; the songs themselves travel in Dragged.
        e.Data.SetText(string.Join(Environment.NewLine, rows.Select(r => r.ToString())));
        e.Data.RequestedOperation = List.CanReorderItems ? DataPackageOperation.Move | DataPackageOperation.Copy : DataPackageOperation.Copy;
    }

    private void List_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        Dragged = null;
        var from = _dragFrom;
        _dragFrom = -1;
        // A Songless playlist reordered in place: the list moved the row; the playlist follows (and redraws).
        if (from < 0 || args.DropResult != DataPackageOperation.Move || args.Items.FirstOrDefault() is not TrackRow row) return;
        if (_rows is not IList<TrackRow> list) return;
        var to = list.IndexOf(row);
        if (to < 0 || to == from) return;
        if (_mix is { } mix) App.Services.Mixes.Move(mix, from, to);
        // A service playlist: saved there; the row goes back when that fails.
        else if (_playlist is { } playlist) _ = MoveOnServiceAsync(playlist, row, from, to, list);
    }

    private static async Task MoveOnServiceAsync(Playlist playlist, TrackRow row, int from, int to, IList<TrackRow> list)
    {
        if (await MediaMenus.MoveInPlaylistAsync(row.Track, playlist, from, to)) return;
        var now = list.IndexOf(row);
        if (now < 0 || from > list.Count - 1) return;
        if (list is ObservableCollection<TrackRow> rows) rows.Move(now, from);
    }
}
