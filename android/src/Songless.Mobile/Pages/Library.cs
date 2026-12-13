using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

public static class Kinds
{
    public static string Name(this LibraryKind kind) => L.T(kind switch
    {
        LibraryKind.LikedSongs => "Liked Songs", LibraryKind.Songs => "Songs", LibraryKind.Albums => "Albums", LibraryKind.Artists => "Artists",
        LibraryKind.Playlists => "Playlists", _ => "Recently Played",
    });

    public static string EmptyTitle(this LibraryKind kind) => L.T(kind switch
    {
        LibraryKind.LikedSongs => "No Liked Songs", LibraryKind.Songs => "No Songs", LibraryKind.Albums => "No Albums", LibraryKind.Artists => "No Artists",
        LibraryKind.Playlists => "No Playlists", _ => "Nothing Played Yet",
    });

    public static string Symbol(this LibraryKind kind) => kind switch
    {
        LibraryKind.LikedSongs => "heart.fill", LibraryKind.Songs => "music.note", LibraryKind.Albums => "opticaldisc.fill", LibraryKind.Artists => "person.2.fill",
        LibraryKind.Playlists => "music.note.list", _ => "clock.fill",
    };

    public static Color Color(this LibraryKind kind) => Look.Tint(kind switch
    {
        LibraryKind.LikedSongs => "pink", LibraryKind.Songs => "songless", LibraryKind.Albums => "orange", LibraryKind.Artists => "purple", LibraryKind.Playlists => "indigo", _ => "teal",
    });
}

