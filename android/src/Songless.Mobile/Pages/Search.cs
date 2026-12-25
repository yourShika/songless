using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

/// <summary>Search (SearchPage.swift): the field, the last searches and the categories; suggestions while typing; then
/// the results of every service, all together or by kind.</summary>
public sealed partial class SearchPage : Page
{
    private readonly Field _field;
    private readonly Panel _content = new();
    private readonly Stack _scopes = new() { Horizontal = true, Spacing = 10 };
    private readonly ScrollViewer _scopeRow;
    private readonly Control _clear;
    private readonly DispatcherTimer _typing;
    private string _submitted = "";
    private SearchScope _scope = SearchScope.All;
    private int _ticket;
    private string? _put = "";

    protected override string Title => L.T("Search");
    protected override bool HasLargeTitle => true;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75);
    protected override IEnumerable<Control> Actions() { yield return AccountButton.Make(); }

    public SearchPage()
    {
        _field = new Field(L.T("Artists, Songs, Albums and More")) { Padding = new Thickness(42, 11, 40, 11), Height = 46 };
        Avalonia.Input.TextInput.TextInputOptions.SetReturnKeyType(_field, Avalonia.Input.TextInput.TextInputReturnKeyType.Search);
        // While typing the keyboard stays for the next words; on a search that was made the x goes back to the start.
        _clear = Ui.IconButton("xmark.circle.fill", 19, () =>
        {
            var typing = _submitted.Length == 0;
            Set("");
            _submitted = "";
            Showing();
            if (typing) _field.Focus();
            else CloseKeyboard();
        }, Look.Secondary, 44, L.T("Clear"));
        _clear.At(HorizontalAlignment.Right);
        _clear.IsVisible = false;
        _scopeRow = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _scopes, IsVisible = false, Margin = new Thickness(0, 12, 0, 0) };
        _scopes.Margin = new Thickness(Ui.Gutter, 0);
        _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _typing.Tick += (_, _) => { _typing.Stop(); Suggest(); };
        _field.TextChanged += (_, _) =>
        {
            _clear.IsVisible = !string.IsNullOrEmpty(_field.Text);
            // The event comes later, so what was put there is known by its words.
            if ((_field.Text ?? "") == _put) return;
            _put = null;
            _submitted = "";
            _typing.Stop();
            if (string.IsNullOrWhiteSpace(_field.Text)) Showing();
            else _typing.Start();
        };
        _field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Submit(_field.Text); } };
    }

    private void Set(string text)
    {
        _put = text;
        _field.Text = text;
        _field.CaretIndex = text.Length;
        _clear.IsVisible = text.Length > 0;
    }

    protected override void Build()
    {
        Detach(_field); Detach(_clear); Detach(_content); Detach(_scopeRow);
        Body.Children.Add(Ui.Layers(_field, Ui.Icon("magnifyingglass", 18, Look.Secondary).At(HorizontalAlignment.Left).Pad(14, 0, 0, 0), _clear).PadX(Ui.Gutter));
        Body.Children.Add(_scopeRow);
        Body.Children.Add(_content);
        Showing();
    }

    private int _version = AppModel.Current.MainServiceVersion;

    /// <summary>Another Main Service: the results and categories are other ones now.</summary>
    private void Again()
    {
        if (_version == Model.MainServiceVersion) return;
        _version = Model.MainServiceVersion;
        Showing();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Model.MainServiceChanged += Again;
        Again();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Model.MainServiceChanged -= Again;
    }

    private static void Detach(Control control) => (control.Parent as Panel)?.Children.Remove(control);

    private void Put(Control view)
    {
        _content.Children.Clear();
        _content.Children.Add(view);
    }

    /// <summary>For screenshots.</summary>
    public void Submit(string? text, SearchScope scope = SearchScope.All)
    {
        if (text?.Trim() is not { Length: > 0 } query) return;
        _typing.Stop();
        // A pasted link opens what it leads to.
        if (Uri.TryCreate(query, UriKind.Absolute, out var url) && ServiceLink.Parse(url) is { } link) { Set(""); Showing(); Model.Open(link); return; }
        Set(query);
        (_submitted, _scope) = (query, scope);
        Model.RememberSearch(query);
        CloseKeyboard();
        Showing();
    }

    /// <summary>Back to the start: no words, no results, no keyboard.</summary>
    public void Reset()
    {
        _typing.Stop();
        Set("");
        _submitted = "";
        CloseKeyboard();
        Showing();
    }

    private void CloseKeyboard() => TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);

    private void Showing()
    {
        _ticket++;
        _scopeRow.IsVisible = _submitted.Length > 0;
        if (_submitted.Length == 0) { Put(Start()); return; }
        _scopes.Children.Clear();
        foreach (var (scope, name) in new[] { (SearchScope.All, "All"), (SearchScope.Songs, "Songs"), (SearchScope.Albums, "Albums"), (SearchScope.Artists, "Artists"), (SearchScope.Playlists, "Playlists") })
        {
            var on = scope == _scope && !_mine;
            _scopes.Children.Add(new Press
            {
                Shrink = 0.95, OnTap = () => { Haptics.Selection(); _scope = scope; _mine = false; Showing(); },
                Child = Ui.Rounded(Ui.Text(L.T(name), Style.Subheadline, on ? Look.OnAccent : Look.Label, FontWeight.SemiBold), on ? Look.Accent : Look.Fill, 18, new Thickness(16, 8)),
            }.Named(L.T(name)));
        }
        _scopes.Children.Add(MineChip());
        var (query, wanted) = (_submitted, _scope);
        if (_mine) { Put(Mine(query)); return; }
        // Your Files stand above everything a service says, or doesn't: loading, offline, no results.
        var own = wanted is SearchScope.All or SearchScope.Songs ? new OwnFound(query, Play) : null;
        Put(Ui.Column(0, own, Parts.Loading(() => Model.SearchAsync(query, wanted), r => (r = own?.With(r) ?? r).IsEmpty
            ? own is { IsVisible: true } ? new Panel() : Parts.Unavailable(L.F("No Results for “%@”", query), "magnifyingglass", L.T("Check the spelling or try a new search."))
            : wanted == SearchScope.All ? Top(r) : Scoped(r, wanted), Model.Cached<SearchResults>($"search:{wanted}:{query.ToLowerInvariant()}")), wanted is SearchScope.All or SearchScope.Songs ? InLyrics(query) : null));
    }

    // MARK: Before a search

    private Control Start()
    {
        var column = new Stack();
        var recent = Model.Settings.RecentSearches;
        if (recent.Count > 0)
        {
            column.Children.Add(Parts.SectionHeader(L.T("Recently Searched"), trailing: Parts.TextButton(L.T("Clear"), () => { Model.Settings.RecentSearches.Clear(); Model.Settings.Save(); Showing(); }).Center()).Pad(0, 22, 0, 4));
            foreach (var query in recent.Take(6)) column.Children.Add(WordRow("clock.arrow.circlepath", query));
        }
        var tiles = new Panel();
        column.Children.Add(tiles);
        Browse(tiles);
        return column;
    }

    private Control WordRow(string icon, string text) => new RowPress
    {
        OnTap = () => Submit(text), Height = 46,
        Child = Ui.Row(14, Ui.Icon(icon, 18, Look.Secondary), Ui.Text(text).Grow(), Ui.Icon("arrow.up.left", 15, Look.Tertiary)).PadX(Ui.Gutter),
    }.Named(text);

    private static async void Browse(Panel into)
    {
        try
        {
            var shelves = await Model.CachedAsync("explore", () => Model.ShelvesAsync(ProviderCapabilities.Home | ProviderCapabilities.Search));
            var found = shelves.Where(s => Shelves.AreCategories(s.Shelf)).SelectMany(s => s.Shelf.Items.OfType<MediaItem.PlaylistItem>().Select(p => (s.Service, p.Playlist))).Take(10).ToList();
            if (found.Count == 0) return;
            var grid = new UniformGrid { Columns = 2, ColumnSpacing = 14, RowSpacing = 14 };
            foreach (var (service, playlist) in found) grid.Children.Add(Shelves.Category(service, playlist, 100));
            into.Children.Add(Ui.Column(12, Parts.SectionHeader(L.T("Browse Categories")), grid.PadX(Ui.Gutter)).Pad(0, 24, 0, 0));
        }
        catch (Exception e) { Log.Error("categories", e); }
    }

    // MARK: While typing

    private async void Suggest()
    {
        if (_field.Text?.Trim() is not { Length: > 0 } query) return;
        var ticket = ++_ticket;
        // The listener's own files are there before anybody was asked.
        var own = new OwnFound(query, track => { CloseKeyboard(); Model.RememberSearch(query); Model.Play([track], new PlaybackContext(PlaybackContextKind.Search, query)); });
        if (own.IsVisible) Put(own);
        var found = await Model.SuggestionsAsync(query);
        if (ticket != _ticket || _submitted.Length > 0) return;
        Detach(own);
        var column = new Stack { Margin = new Thickness(0, 10, 0, 0) };
        column.Children.Add(own);
        foreach (var item in found.Items.Take(4))
            column.Children.Add(new RowPress
            {
                Height = 58, OnTap = () => { CloseKeyboard(); Model.RememberSearch(item.Title); Model.Open(item); }, OnHold = from => Menus.Show(from, item),
                Child = Ui.Row(12, new ArtworkView(item.Artwork) { CornerRadius = 6, IsCircle = item is MediaItem.ArtistItem, Width = 44, Height = 44, Placeholder = Parts.Placeholder(item) },
                    Ui.Column(1, Ui.Text(item.DisplayTitle), string.IsNullOrEmpty(item.Subtitle) ? null : Ui.Text(item.Subtitle, Style.Subheadline, Look.Secondary)).Grow()).PadX(Ui.Gutter),
            }.Named(item.Title));
        foreach (var word in found.Queries.Take(8)) column.Children.Add(WordRow("magnifyingglass", word));
        Put(column);
    }

    // MARK: Results

    private void Play(Track track) => Model.Play([track], new PlaybackContext(PlaybackContextKind.Search, _submitted));

    private Control Top(SearchResults r)
    {
        var column = new Stack { Spacing = 28, Margin = new Thickness(0, 18, 0, 0) };
        var mixed = Mixed(r);
        if (r.Top is { } top) column.Children.Add(Ui.Column(12, Parts.SectionHeader(L.T("Top Result")), TopCard(top)));
        if (r.Tracks.Count > 0)
        {
            var songs = new Stack();
            foreach (var track in r.Tracks.Take(4)) songs.Children.Add(Parts.SongRow(track, null, () => Play(track), subtitle: track.ArtistLine, service: mixed ? track.Provider : null));
            column.Children.Add(Ui.Column(6, Parts.SectionHeader(L.T("Songs"), trailing: r.Tracks.Count <= 4 ? null
                : Parts.TextButton(L.T("All Songs"), () => { _scope = SearchScope.Songs; Showing(); }).Center()), songs));
        }
        if (r.Artists.Count > 0) column.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Artists")), Parts.Carousel(r.Artists.Count, 120, 150, i => Parts.ArtistCircle(r.Artists[i]))));
        if (r.Albums.Count > 0) column.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Albums")), Parts.Carousel(r.Albums.Count, 160, 208, i => Parts.ReleaseCard(r.Albums[i], r.Albums[i].ArtistLine), 16)));
        if (r.Playlists.Count > 0) column.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Playlists")), Parts.Carousel(r.Playlists.Count, 160, 160 + Parts.CardText, i => Parts.MediaCard(MediaItem.Of(r.Playlists[i])))));
        return column;
    }

    /// <summary>Songs of more than one service, or one that several have: rows say where they are from.</summary>
    private static bool Mixed(SearchResults r) => r.Tracks.Select(t => t.Provider).Distinct().Count() > 1 || r.Tracks.Any(t => OpenMusic.Core.Library.SameSongs.AlsoOn(t).Count > 0);

    /// <summary>The best match on a wash of its own colors.</summary>
    private Control TopCard(MediaItem item)
    {
        var wash = new PaletteWash();
        Color();
        var kind = L.T(item switch { MediaItem.TrackItem => "Song", MediaItem.AlbumItem => "Album", MediaItem.ArtistItem => "Artist", _ => "Playlist" });
        var row = Ui.Row(14, new ArtworkView(item.Artwork) { IsCircle = item is MediaItem.ArtistItem, CornerRadius = 8, Width = 88, Height = 88, Placeholder = Parts.Placeholder(item) },
            Ui.Column(3, Ui.Text(item.DisplayTitle, Style.Title3, weight: FontWeight.Bold, lines: 2),
                Ui.Text(string.IsNullOrEmpty(item.Subtitle) ? kind : $"{kind} · {item.Subtitle}", Style.Subheadline, Look.Secondary)).Grow());
        row.Margin = new Thickness(14);
        return new Press
        {
            OnTap = () => { if (item is MediaItem.TrackItem t) Play(t.Track); else Model.Open(item); }, OnHold = from => Menus.Show(from, item),
            Child = new Border { CornerRadius = new CornerRadius(18), ClipToBounds = true, BorderBrush = Look.White(0.1), BorderThickness = new Thickness(0.5), Child = Ui.Layers(wash, row) },
        }.PadX(Ui.Gutter);

        async void Color()
        {
            if (ArtworkPalette.Cached(item.Artwork) is { } known) wash.Set(known, atOnce: true);
            else if (await ArtworkPalette.LoadAsync(item.Artwork) is { } palette) wash.Set(palette);
        }
    }

    private Control Scoped(SearchResults r, SearchScope scope)
    {
        var mixed = Mixed(r);
        var (count, make) = scope switch
        {
            SearchScope.Songs => (r.Tracks.Count, i => Parts.SongRow(r.Tracks[i], null, () => Play(r.Tracks[i]), subtitle: r.Tracks[i].ArtistLine, service: mixed ? r.Tracks[i].Provider : null, duration: true)),
            SearchScope.Artists => (r.Artists.Count, i => Parts.ArtistCircle(r.Artists[i], 104)),
            SearchScope.Albums => (r.Albums.Count, i => Parts.ReleaseCard(r.Albums[i], r.Albums[i].ArtistLine)),
            _ => (r.Playlists.Count, (Func<int, Control>)(i => Parts.MediaCard(MediaItem.Of(r.Playlists[i])))),
        };
        if (count == 0) return Parts.Unavailable(L.F("No Results for “%@”", _submitted), "magnifyingglass", L.T("Check the spelling or try a new search."));
        if (scope == SearchScope.Songs) return new Lazy(count, make) { Extent = 62, Margin = new Thickness(0, 10, 0, 0) };
        return new Lazy(count, make) { MinCell = scope == SearchScope.Artists ? 104 : 150, Below = scope == SearchScope.Artists ? 30 : 48, Spacing = 18, LineSpacing = 26, Margin = new Thickness(Ui.Gutter, 18, Ui.Gutter, 0) };
    }
}
