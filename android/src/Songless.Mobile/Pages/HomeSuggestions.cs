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
        var shown = $"{Model.Settings.DailyMix}|{mix?.Day}|{about}|{string.Join('|', finds.Select(t => t.Id))}";
        if (shown == _forYouShown) return;
        _forYouShown = shown;
        if (!Model.Settings.DailyMix && finds.Count == 0) { Put(_forYou, null); return; }
        Put(_forYou, Ui.Column(12, Parts.SectionHeader(L.T("For You")), Ui.Column(10,
            Model.Settings.DailyMix ? Card(L.T("Your Mix"), about, mix?.Tracks ?? [], () => Model.Open(new YourMixPage()), mix is null ? null : () => Center.PlayMix()) : null,
            finds.Count == 0 ? null : Card(L.T("Finds"), finds.Count == 1 ? L.T("1 song you heard to the end. Keep it?") : L.F("%lld songs you heard to the end. Keep them?", finds.Count),
                finds, () => Model.Open(new FindsPage()), () => Center.PlayFinds())).PadX(Ui.Gutter)));
    }

    /// <summary>A wide card: the covers, its name, a few lines about it and Play; the card itself opens the page.</summary>
    private static Control Card(string title, string about, IReadOnlyList<Track> songs, Action open, Action? play)
    {
        var cover = MixPage.Cover(new Mix { Id = Guid.Empty, Title = title, Tracks = [.. songs.Take(12)] }, 8).Frame(92, 92);
        return new Press
        {
            OnTap = open,
            Child = Ui.Rounded(Ui.Row(14, cover.Top(), Ui.Column(3, Ui.Text(title, Style.Headline), Ui.Text(about, Style.Footnote, Look.Secondary, lines: 5)).Grow(),
                play is null ? null : new Press
                {
                    OnTap = play, Shrink = 0.92, Child = Ui.Rounded(Ui.Icon("play.fill", 19, Look.Accent).Center(), Look.Fill, 22).Frame(44, 44), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                }.Named(L.F("Play %@", title))), Look.Fill, 14, new Thickness(10)),
        }.Named(title);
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
