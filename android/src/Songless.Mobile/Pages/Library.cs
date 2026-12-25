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
        FollowLists();
        void Again() => Reload();
        this.While(() => { Model.SessionChanged += Again; Model.Mixes.Changed += Again; Model.MainServiceChanged += Again; },
            () => { Model.SessionChanged -= Again; Model.Mixes.Changed -= Again; Model.MainServiceChanged -= Again; });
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
        Body.Children.Add(Ui.Divider(74));
        // Also with nothing in it, and signed out: it is the way to add some.
        Body.Children.Add(Row("folder.fill", OwnFilesPage.Color, L.T("Your Files"), () => Model.Open(new OwnFilesPage())));

        Own();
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
        var items = HeardOnce.Shelf([.. Model.Player.ListeningHistory.Select(played => new HeardOnce.Heard(played.Track, Tile(played)))], Model.MainService.Main, limit: 12);
        static MediaItem Tile(PlayedTrack played)
        {
            var context = played.Context;
            return context is { Id: { } id, Provider: { } service, Kind: PlaybackContextKind.Album }
                ? MediaItem.Of(new Album { ProviderID = id, Provider = service, Title = context.Title, Artists = played.Track.Artists, Artwork = played.Track.Artwork })
                : context is { Id: { } list, Provider: { } of, Kind: PlaybackContextKind.Playlist }
                ? MediaItem.Of(new Playlist { ProviderID = list, Provider = of, Title = context.Title, Artwork = played.Track.Artwork })
                : MediaItem.Of(played.Track);
        }
        if (items.Count == 0) return;
        Body.Children.Add(Ui.Column(12, Parts.SectionHeader(L.T("Recently Played"), trailing: Parts.TextButton(L.T("History"), () => Model.Tab = AppTab.History).Center()),
            Parts.Carousel(items.Count, 150, 150 + Parts.CardText, i => Parts.MediaCard(items[i]))).Pad(0, 28, 0, 12));
    }
}

/// <summary>Every song heard on this phone, by day, a recording heard on several services once a day (HistoryTab.swift).</summary>
public sealed class HistoryPage : Page
{
    private const int Most = 400;

    protected override string Title => L.T("History");
    protected override bool HasLargeTitle => true;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75);

    protected override IEnumerable<Control> Actions()
    {
        yield return Glassy.Item("trash", _ => Clear(), L.T("Clear"));
        yield return Glassy.Item("chart.bar.xaxis", _ => Model.Open(new StatsPage()), L.T("Stats"));
        yield return AccountButton.Make();
    }

    private static void Clear()
    {
        void Statistics() { Model.Player.ClearHistory(); Model.PlayLog.ForgetAll(); Model.PlayImports.ClearAsync(); }
        // Without a History plays can still count in Stats (cleared before, or from other devices).
        if (Model.Player.RecentlyPlayed.Count == 0)
            Ask.Show(L.T("Clear your statistics?"), L.T("Every play counted so far is removed, also on the devices that share a hub with this one. Your playlists, likes and downloads stay."),
                (L.T("Clear Statistics"), true, Statistics), (L.T("Cancel"), false, null));
        else
            Ask.Show(L.T("Clear your listening history?"), L.T("History Only: Stats and Recap stay as they are. History and Statistics: every play counted so far is removed too, also on the devices that share a hub with this one. Your playlists, likes and downloads stay."),
                (L.T("History Only"), true, () => Model.Player.ClearHistory()), (L.T("History and Statistics"), true, Statistics), (L.T("Cancel"), false, null));
    }

    public HistoryPage()
    {
        void Again() => Reload();
        this.OnPlayer(Again, nameof(PlayerController.RecentlyPlayed));
        // Its copies are the ones shown.
        this.While(() => Model.MainServiceChanged += Again, () => Model.MainServiceChanged -= Again);
    }

    protected override void Build()
    {
        var entries = Model.Player.RecentlyPlayed.Take(Most).ToList();
        if (entries.Count == 0)
        {
            Body.Children.Add(Parts.Unavailable(L.T("No History Yet"), "clock.arrow.circlepath", L.T("Songs you play show up here, from every service."), Look.Tint("teal")));
            return;
        }
        var today = DateTime.Today;
        var main = Model.MainService.Main;
        var days = entries.GroupBy(e => e.PlayedAt.LocalDateTime.Date).Select(day =>
        {
            var heard = day.ToList();
            return (day.Key, Songs: HeardOnce.Rows([.. heard.Select(e => e.Track)], main)
                .Select(row => (heard[row.Shown].Track, Ids: row.Places.Select(p => heard[p].Track.Id).ToList())).ToList());
        }).ToList();
        var shown = days.SelectMany(d => d.Songs).Select(s => s.Track).ToList();
        foreach (var day in days)
        {
            var (title, symbol, color) = (today - day.Key).Days switch
            {
                <= 0 => (L.T("Today"), "sun.max.fill", "orange"),
                1 => (L.T("Yesterday"), "moon.fill", "purple"),
                < 7 => (L.Culture.TextInfo.ToTitleCase(day.Key.ToString("dddd", L.Culture)), "calendar", "indigo"),
                _ => (day.Key.ToString(L.Culture.DateTimeFormat.MonthDayPattern, L.Culture), "calendar", "indigo"),
            };
            Body.Children.Add(Ui.Row(8, Parts.ColorTile(symbol, Look.Tint(color), 24), Ui.Text(title, Style.Headline)).Pad(Ui.Gutter, 14, Ui.Gutter, 4));
            var songs = day.Songs;
            Body.Children.Add(new Lazy(songs.Count, i => Parts.SongRow(songs[i].Track, null, () => Play(shown, songs[i].Track), subtitle: songs[i].Track.ArtistLine, service: songs[i].Track.Provider,
                remove: () => Model.Player.RemoveFromHistory(songs[i].Ids), removeText: "Remove from History")) { Extent = Parts.SongRowHeight });
        }
    }

    /// <summary>From that song on, in the order heard.</summary>
    private static void Play(IReadOnlyList<Track> shown, Track from)
    {
        var tracks = shown.Reverse().DistinctBy(t => t.Id).ToList();
        Model.Play(tracks, new PlaybackContext(PlaybackContextKind.Other, L.T("History")), Math.Max(0, tracks.FindIndex(t => t.Id == from.Id)));
    }
}
