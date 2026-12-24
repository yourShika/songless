using System.Collections.ObjectModel;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Controls;

/// <summary>What the columns sort by; None is the list's own order.</summary>
public enum TrackSort { None, Title, Artist, Album, Time }

/// <summary>
/// The column heads over the rows (Title, Artist, Album, the length): a click sorts by one, a second click turns it
/// round, a third gives the list's own order back. Only the view is sorted, never the playlist; it plays in the order
/// shown, and rows drag into a new order only while the list has its own. Also the row's Play button, its links and its
/// marks, and finding in the list (Ctrl+F).
/// </summary>
public sealed partial class TrackList
{
    private bool _sortable;
    private Grid? _columns;
    private TrackSort _sort;
    private bool _descending;
    private readonly Dictionary<TrackSort, (Button Button, FontIcon Arrow)> _heads = [];

    public static string PlayName => Strings.T("Play");
    public static string DownloadedName => Strings.T("Downloaded");
    public static string LikedName => Strings.T("Liked");
    public static string PlayGlyph(bool playing) => playing ? "\uE769" : "\uE768";
    public static double RowOpacity(bool outOfReach) => outOfReach ? 0.45 : 1;
    public static Visibility Neither(bool a, bool b) => a || b ? Visibility.Collapsed : Visibility.Visible;
    /// <summary>Shown when <paramref name="value"/>, but not while <paramref name="hidden"/>.</summary>
    public static Visibility Only(bool value, bool hidden) => value && !hidden ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Column heads that sort, under the header.</summary>
    public bool Sortable
    {
        get => _sortable;
        set
        {
            _sortable = value;
            ComposeHeader();
        }
    }

    /// <summary>The rows are filtered or sorted: not simply the list as it is.</summary>
    private bool IsNarrowed => _filter.Length > 0 || _sort != TrackSort.None;

    /// <summary>Sorting began: a list still loading its later pages loads them all now, so they're sorted too.</summary>
    internal event Action? NeedsAll;

    /// <summary>Plays the list from a row when it holds more than is loaded (a service's playlist): the songs shown and
    /// where to start. Not while the list is filtered or sorted: then it plays what's shown.</summary>
    internal Action<IReadOnlyList<Track>, int>? PlayWhole { get; set; }

    /// <summary>The same while it's sorted: the songs in the order shown and where to start, to be asked once all of them
    /// are loaded, and whether they're the whole list (no filter).</summary>
    internal Action<Func<(IReadOnlyList<Track> Tracks, int? StartAt)>, bool>? PlaySorted { get; set; }

    /// <summary>The songs as the filter and the order give them now, starting with <paramref name="row"/>'s.</summary>
    private (IReadOnlyList<Track> Tracks, int? StartAt) NarrowedFrom(TrackRow row)
    {
        var tracks = Narrowed().Select(r => r.Track).ToList();
        var at = tracks.FindIndex(t => t.Id == row.Track.Id);
        return (tracks, at < 0 ? null : at);
    }

    /// <summary>Every row in the sorted order (the filter aside), for the page's Play; null in the list's own order.</summary>
    internal IReadOnlyList<Track>? SortedTracks => _sort == TrackSort.None ? null : [.. Sorted(_rows).Select(r => r.Track)];

    /// <summary>Back to the list's own order (another list, or another order picked elsewhere).</summary>
    internal void ClearSort()
    {
        if (_sort != TrackSort.None) SortBy(TrackSort.None, false);
    }

    internal void SortBy(TrackSort sort, bool descending)
    {
        _sort = sort;
        _descending = descending;
        ApplyFilter();
        if (sort != TrackSort.None) NeedsAll?.Invoke();
    }

    private IReadOnlyList<TrackRow> Sorted(IReadOnlyList<TrackRow> rows)
    {
        if (_sort == TrackSort.None) return rows;
        var text = StringComparer.Create(System.Globalization.CultureInfo.CurrentUICulture, System.Globalization.CompareOptions.IgnoreCase);
        // Songs without the value go last either way; equal ones stay in the list's order.
        var known = rows.Where(r => _sort switch
        {
            TrackSort.Title => true,
            TrackSort.Artist => r.Artist.Length > 0,
            TrackSort.Album => r.Album.Length > 0,
            _ => Length(r) > 0,
        }).ToList();
        var sorted = _sort switch
        {
            TrackSort.Title => By(r => r.Title, text),
            TrackSort.Artist => By(r => r.Artist, text),
            TrackSort.Album => By(r => r.Album, text),
            _ => By(Length, Comparer<double>.Default),
        };
        return known.Count == rows.Count ? sorted : [.. sorted, .. rows.Except(known)];

        List<TrackRow> By<TKey>(Func<TrackRow, TKey> key, IComparer<TKey> comparer) =>
            [.. _descending ? known.OrderByDescending(key, comparer) : known.OrderBy(key, comparer)];

        static double Length(TrackRow row) => App.Services.Player.KnownLengths.DisplayDuration(row.Track) ?? 0;
    }

    // MARK: Heads