/// <summary>Library: what the services keep, the playlists of this phone, and what was played lately.</summary>
public sealed partial class LibraryPage : Page
{
    protected override string Title => L.T("Library");
    protected override bool HasLargeTitle => true;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75);
    protected override IEnumerable<Control> Actions() { yield return AccountButton.Make(); }

    public LibraryPage()
    {
        void Again() => Reload();
        this.While(() => { Model.SessionChanged += Again; Model.Mixes.Changed += Again; }, () => { Model.SessionChanged -= Again; Model.Mixes.Changed -= Again; });
    }

    private static Control Row(string symbol, Color color, string title, Action tapped) => new RowPress
    {
        OnTap = tapped,
        Child = Ui.Row(14, Parts.ColorTile(symbol, color), Ui.Text(title, Style.Title3, weight: FontWeight.Medium).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(Ui.Gutter).Frame(height: 57),
    }.Named(title);

    protected override void Build()
    {
        var services = Model.LibraryProviders.ToList();
        if (services.Count == 0) Body.Children.Add(SignedOut());
        Body.Children.Add(Row("chart.bar.xaxis", Look.Tint("songless"), L.T("Stats"), () => Model.Open(new StatsPage())).Pad(0, 6, 0, 0));
        if (services.Count > 0)
            foreach (var kind in new[] { LibraryKind.LikedSongs, LibraryKind.Playlists, LibraryKind.Albums, LibraryKind.Artists, LibraryKind.Songs })
            {
                Body.Children.Add(Ui.Divider(74));
                Body.Children.Add(Row(kind.Symbol(), kind.Color(), kind.Name(), () => Model.Open(new LibraryListPage(kind))));
            }
        Body.Children.Add(Ui.Divider(74));
        Body.Children.Add(new DownloadsRow());

        Body.Children.Add(Parts.SectionHeader(L.T("Songless Playlists")).Pad(0, 26, 0, 6));
        Body.Children.Add(new RowPress
        {
            OnTap = () => Ask.ForText(L.T("New Playlist"), L.T("Playlist Name"), "", L.T("Create"), name => Model.CreateMix(name, [])),
            Child = Ui.Row(14, new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(8), Background = Look.Fill, Child = Ui.Icon("plus", 22, Look.Accent).Center() }, Ui.Text(L.T("New Playlist"), Style.Title3)).PadX(Ui.Gutter).Frame(height: 64),
        });
        foreach (var mix in Model.Mixes.Sorted)
            Body.Children.Add(new RowPress
            {
                OnTap = () => Model.Open(new MixPage(mix.Id).Watched()),
                Child = Ui.Row(14, MixPage.Cover(mix, 8).Frame(52, 52), Ui.Column(2, Ui.Text(mix.Title),
                    Ui.Row(5, [.. mix.Services.Select(s => Parts.ServiceMark(s, 13)), Ui.Text(L.F("%lld songs", mix.Tracks.Count), Style.Subheadline, Look.Secondary)])).Grow(),
                    mix.Pinned is null ? null : Ui.Icon("pin.fill", 13, Look.Secondary), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(Ui.Gutter).Frame(height: 64),
            }.Named(mix.Title));
        Recent();
    }

    private static Control SignedOut()
    {
        var buttons = Model.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Library))
            .Select(p => Parts.Button(L.F("Sign In to %@", p.Id.DisplayName()), () => Platform.Current.ShowSignIn(p.Id, Model))).ToArray();
        return Parts.Unavailable(L.T("Your Library"), "music.note.house.fill",
            L.T("Sign in to YouTube Music, Spotify or SoundCloud to see your liked songs, playlists, albums and artists here."), null, buttons).Pad(36, 30, 36, 28);
    }

    /// <summary>Albums and playlists heard lately; every song is in History.</summary>
    private void Recent()
    {
        var seen = new HashSet<string>();
        var items = new List<MediaItem>();
        foreach (var played in Model.Player.ListeningHistory)
        {
            var context = played.Context;
            MediaItem item = context is { Id: { } id, Provider: { } service, Kind: PlaybackContextKind.Album }
                ? MediaItem.Of(new Album { ProviderID = id, Provider = service, Title = context.Title, Artists = played.Track.Artists, Artwork = played.Track.Artwork })
                : context is { Id: { } list, Provider: { } of, Kind: PlaybackContextKind.Playlist }
                ? MediaItem.Of(new Playlist { ProviderID = list, Provider = of, Title = context.Title, Artwork = played.Track.Artwork })
                : MediaItem.Of(played.Track);
            if (seen.Add(item.Id)) items.Add(item);
            if (items.Count == 12) break;
        }
        if (items.Count == 0) return;
        Body.Children.Add(Ui.Column(12, Parts.SectionHeader(L.T("Recently Played"), trailing: Parts.TextButton(L.T("History"), () => Model.Tab = AppTab.History).Center()),
            Parts.Carousel(items.Count, 150, 150 + Parts.CardText, i => Parts.MediaCard(items[i]))).Pad(0, 28, 0, 12));
    }
}

/// <summary>One list of the library, merged across the services, with more pages as it scrolls (LibraryListPage).</summary>
public sealed class LibraryListPage(LibraryKind kind) : Page
{
    private readonly List<MediaItem> _items = [];
    private readonly Dictionary<ProviderId, string> _next = [];
    private List<MediaItem> _shown = [];
    private Lazy? _list;
    private Panel? _host;
    private TextBlock? _count;
    private bool _loading;
    private int _sort;
    private ProviderId? _only;

    protected override string Title => kind.Name();
    protected override double TitleAfter => 70;
    protected override Control MakeBackdrop() => new ColorWash(kind.Color());

    protected override IEnumerable<Control> Actions()
    {
        yield return Glassy.Item("line.3.horizontal.decrease", from =>
        {
            var lines = new List<MenuLine>
            {
                new(L.T("Recently Added"), null, () => Sort(0), Checked: _sort == 0),
                new(L.T(kind == LibraryKind.Artists ? "Name" : "Title"), null, () => Sort(1), Checked: _sort == 1),
            };
            if (kind is not (LibraryKind.Artists or LibraryKind.Playlists)) lines.Add(new(L.T("Artist"), null, () => Sort(2), Checked: _sort == 2));
            var services = _items.Select(i => i.Provider).Distinct().ToList();
            if (services.Count > 1)
            {
                lines.Add(MenuLine.Gap);
                lines.Add(new(L.T("All Services"), null, () => { _only = null; Arrange(); }, Checked: _only is null));
                lines.AddRange(services.Select(s => new MenuLine(s.DisplayName(), null, () => { _only = s; Arrange(); }, Checked: _only == s)));
            }
            Menus.Show(from, lines);
        }, L.T("Sort and Filter"));
    }

