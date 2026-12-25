using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Mobile.Lists;

namespace Songless.Mobile.Pages;

/// <summary>
/// One list of the library, merged across the services, with more pages as it scrolls (LibraryListPage).
/// <para>Play, Shuffle and a tapped song take the whole list, not just the pages loaded so far: in the services' order the
/// loaded part starts at once and the later pages join the queue as they arrive; shuffled, sorted or found, every page loads
/// first. Find and a sort other than Recently Added load every page too, and the count shows once the list is
/// complete.</para>
/// </summary>
public sealed class LibraryListPage(LibraryKind kind) : Page
{
    /// <summary>Pages for each service at most: thousands of songs.</summary>
    private const int MaxPages = 50;

    private readonly List<MediaItem> _items = [];
    private readonly Dictionary<ProviderId, string> _next = [];
    private readonly Dictionary<ProviderId, int> _pages = [];
    /// <summary>Services stopped at <see cref="MaxPages"/> with pages left, and those whose last page didn't come.</summary>
    private readonly HashSet<ProviderId> _cutShort = [], _failed = [];
    private List<MediaItem> _shown = [];
    private Lazy? _list;
    private Panel? _host;
    private TextBlock? _count;
    private Control? _loadingLine;
    private Field? _field;
    private DispatcherTimer? _typing;
    private bool _loading, _loadingAll;
    private DateTimeOffset _failedAt;
    private int _sort, _editsSeen;
    private string _find = "";
    private ProviderId? _only;

    protected override string Title => kind.Name();
    protected override double TitleAfter => 120;
    protected override Control MakeBackdrop() => new ColorWash(kind.Color());

    private bool HasSongs => kind is LibraryKind.LikedSongs or LibraryKind.Songs or LibraryKind.RecentlyPlayed;
    /// <summary>The shown order isn't the services' own.</summary>
    private bool IsRearranged => _find.Length > 0 || _sort != 0;

    protected override IEnumerable<Control> Actions()
    {
        yield return Glassy.Item(_sort == 0 && _only is null ? "line.3.horizontal.decrease" : "line.3.horizontal.decrease.circle.fill", from =>
        {
            var lines = new List<MenuLine>
            {
                new(L.T("Recently Added"), null, () => Sort(0), Checked: _sort == 0),
                new(L.T(kind == LibraryKind.Artists ? "Name" : "Title"), null, () => Sort(1), Checked: _sort == 1),
            };
            if (kind is not (LibraryKind.Artists or LibraryKind.Playlists)) lines.Add(new(L.T("Artist"), null, () => Sort(2), Checked: _sort == 2));
            var services = Services;
            if (services.Count > 1)
            {
                lines.Add(MenuLine.Gap);
                lines.Add(new(L.T("All Services"), null, () => Only(null), Checked: _only is null));
                lines.AddRange(services.Select(s => new MenuLine(s.DisplayName(), null, () => Only(s), Checked: _only == s)));
            }
            if (kind is LibraryKind.LikedSongs or LibraryKind.Songs && _items.Count > 0)
            {
                lines.Add(MenuLine.Gap);
                lines.Add(new(L.T("Select Songs…"), "checkmark.circle", () => Model.ShowSheet(new SelectSongsSheet(kind.Name(), SelectedAsync))));
            }
            Menus.Show(from, lines);
        }, L.T("Sort and Filter"));
    }

    private List<ProviderId> Services => [.. _items.Select(i => i.Provider).Distinct()];
    private string Key => "library:" + kind;
    private Loader<Loaded>? _loader;

    /// <summary>Pulled down: the list as the services have it now (changed on another device).</summary>
    protected override Func<Task>? Refresher => () =>
    {
        Model.Forget(Key);
        return _loader?.RefreshAsync() ?? Task.CompletedTask;
    };

