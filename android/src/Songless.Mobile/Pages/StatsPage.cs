using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>What was played, from every service, for a week, a month, a year or all time, with the Recaps on top
/// (StatsPage.swift). Imported plays count too; with them the numbers are worked out off the screen's thread.</summary>
public sealed class StatsPage : Page
{
    private StatsPeriod _period = StatsPeriod.Month;
    private bool _allSongs;
    /// <summary>With imports: every play together, once they are joined.</summary>
    private IReadOnlyList<PlayLog.Play>? _joined;
    private ListeningStats? _stats;

    protected override string Title => L.T("Stats");
    protected override double TitleAfter => 30;
    protected override Control MakeBackdrop() => new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75);

    public StatsPage()
    {
        void Again() => Avalonia.Threading.Dispatcher.UIThread.Post(() => { _joined = null; _stats = null; Reload(); });
        this.While(() => Model.PlayImports.Changed += Again, () => Model.PlayImports.Changed -= Again);
    }

    protected override async void Build()
    {
        Body.Children.Add(Ui.Text(Title, Style.LargeTitle, weight: FontWeight.Bold).Pad(Ui.Gutter, 0, Ui.Gutter, 14));
        var imports = Model.PlayImports;
        if (!imports.IsEmpty && (_joined is null || _stats is null))
        {
            var waiting = new Spinner { Width = 30, Height = 30, Margin = new Thickness(0, 140, 0, 0) }.Center();
            Body.Children.Add(waiting);
            var (plays, period) = (_joined ??= (await imports.JoinedAsync()).Plays, _period);
            _stats = await Task.Run(() => ListeningStats.For(period, plays, DateTimeOffset.Now));
            Reload();
            return;
        }
        Numbers(_joined ?? Model.PlayLog.Plays, _stats ?? ListeningStats.For(_period, Model.PlayLog.Plays, DateTimeOffset.Now));
        Body.Children.Add(Card(new RowPress
        {
            Height = 54, OnTap = () => Model.ShowSheet(SettingsSheet.ForHistoryImport()),
            Child = Ui.Row(12, Ui.Icon("square.and.arrow.down", 21, Look.Accent), Ui.Text(L.T("Import Listening History…"), Style.Body, Look.Accent).Grow()).PadX(16),
        }));
        Body.Children.Add(Foot(L.T("Count what you played on Spotify and YouTube Music before Songless too.")));
        var toggle = new Toggle(Model.Settings.HomeStats) { Changed = on => { Model.Settings.HomeStats = on; Model.Settings.Save(); } };
        Body.Children.Add(Card(new Press { Shrink = 1, Dim = 1, Height = 54, OnTap = toggle.Flip, Child = Ui.Row(12, Ui.Text(L.T("Stats and Recap on Home"), lines: 2).Grow(), toggle).PadX(16) }));
        Body.Children.Add(Foot(L.T("Home shows this week's minutes, and in December the year's Recap and a mix of your most played songs. You can close the Recap there.")));
    }

    private static Control Card(Control row) => new Border { Background = Look.Fill, CornerRadius = new CornerRadius(20), ClipToBounds = true, Child = row }.PadX(Ui.Gutter);

    private static Control Foot(string text) => Ui.Text(text, Style.Footnote, Look.Secondary, lines: 6).Pad(Ui.Gutter + 16, 8, Ui.Gutter + 16, 22);

    private void Numbers(IReadOnlyList<PlayLog.Play> plays, ListeningStats stats)
    {
        if (RecapCards.Rows(plays) is { } recaps) Body.Children.Add(recaps.Pad(Ui.Gutter, 0, Ui.Gutter, 20));
        var periods = new[] { (StatsPeriod.Week, "Week"), (StatsPeriod.Month, "Month"), (StatsPeriod.Year, "Year"), (StatsPeriod.AllTime, "All Time") };
        var chips = Ui.Row(0);
        foreach (var (period, name) in periods)
        {
            var on = period == _period;
            chips.Children.Add(new Press
            {
                Shrink = 1, Height = 44, OnTap = () => { (_period, _stats) = (period, null); Reload(); },
                Child = Ui.Rounded(Ui.Text(L.T(name), Style.Subheadline, weight: on ? FontWeight.SemiBold : FontWeight.Medium).Center(), on ? Look.FillStrong : null, 22),
            }.Grow());
        }
        Body.Children.Add(Ui.Rounded(chips, Look.Fill, 24, new Thickness(2)).PadX(Ui.Gutter));
        if (stats.IsEmpty)
        {
            Body.Children.Add(Parts.Unavailable(L.T("Nothing Played Yet"), "chart.bar.xaxis", L.T("Songs you play from now on are counted here, from every service.")).Pad(36, 60, 36, 60));
            return;
        }

        static Control Tile(string symbol, string color, int value, string label) => Ui.Rounded(Ui.Column(6, Ui.Icon(symbol, 21, Look.Solid(Look.Tint(color))).Leading(),
            new CountUp(value, 28, FontWeight.Bold, Look.Label).Leading(), Ui.Text(L.F(label, value), Style.Subheadline, Look.Secondary, lines: 2)), Look.Fill, 16, new Thickness(14)).Grow();
        Body.Children.Add(Ui.Column(10, Ui.Row(10, Tile("clock.fill", "songless", stats.Minutes, "[label] %lld Minutes"), Tile("music.note", "pink", stats.Songs, "[label] %lld Songs")),
            Ui.Row(10, Tile("music.mic", "orange", stats.Artists, "[label] %lld Artists"), Tile("flame.fill", "red", stats.Streak, "[label] %lld Days in a Row"))).Pad(Ui.Gutter, 18, Ui.Gutter, 28));

        if (stats.Services.Count > 0)
            Body.Children.Add(Ui.Column(12, Parts.SectionHeader(L.T("Services")), Ui.Rounded(Charts.Services(stats.Services), Look.Fill, 16, new Thickness(16)).PadX(Ui.Gutter)).Pad(0, 0, 0, 28));

        if (stats.TopArtists.Count > 0)
            Body.Children.Add(Ui.Column(8, Parts.SectionHeader(L.T("Top Artists")), Ui.Column(0, [.. stats.TopArtists.Take(5).Select(ArtistRow)])).Pad(0, 0, 0, 28));

        var songs = stats.TopSongs.Take(_allSongs ? 25 : 10).ToList();
        var tracks = songs.Where(s => !ImportedSong.IsNameOnly(s.Track)).Select(s => s.Track).ToList();
        var rows = Ui.Column(0, [.. songs.Select((song, i) => ImportedSong.IsNameOnly(song.Track) ? NamedRow(i + 1, song)
            : Parts.SongRow(song.Track, null, () => Model.Play(tracks, new PlaybackContext(PlaybackContextKind.Other, L.T("Top Songs")), tracks.IndexOf(song.Track)),
                subtitle: string.Join(" · ", new[] { L.F("%lld plays", song.Plays), song.Track.ArtistLine }.Where(p => p.Length > 0)), rank: i + 1))]);
        if (stats.TopSongs.Count > 10)
            rows.Children.Add(Action(null, _allSongs ? L.T("Show Less") : L.F("Show All %lld", stats.TopSongs.Count), () => { _allSongs = !_allSongs; Reload(); }));
        if (stats.TopSongs.Any(s => !ImportedSong.IsNameOnly(s.Track)))
            rows.Children.Add(Action("text.badge.plus", L.T("Save as Playlist"), () => SaveTopSongs(stats, PlaylistName())));
        Body.Children.Add(Ui.Column(8, Parts.SectionHeader(L.T("Top Songs")), rows).Pad(0, 0, 0, 28));

        Body.Children.Add(Ui.Column(12, Parts.SectionHeader(L.T("When You Listen")),
            Ui.Rounded(Charts.Hours(stats.Hours, () => Look.Accent.Color, Look.Secondary).Frame(height: 130), Look.Fill, 16, new Thickness(16, 16, 16, 12)).PadX(Ui.Gutter)));
        Body.Children.Add(Foot(RecapText.KindLine(stats.Hours)));
    }

    private static Control Action(string? icon, string text, Action tapped) => new RowPress
    {
        OnTap = tapped, Height = 48, Child = Ui.Row(12, icon is null ? null : Ui.Icon(icon, 20, Look.Accent), Ui.Text(text, Style.Body, Look.Accent).Grow()).PadX(Ui.Gutter),
    }.Named(text);

    private static Control Rank(int rank) => Ui.Text(rank.ToString(), Style.Headline, Look.Secondary).Centered().Frame(width: 26);

    private static Control ArtistRow(ListeningStats.ArtistCount artist, int at)
    {
        var known = Known(artist);
        void Menu(Control from) => Menus.Show(from, [new MenuLine(L.T("Go to Artist"), "music.mic", () => Open(artist)), .. known is null ? [] : new[] { MenuLine.Gap }.Concat(Menus.For(MediaItem.Of(known)))]);
        Press? more = null;
        more = Ui.IconButton("ellipsis", 18, () => Menu(more!), Look.Secondary, name: L.F("More for %@", artist.Name));
        return new RowPress
        {
            Height = 60, OnTap = () => Open(artist), OnHold = Menu,
            Child = Ui.Row(12, Rank(at + 1), new ArtworkView(artist.Artwork) { IsCircle = true, Width = 44, Height = 44, Placeholder = "music.mic" },
                Ui.Column(2, Ui.Text(artist.Name, weight: FontWeight.SemiBold), Ui.Text(L.F("%lld plays · %lld min", artist.Plays, artist.Minutes), Style.Subheadline, Look.Secondary)).Grow(), more).Pad(Ui.Gutter, 0, 8, 0),
        }.Named(artist.Name);
    }

    /// <summary>A song an import only names: there is nothing to play, but it can be looked for.</summary>
    private static Control NamedRow(int rank, ListeningStats.SongCount song) => new RowPress
    {
        Height = Parts.SongRowHeight, OnTap = () =>
        {
            Model.Tab = AppTab.Search;
            Shell.Current.Stack.Home();
            if (Shell.Current.Stack.Top is SearchPage search) search.Submit($"{song.Track.ArtistLine} {song.Track.Title}");
        },
        Child = Ui.Row(12, Rank(rank), Ui.Rounded(Ui.Icon("magnifyingglass", 19, Look.Secondary).Center(), Look.Fill, 6).Frame(44, 44),
            Ui.Column(2, Ui.Text(song.Track.DisplayTitle), Ui.Text(L.F("%lld plays · %@", song.Plays, song.Track.ArtistLine), Style.Subheadline, Look.Secondary)).Grow()).PadX(Ui.Gutter),
    }.Named(song.Track.DisplayTitle);

    /// <summary>"Top Songs 2026", or the stretch and the day it ended: "Top Songs · Week · Dec 12, 2026".</summary>
    private string PlaylistName() => _period == StatsPeriod.Year ? $"{L.T("Top Songs")} {DateTime.Now.Year}"
        : string.Join(" · ", L.T("Top Songs"), L.T(_period switch { StatsPeriod.Week => "Week", StatsPeriod.Month => "Month", _ => "All Time" }), DayNames.Dated(DateTime.Now));

    /// <summary>A Songless playlist of the most played songs (up to 25), without those an import only names.</summary>
    public static void SaveTopSongs(ListeningStats stats, string title) =>
        Model.CreateMix(title, [.. stats.TopSongs.Select(s => s.Track).Where(t => !ImportedSong.IsNameOnly(t))]);

    /// <summary>The artist's page as the log knows it, while its service can show it.</summary>
    private static Artist? Known(ListeningStats.ArtistCount artist) => artist.ArtistId is { } id && Model.BrowseProviders(ProviderCapabilities.Search).Any(p => p.Id == artist.Provider)
        ? new Artist { ProviderID = id, Provider = artist.Provider, Name = artist.Name } : null;

    /// <summary>The page of an artist. Without one it can open, the artist of exactly that name is looked up, on the service
    /// the songs came from first.</summary>
    private static async void Open(ListeningStats.ArtistCount artist)
    {
        if (Known(artist) is { } known) { Model.Open(new ArtistPage(known)); return; }
        foreach (var service in Model.BrowseProviders(ProviderCapabilities.Search).OrderBy(p => p.Id == artist.Provider ? 0 : 1))
        {
            try
            {
                var found = await service.SearchAsync(artist.Name, SearchScope.Artists);
                if (found.Artists.FirstOrDefault(a => string.Equals(a.Name, artist.Name, StringComparison.OrdinalIgnoreCase)) is not { } match) continue;
                Model.Open(new ArtistPage(match));
                return;
            }
            catch (Exception e) { Log.Error("artist from stats", e); }
        }
        Model.Show(L.F("No page found for %@", artist.Name), "music.mic");
    }
}
