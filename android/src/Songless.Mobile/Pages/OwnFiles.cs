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
/// Library › Your Files: the listener's own music files by song, album or artist, what is being read, and below the list the
/// folders, Look Up Online and what isn't shown. With ten thousand songs the sorting happens off the UI thread, and only the rows
/// on screen exist.
/// </summary>
public sealed class OwnFilesPage : Page
{
    private enum Shown { Songs, Albums, Artists }
    private enum Order { Added, Title, Artist, Album }
    private enum Filter { All, Unsure, Nameless }

    private sealed record Rows(List<OwnSong> Songs, List<MediaItem> Items, Dictionary<string, int> Places, int Unsure, int Nameless);

    private static OwnFiles Own => Model.Own;
    private static string FindIn => L.F("Find in %@", L.T("Your Files"));
    public static Color Color => Look.Tint("blue");

    private readonly Stack _state = new() { Margin = new Thickness(Ui.Gutter, 0) }, _end = new() { Margin = new Thickness(16, 34, 16, 0) };
    private readonly WrapPanel _chips = new() { ItemSpacing = 8, LineSpacing = 8 };
    private readonly Panel _host = new();
    private readonly DispatcherTimer _typing;
    private Rows _rows = new([], [], [], 0, 0);
    private Shown _view;
    private Order _order;
    private Filter _only;
    private string _find = "", _endShown = "", _stateShown = "";
    private Field? _field;
    private Lazy? _list;
    private TextBlock? _count, _progressText;
    private ProgressLine? _progressLine;
    private bool _wasEmpty, _arranging, _again, _anew, _showsRefused;

    protected override string Title => L.T("Your Files");
    protected override double TitleAfter => 120;
    protected override Control MakeBackdrop() => new ColorWash(Color);

    /// <param name="find">What is looked for from the start (Search › Your Files › See All).</param>
    public OwnFilesPage(string find = "")
    {
        _find = find;
        _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _typing.Tick += (_, _) => Find();
        this.While(() =>
        {
            Own.Changed += Changed;
            Own.ProgressChanged += State;
            Model.PrivacyChanged += End;
            Changed();
            State();
        }, () =>
        {
            Own.Changed -= Changed;
            Own.ProgressChanged -= State;
            Model.PrivacyChanged -= End;
            _typing.Stop();
        });
    }

    private static bool IsEmpty => Own.Library.Roots.Count == 0 && !Own.Library.All.Any(s => s.Places.Count > 0);

    protected override IEnumerable<Control> Actions()
    {
        yield return Glassy.Item("plus", from => Menus.Show(from, [.. AddLines()]), L.T("Add Files…"));
        yield return Glassy.Item(_only == Filter.All ? "line.3.horizontal.decrease" : "line.3.horizontal.decrease.circle.fill", from =>
        {
            var lines = new List<MenuLine>();
            if (_view == Shown.Songs)
                foreach (var (order, name) in new[] { (Order.Added, "Date Added"), (Order.Title, "Title"), (Order.Artist, "Artist"), (Order.Album, "Album") })
                    lines.Add(new(L.T(name), null, () => { _order = order; Arrange(anew: true); }, Checked: _order == order));
            if (lines.Count > 0) lines.Add(MenuLine.Gap);
            lines.Add(new(L.T("Select Songs…"), "checkmark.circle", () => Model.ShowSheet(new SelectSongsSheet(L.T("Your Files"), () => Task.FromResult<AppModel.TrackList?>(new(Tracks))))));
            lines.Add(new(L.T("Check Now"), "arrow.clockwise", Own.CheckNow));
            // Below thousands of songs nobody finds it by scrolling.
            lines.Add(new(L.T("Folders"), "folder", ToEnd));
            Menus.Show(from, lines);
        }, L.T("Sort and Filter"));
    }

    private void ToEnd() => Scroll.Offset = new Vector(0, Math.Max(0, Scroll.Extent.Height - Scroll.Viewport.Height));

    private static IEnumerable<MenuLine> AddLines()
    {
        yield return new(L.T("Add Folder…"), "folder.badge.plus", () => _ = Own.AddFolderAsync());
        yield return new(L.T("Add Files…"), "doc.badge.plus", () => _ = Own.AddFilesAsync());
        if (OffersMusicList) yield return new(L.T("Find Music on This Phone"), "iphone", AskForMusic);
    }

