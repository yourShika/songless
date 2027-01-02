using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

/// <summary>The top of Home, from this phone alone: the statistics' card, Continue Listening, For You (Your Mix and Finds)
/// and Release Radar. It is there before the services answered, and when they don't. Each part has its switch in Settings ›
/// Suggestions and is written again only when it changed. iOS: HomeSuggestions.swift.</summary>
public sealed partial class HomeTop : Decorator
{
    private static AppModel Model => AppModel.Current;
    private static SuggestionCenter Center => AppModel.Current.Suggestions;

    private readonly Panel _stats = new(), _places = new(), _forYou = new(), _radar = new();
    private string? _placesShown, _forYouShown, _radarShown;
    private readonly DispatcherTimer _placesDue;

    public HomeTop()
    {
        Child = Ui.Column(30, _stats, _places, _forYou, _radar);
        // A burst of changes of the queue is one look.
        _placesDue = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => { _placesDue!.Stop(); Places(); });
        _placesDue.Stop();
        void Later() { _placesDue.Stop(); _placesDue.Start(); }
        void Player(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PlayerController.EarlierQueues) or nameof(PlayerController.CurrentIndex) or nameof(PlayerController.Queue)) Later();
        }
        this.While(() =>
        {
            Model.Player.PropertyChanged += Player;
            Model.Mixes.Changed += Later;
            Center.PlacesChanged += Later;
            Center.DailyChanged += ForYou;
            Center.FindsChanged += ForYou;
            Center.RadarChanged += Radar;
            Stats();
            Places();
            ForYou();
            Radar();
        }, () =>
        {
            _placesDue.Stop();
            Model.Player.PropertyChanged -= Player;
            Model.Mixes.Changed -= Later;
            Center.PlacesChanged -= Later;
            Center.DailyChanged -= ForYou;
            Center.FindsChanged -= ForYou;
            Center.RadarChanged -= Radar;
        });
    }

    private void Put(Panel part, Control? view)
    {
        part.Children.Clear();
        if (view is not null) part.Children.Add(view);
        part.IsVisible = view is not null;
        var any = _stats.IsVisible || _places.IsVisible || _forYou.IsVisible || _radar.IsVisible;
        Margin = new Thickness(0, any ? 10 : 0, 0, any ? 20 : 0);
    }

    // MARK: Continue Listening

    private void Places()
    {
        var places = Model.Settings.ContinueListening ? Center.Places() : [];
        var shown = string.Join('\n', places.Select(p => $"{p.Title}|{p.Detail}|{p.Song.Id}|{p.Pinned?.Id}|{p.Pinned?.Updated.Ticks}"));
        if (shown == _placesShown) return;
        _placesShown = shown;
        if (places.Count == 0) { Put(_places, null); return; }
        var width = Math.Min(340, (Shell.Current.Bounds.Width is > 100 and var w ? w : 400) - 2 * Ui.Gutter - (places.Count > 2 ? 24 : 0));
        Put(_places, Ui.Column(12, Parts.SectionHeader(L.T("Continue Listening")), Parts.Carousel((places.Count + 1) / 2, width, places.Count == 1 ? 60 : 130,
            c => Ui.Column(10, [.. places.Skip(c * 2).Take(2).Select(Tile)]), 12)));
    }

    /// <summary>A cover with two lines beside it; the whole tile is the button.</summary>
    private static Control Tile(ContinuePlace place)
    {
        Control cover = place.Pinned is { } mix ? MixPage.Cover(mix, 0) : new ArtworkView(place.Song.Artwork) { CornerRadius = 0 };
        return new Press
        {
            OnTap = place.Run, OnHold = place.Pinned is null ? from => Menus.Show(from, MediaItem.Of(place.Song)) : null,
            Child = new Border
            {
                CornerRadius = new CornerRadius(8), ClipToBounds = true, Background = Look.Fill, Height = 60,
                Child = Ui.Row(12, cover.Frame(60, 60), Ui.Column(2, Ui.Text(place.Title, Style.Subheadline, weight: FontWeight.SemiBold),
                    Ui.Text(place.Detail, Style.Footnote, Look.Secondary)).Grow().Pad(0, 0, 8, 0)),
            },
        }.Named(place.Title + ", " + place.Detail);
    }

    // MARK: For You

    private void ForYou()
    {
        var mix = Model.Settings.DailyMix ? Center.Mix : null;
        var about = Model.Settings.DailyMix ? Center.MixText : "";
        var finds = Model.Settings.Finds ? Center.Found : [];
        var yearAgo = YearAgoPage.Day();
        // With the Recap: in December, and switched off with it.
        var ofYear = Model.Settings.HomeStats ? Center.OfYear : null;
        var shown = $"{string.Join('|', ofYear?.Tracks.Select(t => t.Id) ?? [])}|{Model.Settings.DailyMix}|{mix?.Day}|{about}|{string.Join('|', finds.Select(t => t.Id))}|{yearAgo?.Day}|{yearAgo?.Songs.Count}";
        if (shown == _forYouShown) return;
        _forYouShown = shown;
        if (!Model.Settings.DailyMix && finds.Count == 0 && yearAgo is null && ofYear is null) { Put(_forYou, null); return; }
        // A row of covers like Home's other playlists; what the mix holds is on its page.
        var tiles = new List<Control>();
        if (ofYear is not null) tiles.Add(Tile(ofYear.Title, L.F("%lld songs", ofYear.Tracks.Count), ofYear.Tracks, () => Model.Open(new YourMixPage(ofYear: true)), () => Center.PlayMix(ofYear)));
        if (Model.Settings.DailyMix) tiles.Add(Tile(L.T("Your Mix"), MixLine(mix), mix?.Tracks ?? [], () => Model.Open(new YourMixPage()), mix is null ? null : () => Center.PlayMix()));
        if (finds.Count > 0) tiles.Add(Tile(L.T("Finds"), finds.Count == 1 ? L.T("1 song") : L.F("%lld songs", finds.Count), finds, () => Model.Open(new FindsPage()), () => Center.PlayFinds()));
        if (yearAgo is not null) tiles.Add(Tile(L.T("A Year Ago Today"), YearAgoPage.Line(yearAgo), yearAgo.Songs, () => Model.Open(new YearAgoPage()), () => YearAgoPage.Play(yearAgo, 0)));
        Put(_forYou, Ui.Column(12, Parts.SectionHeader(L.T("For You")), Parts.Carousel(tiles.Count, 160, 160 + Parts.CardText, i => tiles[i])));
    }

    /// <summary>Under Your Mix: "40 songs · Today", or in a word why there is none.</summary>
    private string MixLine(SuggestionCenter.DayMix? mix)
    {
        if (mix is null) return Center.IsMakingMix ? L.T("Being made…") : L.T("Coming soon");
        var songs = mix.Tracks.Count == 1 ? L.T("1 song") : L.F("%lld songs", mix.Tracks.Count);
        return mix.IsToday ? songs + " · " + L.T("Today") : songs;
    }

    /// <summary>A card as Home's playlists have them: the covers, the name and one line under it, Play on the covers; the
    /// card opens the page.</summary>
    private static Control Tile(string title, string line, IReadOnlyList<Track> songs, Action open, Action? play)
    {
        var cover = MixPage.Cover(new Mix { Id = Guid.Empty, Title = title, Tracks = [.. songs] }, 8);
        var top = play is null ? cover : Ui.Layers(cover, new Press
        {
            OnTap = play, Shrink = 0.92, Padding = new Thickness(7),
            Child = Ui.Rounded(Ui.Icon("play.fill", 16, Look.White(1)).Center(), new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Color.FromArgb(115, 0, 0, 0)), 17).Frame(34, 34),
        }.Named(L.F("Play %@", title)).At(Avalonia.Layout.HorizontalAlignment.Right, Avalonia.Layout.VerticalAlignment.Bottom).Pad(0, 0, 1, 1));
        var card = new SquareTop(top, Ui.Column(1, Ui.Text(title, Style.Subheadline), Ui.Text(line, Style.Subheadline, Look.Secondary)).Pad(0, 6, 0, 0));
        return new Press { Child = card, OnTap = open }.Named(title);
    }

    // MARK: Release Radar

    private void Radar()
    {
        var releases = Model.Settings.ReleaseRadar ? Center.Releases.Take(20).ToList() : [];
        var shown = string.Join('|', releases.Select(r => r.Item.Id));
        if (shown == _radarShown) return;
        _radarShown = shown;
        Put(_radar, releases.Count == 0 ? null : Ui.Column(12, Parts.SectionHeader(L.T("Release Radar"), opens: () => Model.Open(new ReleaseRadarPage())),
            Parts.Carousel(releases.Count, 160, 160 + Parts.CardText, i => Parts.MediaCard(releases[i].Item, SuggestionCenter.Line(releases[i])))));
    }
}