    private sealed record Loaded(List<MediaItem> Items, Dictionary<ProviderId, string> Next, List<ProviderId> Failed, int Edits);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Model.LibraryEdited += Edited;
        Model.Downloads.OnlineChanged += ConnectionChanged;
        Edited();
        ConnectionChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Model.LibraryEdited -= Edited;
        Model.Downloads.OnlineChanged -= ConnectionChanged;
        _typing?.Stop();
    }

    // MARK: Loading

    protected override void Build()
    {
        (_host, _find) = (null, "");
        Body.Children.Add(_loader = Parts.Loading(() => Model.CachedAsync(Key, LoadAsync), loaded =>
        {
            _items.Clear(); _next.Clear(); _pages.Clear(); _cutShort.Clear(); _failed.Clear();
            _items.AddRange(loaded.Items.DistinctBy(i => i.Id));
            foreach (var (id, token) in loaded.Next) _next[id] = token;
            _failed.UnionWith(loaded.Failed);
            _editsSeen = loaded.Edits;
            ApplyEdits();
            foreach (var service in Services) Finished(service);
            if (!HasSongs || kind == LibraryKind.LikedSongs) Model.NoteSaved(_items);
            return Content();
        }, Model.Cached<Loaded>(Key)));
    }

    private async Task<Loaded> LoadAsync()
    {
        await Model.ReadyAsync();
        var loaded = new Loaded([], [], [], Model.LibraryEdits.Count);
        Exception? first = null;
        var answered = false;
        foreach (var (service, asking) in Model.LibraryProviders.ToList().Select(p => (p.Id, p.LibraryAsync(kind, null))).ToList())
        {
            try
            {
                var page = await asking;
                loaded.Items.AddRange(page.Items);
                if (page.Continuation is { } more) loaded.Next[service] = more;
                answered = true;
            }
            catch (Exception e)
            {
                first ??= e;
                loaded.Failed.Add(service);
                Log.Error("library " + service.RawValue(), e);
            }
        }
        if (!answered && first is not null) throw first;
        return loaded;
    }

    private void Edited()
    {
        if (ApplyEdits() && _host is not null) Arrange();
    }

    /// <summary>Likes and what was saved here since the list loaded. True when something changed.</summary>
    private bool ApplyEdits()
    {
        var mine = Model.LibraryEdits.Skip(_editsSeen).Where(e => e.BelongsIn(kind)).ToList();
        _editsSeen = Model.LibraryEdits.Count;
        foreach (var edit in mine) edit.ApplyTo(_items);
        return mine.Count > 0;
    }

    /// <summary>One more page of a service. False when it didn't come.</summary>
    private async Task<bool> PageAsync(ProviderId service)
    {
        if (!_next.TryGetValue(service, out var token) || Model.Provider(service) is not { } provider) { _next.Remove(service); return true; }
        if (_pages.GetValueOrDefault(service, 1) >= MaxPages)
        {
            _next.Remove(service);
            _cutShort.Add(service);
            return true;
        }
        _loading = true;
        try
        {
            var page = await provider.LibraryAsync(kind, token);
            // Loaded anew meanwhile: this page belongs to the old list.
            if (_next.GetValueOrDefault(service) != token) return true;
            _failed.Remove(service);
            _pages[service] = _pages.GetValueOrDefault(service, 1) + 1;
            if (page.Continuation is { } next && next != token) _next[service] = next;
            else _next.Remove(service);
            var known = _items.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
            List<MediaItem> added = [.. page.Items.Where(i => known.Add(i.Id))];
            _items.AddRange(added);
            if (!HasSongs || kind == LibraryKind.LikedSongs) Model.NoteSaved(added);
            Finished(service);
            if (!IsRearranged && _list is not null)
            {
                _shown.AddRange(added.Where(i => _only is null || i.Provider == _only));
                _shown = OneRows(_shown);
                _list.Count = _shown.Count;
            }
            Tell();
            return true;
        }
        catch (Exception e)
        {
            Log.Error($"library {kind}, a page of {service.RawValue()}", e);
            _failed.Add(service);
            _failedAt = DateTimeOffset.UtcNow;
            return false;
        }
        finally { _loading = false; }
    }

    /// <summary>The whole of a service's liked songs is here: smart playlists and Your Music know them from now on.</summary>
    private void Finished(ProviderId service)
    {
        if (kind == LibraryKind.LikedSongs && !_next.ContainsKey(service) && !_cutShort.Contains(service) && !_failed.Contains(service))
            _ = Model.Smart.Liked.TakeAsync(service, [.. _items.Where(i => i.Provider == service).OfType<MediaItem.TrackItem>().Select(t => t.Track)]);
    }

    /// <summary>The next page, as the list scrolls to its end: first of a service that answered last time, so that one that
    /// doesn't holds up none of the others.</summary>
    private async void More()
    {
        if (_loading || _loadingAll || IsRearranged) return;
        var waiting = _next.Keys.Where(s => _only is null || s == _only).ToList();
        if (waiting.Count == 0) return;
        var service = waiting.FirstOrDefault(s => !_failed.Contains(s), waiting[0]);
        if (_failed.Contains(service) && DateTimeOffset.UtcNow - _failedAt < TimeSpan.FromSeconds(8)) return;
        await PageAsync(service);
    }

    /// <summary>Every page left of every service. A service whose page doesn't come keeps its place: the list stays without
    /// a count.</summary>
    private async Task LoadAllAsync()
    {
        while (_loading || _loadingAll) await Task.Delay(120);
        if (_next.Count == 0) return;
        _loadingAll = true;
        Tell();
        try
        {
            foreach (var service in _next.Keys.ToList())
                while (_next.ContainsKey(service))
                    if (!await PageAsync(service) && !await PageAsync(service)) break;
        }
        finally { _loadingAll = false; }
        if (IsRearranged) Arrange();
        Tell();
    }

    // MARK: The list

    private Control Content()
    {
        if (_items.Count == 0)
            return Parts.Unavailable(kind.EmptyTitle(), kind.Symbol(), L.T(kind switch
            {
                LibraryKind.LikedSongs => "Songs you like show up here.", LibraryKind.Playlists => "Playlists you make or save show up here.", _ => "Things you add to your library show up here.",
            }), kind.Color());
        _typing ??= Timer();
        _field = new Field(L.F("Find in %@", kind.Name())) { Text = _find, Padding = new Thickness(42, 9, 40, 9), Height = 42 };
        Avalonia.Input.TextInput.TextInputOptions.SetReturnKeyType(_field, Avalonia.Input.TextInput.TextInputReturnKeyType.Search);
        var clear = Ui.IconButton("xmark.circle.fill", 18, () => { _field.Text = ""; Find(); }, Look.Secondary, 42, L.T("Clear"));
        clear.At(HorizontalAlignment.Right);
        clear.IsVisible = _find.Length > 0;
        _field.TextChanged += (_, _) => { clear.IsVisible = !string.IsNullOrEmpty(_field.Text); _typing.Stop(); _typing.Start(); };
        _host = new Panel();
        Arrange();
        return Ui.Column(0, Ui.Layers(_field, Ui.Icon("magnifyingglass", 17, Look.Secondary).At(HorizontalAlignment.Left).Pad(14, 0, 0, 0), clear).Pad(Ui.Gutter, 2, Ui.Gutter, 10), _host);
    }

    private DispatcherTimer Timer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        timer.Tick += (_, _) => Find();
        return timer;
    }

    /// <summary>For screenshots.</summary>
    public void Find(string words) { if (_field is not null) _field.Text = words; Find(); }

    private void Find()
    {
        _typing?.Stop();
        var words = _field?.Text?.Trim() ?? "";
        if (words == _find) return;
        _find = words;
        Arrange();
        // What is loaded is searched at once, the rest as soon as it is here.
        if (IsRearranged) _ = LoadAllAsync();
    }

    private void Sort(int by)
    {
        _sort = by;
        ActionsChanged();
        Arrange();
        if (IsRearranged) _ = LoadAllAsync();
    }

    private void Only(ProviderId? service)
    {
        _only = service;
        ActionsChanged();
        Arrange();
    }

    private void Arrange()
    {
        _rowsOffline = null;
        Show(OneRows(Listed(_items)));
    }

    /// <summary>What is found and from the chosen service, in the chosen order.</summary>
    private List<MediaItem> Listed(List<MediaItem> items)
    {
        var words = YourMusicResults.Fold(_find);
        bool Has(string? text) => YourMusicResults.Fold(text ?? "").Contains(words, StringComparison.Ordinal);
        var list = items.Where(i => (_only is null || i.Provider == _only) && (words.Length == 0 || Has(i.Title) || Has(i.DisplayTitle) || Has(i.Subtitle)));
        var compare = StringComparer.Create(L.Culture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
        return [.. _sort switch { 1 => list.OrderBy(i => i.DisplayTitle, compare), 2 => list.OrderBy(i => i.Subtitle ?? "", compare), _ => list }];
    }

    private void Show(List<MediaItem> rows)
    {
        _shown = rows;
        if (_host is null) return;
        _host.Children.Clear();
        _host.Children.Add(Write());
        Tell();
    }

    /// <summary>A song liked on several services is one row, the Main Service's or else one that its service plays itself (the
    /// others' marks beside it); without a connection the downloaded one.</summary>
    private List<MediaItem> OneRows(List<MediaItem> list)
    {
        if (_only is not null || kind is not (LibraryKind.LikedSongs or LibraryKind.Songs) || Services.Count < 2)
        {
            _rowsOffline = null;
            return list;
        }
        // A later page leaves it: the rows before it were chosen for the connection there was then.
        _rowsOffline ??= Model.IsOffline;
        return OneRowEach(list);
    }

    /// <summary>The connection the rows were chosen for. Null: they don't depend on it.</summary>
    private bool? _rowsOffline;

    /// <summary>Another copy of a song may be its row now. Looked up off the UI thread, since the list can be thousands of songs;
    /// when no row changes, it stays as it is.</summary>
    private async void ConnectionChanged()
    {
        if (_rowsOffline is not { } before || before == Model.IsOffline || _host is null) return;
        var (items, shown) = (_items.ToList(), _shown);
        var rows = await Task.Run(() => OneRowEach(Listed(items)));
        if (shown != _shown || before == Model.IsOffline)
        {
            // A page came, or the list was arranged anew meanwhile.
            ConnectionChanged();
            return;
        }
        _rowsOffline = !before;
        if (!rows.Select(i => i.Id).SequenceEqual(shown.Select(i => i.Id))) Show(rows);
    }

    internal static List<MediaItem> OneRowEach(List<MediaItem> list)
    {
        var tracks = list.OfType<MediaItem.TrackItem>().Select(t => t.Track).ToList();
        if (tracks.Count != list.Count) return list;
        var (main, offline) = (Model.MainService, Model.IsOffline);
        return [.. SameSongs.OneRow(tracks, t => main.RowWorth(t, Model.Player.PlaysElsewhere?.Invoke(t) == true, t.IsOwn ? Model.Own.IsHere(t) : Model.Downloads.IsDownloaded(t), offline)).Select(MediaItem.Of)];
    }

    private Control Write()
    {
        var services = Services;
        var tags = services.Count > 1 && _only is null;
        _count = Ui.Text("", Style.Subheadline, Look.Secondary, FontWeight.SemiBold);
        _loadingLine = Ui.Row(6, new Spinner { Width = 13, Height = 13 }, Ui.Text(L.T("Loading the whole list…"), Style.Footnote, Look.Secondary));
        var header = Ui.Row(16, Parts.ColorTile(kind.Symbol(), kind.Color(), 72), Ui.Column(4, new Fit { Child = Ui.Text(kind.Name(), Style.LargeTitle, weight: FontWeight.Bold) },
            Ui.Row(6, [.. (_only is { } only ? [only] : services).Select(s => Parts.ServiceMark(s)), _count]), _loadingLine).Grow()).Pad(Ui.Gutter, 8, Ui.Gutter, 18);
        Control? buttons = null;
        if (HasSongs)
        {
            if (_shown.Any(i => i is MediaItem.TrackItem))
                buttons = Parts.PlayButtons(new PageTint(null), () => Model.Player.CurrentContext == Context, () => PlayAll(null), () => PlayAll(null, true)).Pad(0, 0, 0, 14);
            _list = new Lazy(_shown.Count, i => _shown[i] is MediaItem.TrackItem { Track: var track }
                ? Parts.SongRow(track, () => PlayAll(track), subtitle: track.ArtistLine, service: tags ? track.Provider : null) : Parts.MediaCard(_shown[i])) { Extent = Parts.SongRowHeight, NearEnd = More };
        }
        else if (kind == LibraryKind.Artists)
            _list = new Lazy(_shown.Count, i => Parts.ArtistCircle(((MediaItem.ArtistItem)_shown[i]).Artist, 104)) { MinCell = 104, Below = 30, Spacing = 14, LineSpacing = 22, NearEnd = More, Margin = new Thickness(Ui.Gutter, 0) };
        else
            _list = new Lazy(_shown.Count, i => _shown[i] is MediaItem.AlbumItem { Album: var album } ? Parts.ReleaseCard(album, album.ArtistLine) : Parts.MediaCard(_shown[i]))
            { MinCell = 150, Below = 48, Spacing = 16, LineSpacing = 22, NearEnd = More, Margin = new Thickness(Ui.Gutter, 0) };
        // Found nothing: said as in the big search, once the whole list has been looked through.
        _nothing = _find.Length > 0 && _shown.Count == 0
            ? Ui.Column(6, Ui.Text(L.F("No Results for “%@”", _find), Style.Title3, weight: FontWeight.SemiBold, lines: 2).Do(t => t.TextAlignment = TextAlignment.Center),
                Ui.Text(L.T("Check the spelling or try a new search."), Style.Subheadline, Look.Secondary, lines: 3).Do(t => t.TextAlignment = TextAlignment.Center)).Pad(Ui.Gutter * 2, 30, Ui.Gutter * 2, 0)
            : null;
        return Ui.Column(0, header, buttons, _nothing, _list);
    }

    private Control? _nothing;

    /// <summary>The header's two lines that change while pages come.</summary>
    private void Tell()
    {
        if (_count is null) return;
        var isWhole = _only is { } only ? !_next.ContainsKey(only) && !_cutShort.Contains(only) : _next.Count == 0 && _cutShort.Count == 0;
        _count.Text = !isWhole ? "" : L.F(kind switch
        {
            LibraryKind.Albums => "%lld albums", LibraryKind.Artists => "%lld artists", LibraryKind.Playlists => "%lld playlists", _ => "%lld songs",
        }, _shown.Count);
        _loadingLine!.IsVisible = _loadingAll;
        if (_nothing is not null) _nothing.IsVisible = !_loadingAll;
    }

    // MARK: Playing and selecting

    private PlaybackContext Context => new(kind == LibraryKind.LikedSongs ? PlaybackContextKind.LikedSongs : PlaybackContextKind.Library, kind.Name());

    internal List<Track> Songs => [.. _shown.OfType<MediaItem.TrackItem>().Select(t => t.Track)];

    private async void PlayAll(Track? from, bool shuffled = false)
    {
        if (shuffled || IsRearranged)
        {
            var ticket = Model.Player.BeginStart();
            await LoadAllAsync();
            if (!Model.Player.IsLatestStart(ticket)) return;
        }
        var list = Songs;
        var before = Model.Player.Started;
        var pagesFollow = !shuffled && !IsRearranged && _next.Keys.Any(s => _only is null || s == _only);
        Model.Play(list, Context, from is null ? null : Math.Max(0, list.FindIndex(t => t.Id == from.Id)), shuffled ? true : null, pagesFollow);
        // A song that can't play, or no connection: what played before plays on and gets none of this list.
        if (shuffled || IsRearranged || Model.Player.Started == before) return;
        // The rest of the list follows what plays, also when this page is gone.
        var (started, context, only) = (Model.Player.Started, Context, _only);
        var sent = list.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var service in _next.Keys.Where(s => only is null || s == only).ToList())
            for (var more = true; more;)
            {
                // A page the list itself asked for meanwhile counts too.
                while (_loading) await Task.Delay(120);
                if (_next.ContainsKey(service) && !await PageAsync(service)) break;
                more = _next.ContainsKey(service);
                List<Track> added = [.. _items.Where(i => i.Provider == service).OfType<MediaItem.TrackItem>().Select(t => t.Track).Where(t => sent.Add(t.Id))];
                // A song that is there from another service already plays once, as the list shows it.
                var fresh = await Task.Run(() => SameSongs.WithoutCopies(added, list, Model.IsHere));
                if (!Model.Player.Append(fresh, started, context)) return;
                list.AddRange(fresh);
            }
        Model.Player.PagesEnd(started);
    }

    /// <summary>The whole list as shown, for Select Songs: the pages left load while the sheet is open.</summary>
    private async Task<AppModel.TrackList?> SelectedAsync()
    {
        await LoadAllAsync();
        var missing = _next.Keys.Concat(_cutShort).Concat(_failed);
        return new AppModel.TrackList(Songs, Context, _only is { } only ? missing.Contains(only) : missing.Any());
    }
}