    /// <summary>The phone has a list of its music, and it isn't in yet. After a no it isn't asked for again.</summary>
    private static bool OffersMusicList => Platform.Current.HasMusicList && Own.MusicListRoot is null && (Platform.Current.MayReadMusicList || !Model.Settings.OwnMusicRefused);
    private static bool IsRefused => Own.LacksAccess || Platform.Current.HasMusicList && Own.MusicListRoot is null && !OffersMusicList;

    private static void AskForMusic()
    {
        if (Platform.Current.MayReadMusicList) Add();
        else Ask.Show(L.T("Find Music on This Phone"), L.T("Android asks next whether Songless may read the music on this phone. The files stay where they are."),
            (L.T("Continue"), false, Add), (L.T("Not Now"), false, null));

        static async void Add()
        {
            try { await Own.AddMusicListAsync(); }
            catch (Exception e) { Log.Info($"own files: the music list couldn't be read ({e.GetType().Name})"); }
            // A no shows the way to the system's settings.
            if (Shell.Current.Stack.Top is OwnFilesPage page) page.Changed();
        }
    }

    // MARK: The page

    protected override void Build()
    {
        foreach (var part in new Control[] { _state, _end, _chips, _host }) (part.Parent as Panel)?.Children.Remove(part);
        (_endShown, _stateShown, _list) = ("", "", null);
        _wasEmpty = IsEmpty;
        if (_wasEmpty)
        {
            Body.Children.Add(_state);
            Body.Children.Add(Empty());
            State();
            return;
        }
        _count = Ui.Text("", Style.Subheadline, Look.Secondary, FontWeight.SemiBold);
        Body.Children.Add(Ui.Row(16, Parts.ColorTile("folder.fill", Color, 72), Ui.Column(4, new Fit { Child = Ui.Text(L.T("Your Files"), Style.LargeTitle, weight: FontWeight.Bold) }, _count).Grow())
            .Pad(Ui.Gutter, 8, Ui.Gutter, 16));
        Body.Children.Add(_state);
        _field = new Field(FindIn) { Text = _find, Padding = new Thickness(42, 9, 40, 9), Height = 42 };
        Avalonia.Input.TextInput.TextInputOptions.SetReturnKeyType(_field, Avalonia.Input.TextInput.TextInputReturnKeyType.Search);
        var clear = Ui.IconButton("xmark.circle.fill", 18, () => { _field.Text = ""; Find(); }, Look.Secondary, 42, L.T("Clear")).At(HorizontalAlignment.Right);
        clear.IsVisible = _find.Length > 0;
        _field.TextChanged += (_, _) => { clear.IsVisible = !string.IsNullOrEmpty(_field.Text); _typing.Stop(); _typing.Start(); };
        Body.Children.Add(Ui.Layers(_field, Ui.Icon("magnifyingglass", 17, Look.Secondary).At(HorizontalAlignment.Left).Pad(14, 0, 0, 0), clear).Pad(Ui.Gutter, 2, Ui.Gutter, 12));
        Body.Children.Add(Forms.Segments([(Shown.Songs, L.T("Songs")), (Shown.Albums, L.T("Albums")), (Shown.Artists, L.T("Artists"))], _view, view =>
        {
            (_view, _only) = (view, Filter.All);
            ActionsChanged();
            Arrange(anew: true);
        }).Pad(Ui.Gutter, 0, Ui.Gutter, 12));
        Body.Children.Add(_chips.Pad(Ui.Gutter, 0, Ui.Gutter, 0));
        Body.Children.Add(_host);
        Body.Children.Add(_end);
        State();
        Arrange(anew: true);
        End();
    }

    private static Control Empty()
    {
        var buttons = new List<Control> { Parts.Button(L.T("Add Folder…"), () => _ = Own.AddFolderAsync(), icon: "folder.badge.plus"), Parts.Button(L.T("Add Files…"), () => _ = Own.AddFilesAsync(), prominent: false, icon: "doc.badge.plus") };
        if (OffersMusicList) buttons.Add(Parts.Button(L.T("Find Music on This Phone"), AskForMusic, prominent: false, icon: "iphone"));
        if (IsRefused)
        {
            buttons.Add(Ui.Text(L.T("Access to music is off. Turn it on in the system settings, or add a folder."), Style.Footnote, Look.Secondary, lines: 4).Centered());
            buttons.Add(Parts.TextButton(L.T("Open System Settings"), Platform.Current.OpenAppSettings).Center());
        }
        return Parts.Unavailable(L.T("Your Files"), "folder.fill", L.T("Music files from this device, next to your music services."), Color, [.. buttons]).Pad(20, 40, 20, 0);
    }