    private string Key => "library:" + kind;

    private sealed record Loaded(List<MediaItem> Items, Dictionary<ProviderId, string> Next);

    protected override void Build()
    {
        Body.Children.Add(Parts.Loading(() => Model.CachedAsync(Key, LoadAsync), loaded =>
        {
            _items.Clear();
            _next.Clear();
            _items.AddRange(loaded.Items);
            foreach (var (id, token) in loaded.Next) _next[id] = token;
            return Content();
        }, Model.Cached<Loaded>(Key)));
    }

    private async Task<Loaded> LoadAsync()
    {
        await Model.ReadyAsync();
        var loaded = new Loaded([], []);
        Exception? first = null;
        var answered = false;
        foreach (var provider in Model.LibraryProviders.ToList())
        {
            try
            {
                var page = await provider.LibraryAsync(kind, null);
                loaded.Items.AddRange(page.Items);
                if (page.Continuation is { } more) loaded.Next[provider.Id] = more;
                answered = true;
            }
            catch (Exception e) { first ??= e; Log.Error("library " + provider.Id.RawValue(), e); }
        }
        if (!answered && first is not null) throw first;
        return loaded;
    }

    private Control Content()
    {
        if (_items.Count == 0)
            return Parts.Unavailable(kind.EmptyTitle(), kind.Symbol(), L.T(kind switch
            {
                LibraryKind.LikedSongs => "Songs you like show up here.", LibraryKind.Playlists => "Playlists you make or save show up here.", _ => "Things you add to your library show up here.",
            }), kind.Color());
        _host = new Panel();
        Arrange();
        return _host;
    }

    private async void Sort(int by)
    {
        _sort = by;
        // Sorting is for the whole list: the rest is loaded first.
        while (by != 0 && _next.Count > 0 && await MoreAsync()) { }
        Arrange();
    }

    private void Arrange()
    {
        var list = _items.Where(i => _only is null || i.Provider == _only);
        var compare = StringComparer.Create(L.Culture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);
        _shown = [.. _sort switch { 1 => list.OrderBy(i => i.DisplayTitle, compare), 2 => list.OrderBy(i => i.Subtitle ?? "", compare), _ => list }];
        if (_host is null) return;
        _host.Children.Clear();
        _host.Children.Add(Write());
    }

    private Control Write()
    {
        var services = _items.Select(i => i.Provider).Distinct().ToList();
        var tags = services.Count > 1 && _only is null;
        _count = Ui.Text(CountLine(), Style.Subheadline, Look.Secondary, FontWeight.SemiBold);
        var header = Ui.Row(16, Parts.ColorTile(kind.Symbol(), kind.Color(), 72), Ui.Column(4, Ui.Text(kind.Name(), Style.LargeTitle, weight: FontWeight.Bold, lines: 2),
            Ui.Row(6, [.. (_only is { } only ? [only] : services).Select(s => Parts.ServiceMark(s)), _count])).Grow()).Pad(Ui.Gutter, 8, Ui.Gutter, 18);
        var songs = kind is LibraryKind.LikedSongs or LibraryKind.Songs or LibraryKind.RecentlyPlayed;
        Control? buttons = null;
        if (songs)
        {
            var context = Context;
            buttons = Parts.PlayButtons(new PageTint(null), () => Model.Player.CurrentContext == context, () => PlayAll(null), () => PlayAll(null, true)).Pad(0, 0, 0, 14);
            _list = new Lazy(_shown.Count, i => _shown[i] is MediaItem.TrackItem { Track: var track }
                ? Parts.SongRow(track, () => PlayAll(i), subtitle: track.ArtistLine, service: tags ? track.Provider : null) : Parts.MediaCard(_shown[i])) { Extent = Parts.SongRowHeight, NearEnd = More };
        }
        else if (kind == LibraryKind.Artists)
            _list = new Lazy(_shown.Count, i => Parts.ArtistCircle(((MediaItem.ArtistItem)_shown[i]).Artist, 104)) { MinCell = 104, Below = 30, Spacing = 14, LineSpacing = 22, NearEnd = More, Margin = new Thickness(Ui.Gutter, 0) };
        else
            _list = new Lazy(_shown.Count, i => _shown[i] is MediaItem.AlbumItem { Album: var album } ? Parts.ReleaseCard(album, album.ArtistLine) : Parts.MediaCard(_shown[i]))
            { MinCell = 150, Below = 48, Spacing = 16, LineSpacing = 22, NearEnd = More, Margin = new Thickness(Ui.Gutter, 0) };
        return Ui.Column(0, header, buttons, _list);
    }