    /// <summary>As wide as the rows: the same columns and spacing, inset like a row.</summary>
    private Grid MakeColumns()
    {
        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 0, 4), BorderThickness = new Thickness(0, 0, 0, 1), Style = Ui.Style("TrackColumnsStyle") };
        foreach (var width in new GridLength[] { new(40), new(3, GridUnitType.Star), new(2, GridUnitType.Star), new(56), new(32) })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        AutomationProperties.SetAutomationId(grid, "TrackColumns");
        // The artist stands under the title, so both heads stand over that column.
        var names = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        names.Children.Add(Head(TrackSort.Title, Strings.T("Title")));
        names.Children.Add(Head(TrackSort.Artist, Strings.T("Artist")));
        Add(names, 1);
        Add(Head(TrackSort.Album, Strings.T("Album")), 2);
        var time = Head(TrackSort.Time, Strings.T("Length"), "\uE823");
        time.HorizontalAlignment = HorizontalAlignment.Right;
        Add(time, 3);
        return grid;

        void Add(FrameworkElement element, int column)
        {
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
    }

    private Button Head(TrackSort sort, string name, string? glyph = null)
    {
        var arrow = new FontIcon { FontSize = 9, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement label = glyph is null
            ? new TextBlock { Text = name, Style = Ui.Style("CaptionTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis }
            : new FontIcon { Glyph = glyph, FontSize = 12 };
        // A word has its arrow after it; the clock before it, so the clock stays over the right-aligned lengths.
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        content.Children.Add(glyph is null ? label : arrow);
        content.Children.Add(glyph is null ? arrow : label);
        var button = new Button { Content = content, Style = Ui.Style("TrackColumnButtonStyle"), HorizontalAlignment = HorizontalAlignment.Left, Tag = name };
        // The word stands exactly over the rows' text: the button's own padding reaches out beside it.
        button.Margin = glyph is null ? new Thickness(-6, 0, 0, 0) : new Thickness(0, 0, -6, 0);
        AutomationProperties.SetAutomationId(button, "TrackColumn-" + sort);
        button.Click += (_, _) =>
        {
            if (_sort != sort) SortBy(sort, descending: false);
            else if (!_descending) SortBy(sort, descending: true);
            else SortBy(TrackSort.None, false);
        };
        _heads[sort] = (button, arrow);
        return button;
    }

    /// <summary>The arrow at the column sorted by, what a click does, and no heads over an empty list.</summary>
    private void UpdateColumns()
    {
        if (_columns is null) return;
        _columns.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (sort, (button, arrow)) in _heads)
        {
            var active = sort == _sort;
            arrow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            arrow.Glyph = _descending ? "\uE70D" : "\uE70E";
            var name = (string)button.Tag;
            AutomationProperties.SetName(button, !active ? name : _descending ? Strings.F("{0}, sorted descending", name) : Strings.F("{0}, sorted ascending", name));
            ToolTipService.SetToolTip(button, !active ? Strings.F("Sort by {0}", name) : _descending ? Strings.T("Back to the Original Order") : Strings.T("Reverse the Order"));
        }
    }

    private bool _applyDue;

    /// <summary>Rows were added or removed under a filter or a sort order: the view follows once for all of them, changing
    /// only what differs (the place in it and the selection stay).</summary>
    private void ApplyLater()
    {
        if (_applyDue) return;
        _applyDue = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _applyDue = false;
            if (!IsNarrowed) return;
            if (_shown is ObservableCollection<TrackRow> shown)
                OpenMusic.Core.Support.ListSync.Apply(shown, Narrowed(), r => r.Track.Id, r => r.Track.Id, ReferenceEquals, (r, _) => r);
            UpdateFlowRows();
        });
    }

    /// <summary>The same list loaded anew: its rows without losing the place in it.</summary>
    internal void Replace(IReadOnlyList<TrackRow> rows) => ListHelpers.KeepScroll(List, () => Rows = rows);

#if DEBUG
    internal IReadOnlyList<TrackRow> ShownRows => _shown;
    internal int SelectedRows => List.SelectedItems.Count;
    internal void SelectRow(int index) => List.SelectedIndex = index;
    internal void PlayRowAt(int index) => Play(_shown[index]);
    internal void DeleteSelected() => RemoveSelected(Selected);
#endif

    // MARK: Find

    /// <summary>Ctrl+F: the cursor goes to this list's Filter box. False when it has none, or it's there already.</summary>
    internal bool FocusFilter()
    {
        return _filterBox is { } box && Focus(box);
    }

    /// <summary>Focuses a find box in this list's header (its own, or the page's).</summary>
    internal bool Focus(TextBox box) => ListHelpers.FocusFind(List, box);

    // MARK: Play button and links

    private TrackRow? _hovered;

    private void Hover(TrackRow? row)
    {
        if (ReferenceEquals(_hovered, row)) return;
        if (_hovered is { } old) old.IsHovered = false;
        _hovered = row;
        if (row is not null) row.IsHovered = true;
    }

    private (TrackRow Row, long At)? _pressed;

    private void PlayRow_Click(object? sender, EventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TrackRow row }) return;
        // Used to double-clicking: a slow second click would pause what the first one started.
        var now = Environment.TickCount64;
        if (_pressed is { } last && ReferenceEquals(last.Row, row) && now - last.At < 500) return;
        _pressed = (row, now);
        Play(row);
    }

    private void Artist_Click(object? sender, EventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TrackRow row } link) return;
        var isOwn = row.Track.IsOwn;
        var artists = row.Track.Artists.Where(a => isOwn || a.Id is not null).ToList();
        if (artists.Count < 2)
        {
            _ = MediaMenus.GoToArtistAsync(row.Track);
            return;
        }
        // Several artists: which one.
        var menu = new MenuFlyout();
        foreach (var artist in artists)
        {
            var item = new MenuFlyoutItem { Text = artist.Name, Icon = new FontIcon { Glyph = MediaMenus.ArtistGlyph } };
            item.Click += (_, _) =>
            {
                if (isOwn) _ = MediaMenus.GoToArtistAsync(row.Track, artist.Name);
                else ShellPage.Current.Navigate("artist", AppServices.PageId(row.Track.Provider, artist.Id!));
            };
            menu.Items.Add(item);
        }
        menu.ShowAt(link);
    }

    private void Album_Click(object? sender, EventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrackRow row }) _ = MediaMenus.GoToAlbumAsync(row.Track);
    }
}