    private void Changed()
    {
        if (IsEmpty != _wasEmpty) { Reload(); return; }
        if (_wasEmpty)
        {
            // Access may have been refused, or given in the settings.
            Reload();
            return;
        }
        Arrange();
        End();
    }

    /// <summary>For screenshots.</summary>
    public void Find(string words) { if (_field is not null) _field.Text = words; Find(); }
    public void ShowAlbums() { _view = Shown.Albums; Reload(); }
    public void ShowEnd() => ToEnd();

    private void Find()
    {
        _typing.Stop();
        var words = _field?.Text?.Trim() ?? "";
        if (words == _find) return;
        _find = words;
        Arrange(anew: true);
    }

    // MARK: The list

    /// <summary>Sorts what is there now off the UI thread. Rows on screen that stay the same stay as they are.</summary>
    private async void Arrange(bool anew = false)
    {
        _anew |= anew;
        if (_arranging) { _again = true; return; }
        _arranging = true;
        try
        {
            do
            {
                (_again, var fresh, _anew) = (false, _anew, false);
                List<OwnSong> all = [.. Own.Library.Shown];
                var found = _find.Length == 0 ? null : Own.Library.Search(_find).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
                var (view, order, only, find, culture) = (_view, _order, _only, _find, L.Culture);
                var rows = await Task.Run(() => Sorted(all, found, view, order, only, find, culture));
                if (_again && _anew) continue;
                Put(rows, fresh);
            }
            while (_again);
        }
        catch (Exception e) { Log.Error("your files", e); }
        finally { _arranging = false; }
    }

    private static bool IsUnsure(OwnSong song) => song.Link is null && song.Maybe.Count > 0;
    private static bool IsNameless(OwnSong song) => song.Link is null && !song.ShownArtists.Any(a => a.Trim().Length > 0);

