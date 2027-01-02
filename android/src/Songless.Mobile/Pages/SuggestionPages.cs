using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Suggestions;

namespace Songless.Mobile.Pages;

/// <summary>Your Mix: the day's songs, the new ones named as such, Play, Shuffle and Keep as Playlist
/// (SuggestionPages.swift). Or the mix of the year.</summary>
public sealed class YourMixPage : CoverPage
{
    private readonly bool _ofYear;
    private static SuggestionCenter Center => Model.Suggestions;
    /// <summary>The playlist made of the mix on this page.</summary>
    private (string Day, Guid Id)? _kept;
    private string? _shown;

    protected override string Title => Mix?.Title ?? L.T("Your Mix");
    private SuggestionCenter.DayMix? Mix => _ofYear ? Center.OfYear : Center.Mix;
    private string Text => !_ofYear ? Center.MixText : Mix is { } mix ? SuggestionCenter.YearText(mix) : L.T("The mix of your year comes in December.");
    protected override double TitleAfter => 250;

    public YourMixPage(bool ofYear = false)
    {
        _ofYear = ofYear;
        void Again()
        {
            if (_shown != Shown) Reload();
        }
        this.While(() => { Center.DailyChanged += Again; Again(); if (!_ofYear) Center.OpenedMix(); }, () => Center.DailyChanged -= Again);
    }

    private string Shown => _ofYear ? string.Join('|', Mix?.Tracks.Select(t => t.Id) ?? []) : Center.Mix?.Day + Center.MixText;

    protected override void Build()
    {
        _shown = Shown;
        if (Mix is not { } mix)
        {
            SetBackdrop(new ColorWash(Look.Accent.Color));
            Body.Children.Add(Parts.Unavailable(Title, "wand.and.sparkles", Text));
            return;
        }
        SetBackdrop(MakeBackdrop());
        var host = new Panel();
        Body.Children.Add(host);
        ColorFrom(mix.Tracks.FirstOrDefault(t => t.Artwork is not null)?.Artwork, () => { host.Children.Clear(); host.Children.Add(Write(mix)); });
    }

    private Control Write(SuggestionCenter.DayMix mix)
    {
        var tracks = mix.Tracks;
        var glow = Tint.Palette?.Colors[4] ?? Look.Glow;
        var cover = new Border
        {
            Width = 200, Height = 200, CornerRadius = new CornerRadius(16), HorizontalAlignment = HorizontalAlignment.Center,
            Child = Shade.Under(MixPage.Cover(new Mix { Id = Guid.Empty, Title = Title, Tracks = tracks }, 16), 16, (40, 12, glow.Fade(0.5))),
        };
        var header = Ui.Column(8, cover.Pad(0, 0, 0, 8), Ui.Text(Title, Style.Title2, weight: FontWeight.Bold).Centered(),
            Ui.Text(Text, Style.Subheadline, Look.Secondary, lines: 6).Centered().PadX(16)).Pad(Ui.Gutter, 8, Ui.Gutter, 16);
        var keep = new Panel();
        void Keep()
        {
            if (_kept is null && Center.Kept(mix) is { } earlier) _kept = (mix.Day, earlier.Id);
            var made = _kept is { } kept && kept.Day == mix.Day && Model.Mixes.Get(kept.Id) is not null;
            keep.Children.Clear();
            keep.Children.Add(new Press
            {
                Height = 44, HorizontalAlignment = HorizontalAlignment.Center, Shrink = 0.96,
                Child = Ui.Row(7, Ui.Icon(made ? "music.note.list" : "text.badge.plus", 18, Tint.Accent), Ui.Text(L.T(made ? "Show Playlist" : "Keep as Playlist"), Style.Subheadline, Tint.Accent, FontWeight.SemiBold)),
                OnTap = () =>
                {
                    if (made) { Model.Open(new MixPage(_kept!.Value.Id).Watched()); return; }
                    var playlist = Center.KeepMix(mix);
                    _kept = (mix.Day, playlist.Id);
                    Model.Show(L.F("Kept as “%@”", playlist.Title), "text.badge.plus");
                    Keep();
                },
            });
        }
        Keep();
        return Ui.Column(0, header,
            Parts.PlayButtons(Tint, mix.Context, () => Center.PlayMix(mix), () => Center.PlayMix(mix, shuffled: true)),
            keep.Pad(0, 6, 0, 8),
            new Lazy(tracks.Count, i => Parts.SongRow(tracks[i], mix.Context, () => Center.PlayMix(mix, tracks[i]), subtitle: (mix.IsNew(tracks[i]) ? L.T("New to you") + " · " : "") + tracks[i].ArtistLine,
                service: tracks[i].Provider, duration: true, accent: Tint.Accent)) { Extent = Parts.SongRowHeight });
    }
}