    private PlaybackContext Context => new(kind == LibraryKind.LikedSongs ? PlaybackContextKind.LikedSongs : PlaybackContextKind.Library, kind.Name());

    private string CountLine() => _next.Count > 0 ? "" : L.F(kind switch
    {
        LibraryKind.Albums => "%lld albums", LibraryKind.Artists => "%lld artists", LibraryKind.Playlists => "%lld playlists", _ => "%lld songs",
    }, _shown.Count);

    private async void PlayAll(int? at, bool shuffled = false)
    {
        while (shuffled && _next.Count > 0 && await MoreAsync()) { }
        Model.Play([.. _shown.OfType<MediaItem.TrackItem>().Select(t => t.Track)], Context, at, shuffled ? true : null);
        var generation = Model.Player.ListGeneration;
        // The rest of the list follows what plays.
        while (_next.Count > 0)
        {
            var before = _items.Count;
            if (!await MoreAsync()) break;
            if (!Model.Player.Append([.. _items.Skip(before).OfType<MediaItem.TrackItem>().Select(t => t.Track)], generation, Context)) break;
        }
    }

    private async void More()
    {
        if (_sort == 0) await MoreAsync();
    }

    private async Task<bool> MoreAsync()
    {
        if (_loading || _next.Count == 0) return false;
        _loading = true;
        var (service, token) = _next.First();
        try
        {
            var page = await Model.Provider(service)!.LibraryAsync(kind, token);
            if (page.Continuation is { } next && next != token) _next[service] = next;
            else _next.Remove(service);
            _items.AddRange(page.Items);
            if (_sort == 0 && _only is null && _list is not null)
            {
                _shown.AddRange(page.Items);
                _list.Count = _shown.Count;
                if (_count is not null) _count.Text = CountLine();
            }
            return true;
        }
        catch (Exception e) { _next.Remove(service); Model.Report(e); return false; }
        finally { _loading = false; }
    }
}

/// <summary>Every song heard on this phone, by day (HistoryTab.swift).</summary>
public sealed class HistoryPage : Page
{
    private const int Most = 400;