    private static Rows Sorted(List<OwnSong> all, HashSet<string>? found, Shown view, Order order, Filter only, string find, CultureInfo culture)
    {
        var compare = StringComparer.Create(culture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
        var (unsure, nameless) = (all.Count(IsUnsure), all.Count(IsNameless));
        // The last song of a filter was settled: everything shows again.
        if (only == Filter.Unsure && unsure == 0 || only == Filter.Nameless && nameless == 0) only = Filter.All;
        if (view != Shown.Songs)
        {
            var words = YourMusicResults.Fold(find);
            List<MediaItem> items = view == Shown.Albums ? [.. OwnGroups.Albums(all).OrderBy(a => a.Title, compare).Select(MediaItem.Of)] : [.. OwnGroups.Artists(all).OrderBy(a => a.Name, compare).Select(MediaItem.Of)];
            if (words.Length > 0) items.RemoveAll(i => !YourMusicResults.Fold(i.Title + "\n" + i.Subtitle).Contains(words, StringComparison.Ordinal));
            return new Rows([], items, [], unsure, nameless);
        }
        var songs = all.Where(s => (found is null || found.Contains(s.Id)) && only switch { Filter.Unsure => IsUnsure(s), Filter.Nameless => IsNameless(s), _ => true });
        List<OwnSong> rows =
        [.. order switch
        {
            Order.Title => songs.OrderBy(s => s.ShownTitle, compare),
            Order.Artist => songs.OrderBy(s => s.ShownArtists.FirstOrDefault() ?? "", compare).ThenBy(s => s.Album ?? "", compare).ThenBy(s => s.Disc ?? 0).ThenBy(s => s.Number ?? 0).ThenBy(s => s.ShownTitle, compare),
            Order.Album => songs.OrderBy(s => s.Album is null).ThenBy(s => s.Album ?? "", compare).ThenBy(s => s.Disc ?? 0).ThenBy(s => s.Number ?? 0).ThenBy(s => s.ShownTitle, compare),
            _ => songs.OrderByDescending(s => s.Added).ThenBy(s => s.Album ?? "", compare).ThenBy(s => s.Disc ?? 0).ThenBy(s => s.Number ?? 0).ThenBy(s => s.ShownTitle, compare),
        }];
        var places = new Dictionary<string, int>(rows.Count, StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++) places[rows[i].Id] = i;
        return new Rows(rows, [], places, unsure, nameless);
    }

    private void Put(Rows rows, bool anew)
    {
        var before = _rows;
        _rows = rows;
        if (_count is null || _wasEmpty) return;
        if (_only == Filter.Unsure && rows.Unsure == 0 || _only == Filter.Nameless && rows.Nameless == 0) { _only = Filter.All; ActionsChanged(); }
        Chips();
        _count.Text = _view switch
        {
            Shown.Albums => L.F("%lld albums", rows.Items.Count), Shown.Artists => L.F("%lld artists", rows.Items.Count), _ => DownloadCenter.Songs(rows.Songs.Count),
        };
        var count = _view == Shown.Songs ? rows.Songs.Count : rows.Items.Count;
        // The buttons and the hint above the rows come and go with the first song.
        if (!anew && _list is not null && _view == Shown.Songs && before.Songs.Count > 0 && count > 0)
        {
            if (before.Songs.Count == count && before.Songs.SequenceEqual(rows.Songs, ReferenceEqualityComparer.Instance)) return;
            _list.Move(count, i => i < before.Songs.Count && before.Songs[i] is var song && rows.Places.TryGetValue(song.Id, out var at) && ReferenceEquals(rows.Songs[at], song) ? at : -1);
            return;
        }
        _host.Children.Clear();
        _host.Children.Add(Write(count));
    }

    private Control Write(int count)
    {
        _list = null;
        if (count == 0)
            return _find.Length == 0 ? new Border { Height = 8 } : Ui.Column(6,
                Ui.Text(L.F("No Results for “%@”", _find), Style.Title3, weight: FontWeight.SemiBold, lines: 2).Do(t => t.TextAlignment = TextAlignment.Center),
                Ui.Text(L.T("Check the spelling or try a new search."), Style.Subheadline, Look.Secondary, lines: 3).Do(t => t.TextAlignment = TextAlignment.Center)).Pad(Ui.Gutter * 2, 30, Ui.Gutter * 2, 0);
        if (_view == Shown.Albums)
            return _list = new Lazy(count, i => Parts.ReleaseCard(((MediaItem.AlbumItem)_rows.Items[i]).Album, ((MediaItem.AlbumItem)_rows.Items[i]).Album.ArtistLine))
            { MinCell = 150, Below = 48, Spacing = 16, LineSpacing = 22, Margin = new Thickness(Ui.Gutter, 6, Ui.Gutter, 0) };
        if (_view == Shown.Artists)
            return _list = new Lazy(count, i => Parts.ArtistCircle(((MediaItem.ArtistItem)_rows.Items[i]).Artist, 104)) { MinCell = 104, Below = 30, Spacing = 14, LineSpacing = 22, Margin = new Thickness(Ui.Gutter, 6, Ui.Gutter, 0) };
        _list = new Lazy(count, Row) { Extent = Parts.SongRowHeight };
        var above = _only switch
        {
            Filter.Unsure => Ui.Text(L.T("Songless isn't sure about these. Choose the right match, or leave them as they are."), Style.Footnote, Look.Secondary, lines: 4).Pad(Ui.Gutter, 0, Ui.Gutter, 8),
            Filter.Nameless => Ui.Text(L.T("The file doesn't say who the artist is, so Songless doesn't look for a match by itself."), Style.Footnote, Look.Secondary, lines: 4).Pad(Ui.Gutter, 0, Ui.Gutter, 8),
            _ => (Control)Parts.PlayButtons(new PageTint(null), () => Model.Player.CurrentContext == OwnGroups.Context, () => Play(null), () => Play(null, true)).Pad(0, 0, 0, 14),
        };
        return Ui.Column(0, above, _list);
    }

    private Control Row(int i)
    {
        var song = _rows.Songs[i];
        var track = song.Track;
        // Under a filter a tap goes where the song is put right.
        return Parts.SongRow(track, () => { if (_only == Filter.All) Play(song); else Model.ChangeMatch(track); }, subtitle: track.ArtistLine, duration: true);
    }

    private IReadOnlyList<Track> Tracks => _view == Shown.Songs ? [.. _rows.Songs.Select(s => s.Track)] : [.. Own.Library.Shown.Select(s => s.Track)];

    private void Play(OwnSong? from, bool shuffled = false)
    {
        var tracks = Tracks;
        // What has neither a file here nor a match would only be passed over.
        if (from is null) tracks = [.. tracks.Where(t => !Own.IsLost(t))];
        if (tracks.Count == 0) return;
        var at = from is null ? (int?)null : _rows.Places.GetValueOrDefault(from.Id);
        Model.Play(tracks, OwnGroups.Context, at, shuffled ? true : null);
    }

    private void Chips()
    {
        _chips.Children.Clear();
        if (_view == Shown.Songs)
        {
            Chip(Filter.Unsure, "To Check", _rows.Unsure);
            Chip(Filter.Nameless, "Details Missing", _rows.Nameless);
        }
        _chips.Margin = new Thickness(Ui.Gutter, 0, Ui.Gutter, _chips.Children.Count > 0 ? 12 : 0);

        void Chip(Filter filter, string name, int count)
        {
            if (count == 0) return;
            var on = _only == filter;
            var text = $"{L.T(name)} ({count.ToString("N0", L.Culture)})";
            _chips.Children.Add(new Press
            {
                Shrink = 0.95, OnTap = () => { Haptics.Selection(); _only = on ? Filter.All : filter; ActionsChanged(); Arrange(anew: true); },
                Child = Ui.Rounded(Ui.Text(text, Style.Subheadline, on ? Look.OnAccent : Look.Label, FontWeight.SemiBold), on ? Look.Accent : Look.Fill, 18, new Thickness(14, 8)),
            }.Named(text));
        }
    }

    // MARK: What is being read, and what came of it

    private void State()
    {
        var (progress, run, result) = (Own.Progress, Own.Run, Own.Result);
        // While it counts only the number and the line change.
        var kind = progress is { Of: > 0 } ? "read" : progress is not null ? "list" : result is not null ? $"result{result.GetHashCode()}{_showsRefused}" : run is not null ? "run" + run.RestsUntil : "";
        if (kind != _stateShown)
        {
            _stateShown = kind;
            _state.Children.Clear();
            (_progressText, _progressLine) = (null, null);
            if (kind.Length > 0)
            {
                _state.Children.Add(new Border { Background = Forms.CardColor, CornerRadius = new CornerRadius(22), Child = progress is null && result is not null ? Came(result) : Going(progress is null) });
                _state.Children.Add(new Border { Height = 16 });
            }
        }
        if (progress is not null)
        {
            if (_progressText is not null) _progressText.Text = progress.Of == 0 ? L.T("Checking your folders…") : L.F("%lld of %lld read", progress.Read, progress.Of);
            if (_progressLine is not null) _progressLine.Value = progress.Of == 0 ? 0 : (double)progress.Read / progress.Of;
        }
        else if (result is null && run is not null)
        {
            if (_progressText is not null)
                _progressText.Text = run.RestsUntil is { } until ? L.F("A service asked for a break. Songless goes on at %@.", until.LocalDateTime.ToString("t", L.Culture)) : $"{L.T("Get Covers and Lyrics")} · {L.F("%lld of %lld", run.Done, run.Of)}";
            if (_progressLine is not null) _progressLine.Value = run.Of == 0 ? 0 : (double)run.Done / run.Of;
        }
        End();
    }

    private Control Going(bool isRun)
    {
        _progressText = Ui.Text("", Style.Subheadline, lines: 3);
        _progressLine = new ProgressLine(Look.Accent.Color);
        return Ui.Column(10, Ui.Row(10, new Spinner { Width = 16, Height = 16 }, _progressText.Grow(), Parts.TextButton(L.T("Cancel"), isRun ? Own.StopRun : Own.Cancel)), _progressLine).Pad(16, 4, 16, 14);
    }

    private Control Came(OwnResult result)
    {
        var column = Ui.Column(0);
        if (result.Added.Count > 0)
            column.Children.Add(Ui.Row(10, Ui.Icon("checkmark.circle.fill", 20, Look.Solid(Look.Tint("green"))), Ui.Text(L.F("%lld songs added", result.Added.Count), Style.Headline, lines: 2).Grow(), Close()).Pad(16, 4, 6, 0));
        if (result.IsFull) column.Children.Add(Forms.Words(OwnFiles.FullText, Look.Secondary));
        if (result.Added.Count > 0)
            column.Children.Add(Forms.Button(L.T("Add to Playlist"), () => { }, "text.badge.plus").Do(b => ((RowPress)b).OnTap = async () =>
            {
                var tracks = Own.TracksOf(result.Added);
                Menus.Show(b, await Menus.PlaylistLines(name => Model.NewMix(name, tracks), mix => Model.Add(tracks, mix.Id), _ => { }, null));
            }));
        if (result.NotAdded.Count > 0)
        {
            var refused = result.NotAdded;
            column.Children.Add(new RowPress
            {
                MinHeight = 48, OnTap = () => { _showsRefused = !_showsRefused; State(); },
                Child = Ui.Row(10, Ui.Icon("exclamationmark.triangle.fill", 18, Look.Solid(Look.Tint("orange"))), Ui.Text(L.F("%lld files not added", refused.Count), lines: 2).Grow(),
                    Ui.Icon(_showsRefused ? "chevron.down" : "chevron.right", 14, Look.Secondary), result.Added.Count == 0 ? Close() : null).Pad(16, 6, result.Added.Count == 0 ? 6 : 16, 6),
            }.Named(L.F("%lld files not added", refused.Count)));
            if (_showsRefused) column.Children.Add(new Lazy(refused.Count, i => OwnRefusedPage.Row(refused[i].Name, OwnFiles.Reason(refused[i].Why))) { Extent = OwnRefusedPage.RowHeight });
        }
        return column.Pad(0, 6, 0, 6);

        Control Close() => Ui.IconButton("xmark", 15, () => { _showsRefused = false; Own.Seen(); }, Look.Secondary, 44, L.T("Dismiss"));
    }

    // MARK: Below the list

    private void End()
    {
        if (_wasEmpty) return;
        var songs = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var root in Own.Library.Shown.SelectMany(s => s.Places.Select(p => p.Root).Distinct())) songs[root] = songs.GetValueOrDefault(root) + 1;
        var roots = Own.Library.Roots.Where(r => r.Kind != OwnRoot.File).ToList();
        var (hidden, refused, isPrivate) = (Own.Library.Hidden.Count(), Own.Library.Refused.Count, Model.IsPrivateNow);
        var runs = Own.Run is not null;
        // Written anew only when it says something else, so that a switch isn't taken away while it slides.
        var now = string.Join('|', roots.Select(r => $"{r.Id}:{songs.GetValueOrDefault(r.Id)}:{Own.IsReachable(r)}")) + $"|{hidden}|{refused}|{isPrivate}|{runs}|{Own.IsChecking}|{Model.Settings.OwnLookup}|{IsRefused}|{OffersMusicList}|{L.Culture.Name}|{Look.IsDark}";
        if (now == _endShown) return;
        _endShown = now;
        _end.Children.Clear();
        Forms.Section(_end, L.T("Folders"), IsRefused ? L.T("Access to music is off. Turn it on in the system settings, or add a folder.") : null,
        [
            .. roots.Select(r => Folder(r, songs.GetValueOrDefault(r.Id))),
            Forms.Button(L.T("Add Folder…"), () => _ = Own.AddFolderAsync(), "folder.badge.plus"),
            Forms.Button(L.T("Add Files…"), () => _ = Own.AddFilesAsync(), "doc.badge.plus"),
            OffersMusicList ? Forms.Button(L.T("Find Music on This Phone"), AskForMusic, "iphone") : null,
            IsRefused ? Forms.Button(L.T("Open System Settings"), Platform.Current.OpenAppSettings, "gearshape.fill") : null,
            Forms.Button(L.T("Check Now"), Own.CheckNow, "arrow.clockwise", enabled: !Own.IsChecking),
        ]);
        var note = isPrivate ? L.T("Paused in a Private Session.") : L.T("Canvas comes the first time you play a song.");
        Forms.Section(_end, null, note,
            Forms.Switch(L.T("Look Up Online"), Model.Settings.OwnLookup, Own.SetLookUp, L.T("Covers, lyrics and Canvas for your files. The services get title, artist, album and length, never the file.")),
            Forms.Button(L.T("Get Covers and Lyrics"), Own.StartRun, "photo.on.rectangle", Own.LooksUp && !runs ? null : Look.Tertiary, enabled: Own.LooksUp && !runs));
        if (hidden + refused == 0) return;
        Forms.Section(_end, null, null,
            hidden == 0 ? null : Forms.Opens(L.T("Hidden"), null, () => Model.Open(new OwnHiddenPage()), Ui.Icon("eye.slash", 20, Look.Secondary), hidden.ToString("N0", L.Culture)),
            refused == 0 ? null : Forms.Opens(L.T("Not Added"), null, () => Model.Open(new OwnRefusedPage()), Ui.Icon("exclamationmark.triangle", 20, Look.Secondary), refused.ToString("N0", L.Culture)));
    }