/// <summary>A Year Ago Today: what was played on this day a year ago (or the days around it), most played first (iOS
/// YearAgoPage).</summary>
public sealed class YearAgoPage : Page
{
    protected override string Title => L.T("A Year Ago Today");
    protected override double TitleAfter => 30;

    internal static YearAgo.Result? Day() => YearAgo.Songs(Model.PlayLog.Plays, DateTimeOffset.Now);

    /// <summary>"16 December 2025" or "Around 16 December 2025".</summary>
    internal static string Line(YearAgo.Result day)
    {
        var date = day.Day.ToString("D", System.Globalization.CultureInfo.CurrentCulture);
        return day.Around ? L.F("Around %@", date) : date;
    }

    internal static void Play(YearAgo.Result? day, int index)
    {
        if (day is { Songs.Count: > 0 } && index < day.Songs.Count)
            Model.Player.Play(day.Songs, startAt: index, context: new PlaybackContext(PlaybackContextKind.Other, L.T("A Year Ago Today"), "yearAgo"));
    }

    protected override IEnumerable<Control> Actions()
    {
        if (Day() is { } day) yield return Glassy.Item("play.fill", _ => Play(day, 0), L.T("Play"));
    }

    protected override void Build()
    {
        SetBackdrop(new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75));
        if (Day() is not { } day) return;
        Body.Children.Add(Ui.Column(8, Ui.Text(Title, Style.LargeTitle, weight: FontWeight.Bold), Ui.Text(Line(day), Style.Subheadline, Look.Secondary)).Pad(Ui.Gutter, 0, Ui.Gutter, 12));
        Body.Children.Add(new Lazy(day.Songs.Count, i => Row(day, i)) { Extent = 62 });
    }

    private static Control Row(YearAgo.Result day, int index)
    {
        var song = day.Songs[index];
        var row = Ui.Row(12, new ArtworkView(song.Artwork) { CornerRadius = 6, Width = 46, Height = 46 },
            Ui.Column(3, Ui.Text(song.DisplayTitle), Ui.Row(5, Parts.ServiceTag(song.Provider), Ui.Text(song.ArtistLine, Style.Subheadline, Look.Secondary))).At(HorizontalAlignment.Stretch).Grow());
        row.Margin = new Thickness(Ui.Gutter, 0, 8, 0);
        return new RowPress { Child = row, OnTap = () => Play(day, index), OnHold = from => Menus.Show(from, MediaItem.Of(song)), Height = 62 }.Named(song.DisplayTitle);
    }
}

/// <summary>Finds: the songs Songless suggested and the listener heard to the end. Keep puts one among the liked songs or in a
/// playlist, the cross takes it off the list, with Undo.</summary>
public sealed class FindsPage : Page
{
    private static SuggestionCenter Center => Model.Suggestions;

    protected override string Title => L.T("Finds");
    protected override double TitleAfter => 30;

    public FindsPage()
    {
        void Again() => Reload();
        this.While(() => Center.FindsChanged += Again, () => Center.FindsChanged -= Again);
    }

    protected override IEnumerable<Control> Actions()
    {
        if (Center.Found.Count > 0) yield return Glassy.Item("play.fill", _ => Center.PlayFinds(), L.T("Play"));
    }