    protected override string Title => L.T("History");
    protected override bool HasLargeTitle => true;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75);

    protected override IEnumerable<Control> Actions()
    {
        yield return Glassy.Item("trash", _ => Ask.Show(L.T("Clear your listening history?"), L.T("Your statistics count every song you played, also without History."),
            (L.T("History Only"), true, () => Model.Player.ClearHistory()),
            (L.T("History and Statistics"), true, () => { Model.Player.ClearHistory(); Model.PlayLog.ForgetAll(); }),
            (L.T("Cancel"), false, null)), L.T("Clear"));
        yield return Glassy.Item("chart.bar.xaxis", _ => Model.Open(new StatsPage()), L.T("Stats"));
        yield return AccountButton.Make();
    }

    public HistoryPage() => this.OnPlayer(() => Reload(), nameof(PlayerController.RecentlyPlayed));

    protected override void Build()
    {
        var entries = Model.Player.RecentlyPlayed.Take(Most).ToList();
        if (entries.Count == 0)
        {
            Body.Children.Add(Parts.Unavailable(L.T("No History Yet"), "clock.arrow.circlepath", L.T("Songs you play show up here, from every service."), Look.Tint("teal")));
            return;
        }
        var today = DateTime.Today;
        foreach (var day in entries.GroupBy(e => e.PlayedAt.LocalDateTime.Date))
        {
            var (title, symbol, color) = (today - day.Key).Days switch
            {
                <= 0 => (L.T("Today"), "sun.max.fill", "orange"),
                1 => (L.T("Yesterday"), "moon.fill", "purple"),
                < 7 => (L.Culture.TextInfo.ToTitleCase(day.Key.ToString("dddd", L.Culture)), "calendar", "indigo"),
                _ => (day.Key.ToString(L.Culture.DateTimeFormat.MonthDayPattern, L.Culture), "calendar", "indigo"),
            };
            Body.Children.Add(Ui.Row(8, Parts.ColorTile(symbol, Look.Tint(color), 24), Ui.Text(title, Style.Headline)).Pad(Ui.Gutter, 14, Ui.Gutter, 4));
            var songs = day.ToList();
            Body.Children.Add(new Lazy(songs.Count, i => Parts.SongRow(songs[i].Track, () => Play(entries, songs[i]), subtitle: songs[i].Track.ArtistLine, service: songs[i].Track.Provider,
                remove: () => Model.Player.RemoveFromHistory([songs[i].Track.Id]), removeText: "Remove from History")) { Extent = Parts.SongRowHeight });
        }
    }

    /// <summary>From that song on, in the order heard.</summary>
    private static void Play(IReadOnlyList<PlayedTrack> entries, PlayedTrack from)
    {
        var tracks = entries.Reverse().DistinctBy(e => e.Track.Id).Select(e => e.Track).ToList();
        Model.Play(tracks, new PlaybackContext(PlaybackContextKind.Other, L.T("History")), Math.Max(0, tracks.FindIndex(t => t.Id == from.Track.Id)));
    }
}

/// <summary>What was listened to: the numbers, the top songs and artists, and when (StatsPage.swift).</summary>
public sealed class StatsPage : Page
{
    private StatsPeriod _period = StatsPeriod.Month;