    private static Control Folder(OwnRoot root, int songs)
    {
        var reachable = Own.IsReachable(root);
        RowPress? row = null;
        row = new RowPress
        {
            MinHeight = 56, OnTap = () => Menus.Show(row!, [new MenuLine(L.T("Remove Folder"), "folder.badge.minus", () => Ask.Show(OwnFiles.NameOf(root), L.T("The songs leave Your Files. The files stay where they are."),
                (L.T("Remove Folder"), true, () => Own.Remove(root)), (L.T("Cancel"), false, null)), Destructive: true)]),
            Child = Ui.Row(12, Ui.Icon(root.Kind == OwnRoot.LibraryList ? "iphone" : "folder.fill", 22, reachable ? Look.Accent : Look.Tertiary),
                Ui.Column(1, Ui.Text(OwnFiles.NameOf(root), lines: 2), Ui.Text(reachable ? DownloadCenter.Songs(songs) : L.T("This folder can't be reached right now."), Style.Footnote, Look.Secondary, lines: 3)).Grow(),
                Ui.Icon("ellipsis", 20, Look.Secondary)).Pad(16, 8, 16, 8),
        };
        return row.Named(OwnFiles.NameOf(root));
    }
}

/// <summary>One album or artist of Your Files.</summary>
public sealed class OwnGroupPage(MediaItem group) : Page
{
    private List<OwnSong> _songs = [];
    private int _shown = -1;