    protected override void Build()
    {
        var songs = Center.Found;
        SetBackdrop(songs.Count == 0 ? new ColorWash(Look.Tint("orange")) : new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75));
        if (songs.Count == 0)
        {
            Body.Children.Add(Parts.Unavailable(L.T("No Finds Yet"), "star.fill", L.T(Model.Settings.Finds
                ? "Let a radio, Shuffle & Discover or Your Mix play. New songs you hear to the end show up here." : "Finds are switched off in Settings › Suggestions."), Look.Tint("orange")));
            return;
        }
        Body.Children.Add(Ui.Column(8, Ui.Text(Title, Style.LargeTitle, weight: FontWeight.Bold),
            Ui.Text(L.T("Songs from radio, Shuffle & Discover and Your Mix that you heard to the end. Keep the ones you like."), Style.Subheadline, Look.Secondary, lines: 4)).Pad(Ui.Gutter, 0, Ui.Gutter, 12));
        Body.Children.Add(new Lazy(songs.Count, i => Row(songs[i])) { Extent = 62 });
    }

    private static Control Row(Track song)
    {
        var title = Ui.Text(song.DisplayTitle);
        title.OnPlayer(() => title.Foreground = Model.Player.CurrentEntry?.IsRow(song, null) == true ? Look.Accent : Look.Label, nameof(PlayerController.Current));
        Press? keep = null;
        keep = new Press
        {
            Height = 44, Shrink = 0.92, Child = Ui.Text(L.T("Keep"), Style.Subheadline, Look.Accent, FontWeight.SemiBold).Pad(10, 0, 10, 0),
            OnTap = () => Menus.Show(keep!, Menus.Keep(song)),
        };
        var row = Ui.Row(12, new ArtworkView(song.Artwork) { CornerRadius = 6, Width = 46, Height = 46 },
            Ui.Column(3, title, Ui.Row(5, Parts.ServiceTag(song.Provider), Ui.Text(song.ArtistLine, Style.Subheadline, Look.Secondary))).At(HorizontalAlignment.Stretch).Grow(),
            Ui.Row(0, keep.Named(L.T("Keep") + ": " + song.DisplayTitle), Ui.IconButton("xmark", 15, () => Center.LetGo(song), Look.Secondary, name: L.T("Not for Me") + ": " + song.DisplayTitle)));
        row.Margin = new Thickness(Ui.Gutter, 0, 8, 0);
        return new RowPress { Child = row, OnTap = () => Center.PlayFinds(song), OnHold = from => Menus.Show(from, MediaItem.Of(song)), Height = 62 }.Named(song.DisplayTitle);
    }
}

/// <summary>Release Radar: new albums and singles of the artists the listener hears and follows.</summary>
public sealed class ReleaseRadarPage : Page
{
    private static SuggestionCenter Center => Model.Suggestions;

    protected override string Title => L.T("Release Radar");
    protected override double TitleAfter => 30;

    public ReleaseRadarPage()
    {
        void Again() => Reload();
        this.While(() => Center.RadarChanged += Again, () => Center.RadarChanged -= Again);
    }

    protected override void Build()
    {
        var releases = Center.Releases;
        SetBackdrop(releases.Count == 0 ? new ColorWash(Look.Tint("purple")) : new SongGlow(() => Model.Player.Current?.Artwork, brand: true, fade: 0.75));
        if (releases.Count == 0)
        {
            Body.Children.Add(Parts.Unavailable(L.T("Nothing New Yet"), "dot.radiowaves.left.and.right", L.T(Model.Settings.ReleaseRadar
                ? "From now on, what your artists bring out shows up here. The first look at every artist takes a few days."
                : "Release Radar is switched off in Settings › Suggestions."), Look.Tint("purple")));
            return;
        }
        Body.Children.Add(Ui.Column(8, Ui.Text(Title, Style.LargeTitle, weight: FontWeight.Bold),
            Ui.Text(L.T("New albums and singles of the artists you hear and follow. Songless looks once a day, a few artists at a time."), Style.Subheadline, Look.Secondary, lines: 4)).Pad(Ui.Gutter, 0, Ui.Gutter, 18));
        var today = DayText.Number(SuggestionCenter.Today) ?? 0;
        foreach (var period in releases.GroupBy(r => (DayText.Number(r.Day) is { } day ? today - day : 0) switch { <= 7 => "This Week", <= 31 => "This Month", _ => "Earlier" }))
        {
            var found = period.ToList();
            Body.Children.Add(Ui.Text(L.T(period.Key), Style.Title3, weight: FontWeight.Bold).Pad(Ui.Gutter, 0, Ui.Gutter, 14));
            Body.Children.Add(new Lazy(found.Count, i => Parts.MediaCard(found[i].Item, SuggestionCenter.Line(found[i]))) { MinCell = 150, Below = Parts.CardText, Spacing = 16, LineSpacing = 20 }
                .Pad(Ui.Gutter, 0, Ui.Gutter, 24));
        }
    }
}