    protected override string Title => L.T("Stats");
    protected override double TitleAfter => 30;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75);

    protected override void Build()
    {
        Body.Children.Add(Ui.Text(Title, Style.LargeTitle, weight: FontWeight.Bold).Pad(Ui.Gutter, 0, Ui.Gutter, 14));
        var periods = new[] { (StatsPeriod.Week, "Week"), (StatsPeriod.Month, "Month"), (StatsPeriod.Year, "Year"), (StatsPeriod.AllTime, "All Time") };
        var chips = Ui.Row(0);
        foreach (var (period, name) in periods)
        {
            var on = period == _period;
            chips.Children.Add(new Press
            {
                Shrink = 1, Height = 34, OnTap = () => { _period = period; Reload(); },
                Child = Ui.Rounded(Ui.Text(L.T(name), Style.Subheadline, weight: on ? FontWeight.SemiBold : FontWeight.Medium).Center(), on ? Look.FillStrong : null, 17),
            }.Grow());
        }
        Body.Children.Add(Ui.Rounded(chips, Look.Fill, 19, new Thickness(2)).PadX(Ui.Gutter));

        var stats = ListeningStats.For(_period, Model.PlayLog.Plays, DateTimeOffset.Now);
        if (stats.IsEmpty)
        {
            Body.Children.Add(Parts.Unavailable(L.T("Nothing Played Yet"), "chart.bar.xaxis", L.T("Songs you play show up here, from every service.")).Pad(36, 60, 36, 28));
            return;
        }
        static Control Tile(string symbol, string color, int value, string label) => Ui.Rounded(Ui.Column(8, Parts.ColorTile(symbol, Look.Tint(color), 30).Leading(),
            Ui.Column(0, Ui.Text(value.ToString("N0", L.Culture), Style.Title, weight: FontWeight.Bold), Ui.Text(L.T(label), Style.Subheadline, Look.Secondary))), Look.Fill, 20, new Thickness(14)).Grow();
        Body.Children.Add(Ui.Column(12, Ui.Row(12, Tile("clock.fill", "songless", stats.Minutes, "Minutes"), Tile("play.fill", "pink", stats.Plays, "Plays")),
            Ui.Row(12, Tile("music.note", "orange", stats.Songs, "Songs"), Tile("music.mic", "purple", stats.Artists, "Artists"))).Pad(Ui.Gutter, 18, Ui.Gutter, 28));

        var songs = new Stack();
        var tracks = stats.TopSongs.Take(10).Select(s => s.Track).ToList();
        for (var i = 0; i < tracks.Count; i++)
        {
            var at = i;
            songs.Children.Add(Parts.SongRow(tracks[i], () => Model.Play(tracks, new PlaybackContext(PlaybackContextKind.Other, L.T("Top Songs")), at), subtitle: $"{tracks[i].ArtistLine} · {L.F("%lld plays", stats.TopSongs[i].Plays)}", rank: i + 1));
        }
        Body.Children.Add(Ui.Column(8, Parts.SectionHeader(L.T("Top Songs")), songs));

        var artists = stats.TopArtists.Take(12).ToList();
        if (artists.Count > 0)
            Body.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Top Artists")), Parts.Carousel(artists.Count, 120, 170, i =>
                new Press
                {
                    OnTap = () => { if (artists[i].ArtistId is { } id) Model.Open(new ArtistPage(new Artist { ProviderID = id, Provider = artists[i].Provider, Name = artists[i].Name })); },
                    Child = Ui.Column(2, new ArtworkView(artists[i].Artwork) { IsCircle = true, Width = 120, Height = 120, Placeholder = "music.mic" }.Pad(0, 0, 0, 6),
                        Ui.Text(artists[i].Name, Style.Subheadline).Centered(), Ui.Text(L.F("%lld min", artists[i].Minutes), Style.Caption, Look.Secondary).Centered()),
                })).Pad(0, 30, 0, 0));
        Body.Children.Add(Ui.Column(14, Parts.SectionHeader(L.T("Time of Day")), Ui.Rounded(new HourBars(stats.Hours) { Height = 130 }, Look.Fill, 20, new Thickness(16, 16, 16, 10)).PadX(Ui.Gutter)).Pad(0, 30, 0, 12));
    }

    /// <summary>Plays by the hour.</summary>
    private sealed class HourBars(IReadOnlyList<int> hours) : Control
    {
        public override void Render(DrawingContext context)
        {
            var most = Math.Max(1, hours.Max());
            var step = Bounds.Width / 24;
            var tall = Bounds.Height - 20;
            for (var h = 0; h < 24; h++)
            {
                var height = Math.Max(3, tall * hours[h] / most);
                context.DrawRectangle(Look.Solid(Look.Accent.Color.Fade(hours[h] == most ? 1 : 0.45)), null, new RoundedRect(new Rect(h * step + step * 0.16, tall - height, step * 0.68, height), step * 0.3));
                if (h % 6 != 0) continue;
                var text = new FormattedText(new DateTime(2026, 1, 1, h, 0, 0).ToString(L.Culture.DateTimeFormat.ShortTimePattern, L.Culture), L.Culture, FlowDirection.LeftToRight, new Typeface("fonts:Inter#Inter"), 11, Look.Secondary);
                context.DrawText(text, new Point(h * step, tall + 6));
            }
        }
    }
}