    protected override string Title => group.Title;
    protected override double TitleAfter => 220;
    protected override Control MakeBackdrop() => new SongGlow(() => _songs.FirstOrDefault(OwnGroups.HasPicture)?.Track.Artwork, brand: true, fade: 0.6);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Model.Own.Changed += Again;
        if (_shown >= 0) Again();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Model.Own.Changed -= Again;
    }

    private void Again()
    {
        if (_shown == Model.Own.Version) return;
        var now = OwnGroups.Of(group, Model.Own.Library.Shown);
        if (now.SequenceEqual(_songs, ReferenceEqualityComparer.Instance)) _shown = Model.Own.Version;
        else Reload();
    }

    protected override IEnumerable<Control> Actions()
    {
        yield return Glassy.Item("ellipsis", from => Menus.Show(from, group), L.T("More"));
    }

    protected override void Build()
    {
        _shown = Model.Own.Version;
        _songs = OwnGroups.Of(group, Model.Own.Library.Shown);
        if (_songs.Count == 0)
        {
            Body.Children.Add(Parts.Unavailable(group.Title, "music.note", L.T("No songs found."), OwnFilesPage.Color).Pad(20, 60, 20, 0));
            return;
        }
        var isAlbum = group is MediaItem.AlbumItem;
        var art = new ArtworkView(_songs.FirstOrDefault(OwnGroups.HasPicture)?.Track.Artwork) { CornerRadius = 12, HasBorder = true, IsCircle = !isAlbum, Placeholder = Parts.Placeholder(group), Width = 190, Height = 190 };
        var facts = string.Join(" · ", new[] { isAlbum ? _songs.Select(s => s.Year).FirstOrDefault(y => y is not null)?.ToString(CultureInfo.InvariantCulture) : null, DownloadCenter.Songs(_songs.Count) }.OfType<string>());
        Body.Children.Add(Ui.Column(4, art.Center().Pad(0, 6, 0, 14), Ui.Text(group.Title, Style.Title2, weight: FontWeight.Bold, lines: 3).Centered(),
            isAlbum && group.Subtitle is { Length: > 0 } artist ? Ui.Text(artist, Style.Body, Look.Accent).Centered() : null, Ui.Text(facts, Style.Footnote, Look.Secondary).Centered()).Pad(Ui.Gutter, 0, Ui.Gutter, 18));
        var context = OwnGroups.ContextOf(group);
        IReadOnlyList<Track> Tracks() => [.. _songs.Select(s => s.Track)];
        Body.Children.Add(Parts.PlayButtons(new PageTint(null), () => Model.Player.CurrentContext == context, () => Model.Play(Tracks(), context), () => Model.Play(Tracks(), context, null, true)).Pad(0, 0, 0, 14));
        if (!isAlbum && OwnGroups.Albums(_songs) is { Count: > 0 } albums)
        {
            Body.Children.Add(Parts.SectionHeader(L.T("Albums")).Pad(0, 6, 0, 10));
            Body.Children.Add(Parts.Carousel(albums.Count, 150, 198, i => Parts.ReleaseCard(albums[i]), 16).Pad(0, 0, 0, 18));
        }
        if (!isAlbum) Body.Children.Add(Parts.SectionHeader(L.T("Songs")).Pad(0, 0, 0, 4));
        Body.Children.Add(new Lazy(_songs.Count, i => Parts.SongRow(_songs[i].Track, () => Model.Play(Tracks(), context, i), number: isAlbum ? _songs[i].Number ?? i + 1 : null,
            subtitle: isAlbum ? null : _songs[i].Album, duration: true)) { Extent = Parts.SongRowHeight });
    }
}

/// <summary>Your Files › Hidden: songs that were removed from Songless, each with the way back.</summary>
public sealed class OwnHiddenPage : Page
{
    protected override string Title => L.T("Hidden");
    protected override double TitleAfter => -40;

    public OwnHiddenPage() => this.While(() => Model.Own.Changed += Reload, () => Model.Own.Changed -= Reload);

    protected override void Build()
    {
        var songs = Model.Own.Library.Hidden.OrderBy(s => s.ShownTitle, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (songs.Count == 0) { Stack?.Pop(); return; }
        Body.Children.Add(new Lazy(songs.Count, i =>
        {
            var track = songs[i].Track;
            return Ui.Row(12, new ArtworkView(track.Artwork) { CornerRadius = 6, Width = 46, Height = 46 }, Ui.Column(2, Ui.Text(track.DisplayTitle), track.ArtistLine.Length == 0 ? null : Ui.Text(track.ArtistLine, Style.Subheadline, Look.Secondary)).Grow(),
                Parts.TextButton(L.T("Show Again"), () => Model.Own.Library.Show([track.Id]))).PadX(Ui.Gutter);
        }) { Extent = Parts.SongRowHeight });
    }
}

/// <summary>Your Files › Not Added: the files Songless can't take, by name, and why.</summary>
public sealed class OwnRefusedPage : Page
{
    public const double RowHeight = 58;
    /// <summary>More files in the cloud than that are one line.</summary>
    private const int FewClouds = 5;

    protected override string Title => L.T("Not Added");
    protected override double TitleAfter => -40;

    public OwnRefusedPage() => this.While(() => Model.Own.Changed += Reload, () => Model.Own.Changed -= Reload);

    internal static Control Row(string name, string why) =>
        Ui.Column(1, Ui.Text(name), Ui.Text(why, Style.Footnote, Look.Secondary, lines: 2)).At(HorizontalAlignment.Stretch, VerticalAlignment.Center).PadX(16);

    protected override void Build()
    {
        var refused = Model.Own.Library.Refused.ToList();
        if (refused.Count == 0) { Stack?.Pop(); return; }
        var clouds = refused.Count(r => r.Why == OwnRefusal.Cloud);
        var column = new Stack { Margin = new Thickness(16, 4, 16, 0) };
        Forms.Section(column, null, null, Forms.Button(L.T("Try Again"), Model.Own.CheckNow, "arrow.clockwise", enabled: !Model.Own.IsChecking));
        if (clouds > FewClouds)
        {
            refused.RemoveAll(r => r.Why == OwnRefusal.Cloud);
            Forms.Section(column, null, null, Row(L.F("%lld files are only in the cloud", clouds), OwnFiles.Reason(OwnRefusal.Cloud)).Frame(height: RowHeight));
        }
        if (refused.Count > 0) Forms.Section(column, null, null, new Lazy(refused.Count, i => Row(Model.Own.NameOf(refused[i].Place), OwnFiles.Reason(refused[i].Why))) { Extent = RowHeight });
        Body.Children.Add(column);
    }
}
