using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>Share as Picture: a card with the song's cover, title, artist and colors, upright for stories or square
/// (NowPlayingCard.swift).</summary>
public sealed class NowPlayingCardSheet : Panel
{
    private const double Wide = 360;

    private readonly Track _track;
    private readonly Viewbox _card = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly Press _share;
    private Bitmap? _cover;
    private ArtworkPalette _palette;
    private bool _story = true;
    /// <summary>0: the song's colors, 1: dark, 2: light.</summary>
    private int _look;

    public NowPlayingCardSheet(Track track)
    {
        _track = track;
        _palette = ArtworkPalette.Cached(track.Artwork) ?? ArtworkPalette.Neutral;
        _share = new Press { Height = 44, OnTap = Share, Child = Ui.Text(L.T("Share"), Style.Headline, Look.Accent).Center() }.Named(L.T("Share"));
        var bar = new Panel
        {
            Height = 44, Margin = new Thickness(20, 18, 20, 12),
            Children =
            {
                new Press { Height = 44, OnTap = () => Sheet.CloseFrom(this), Child = Ui.Text(L.T("Cancel"), Style.Body, Look.Accent).Center() }.Named(L.T("Cancel")).At(HorizontalAlignment.Left),
                Ui.Text(L.T("Share as Picture"), Style.Headline).Center(), _share.At(HorizontalAlignment.Right),
            },
        };
        _card.Named(L.F("Picture of %@", track.DisplayTitle));
        var format = new Segments([L.T("Story"), L.T("Square")], 0, which => { _story = which == 0; Draw(); }) { Margin = new Thickness(20, 16, 20, 0) };
        var look = new Segments([L.T("Song Colors"), L.T("Dark"), L.T("Light")], 0, which => { _look = which; Draw(); }) { Margin = new Thickness(20, 14, 20, 20 + Shell.Current.Safe.Bottom) };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), Children = { bar, _card.PadX(20), format, look } };
        for (var i = 0; i < 4; i++) Grid.SetRow(grid.Children[i], i);
        Children.Add(grid);
        Draw();
        Load();
    }

    private async void Load()
    {
        if (ArtworkLoader.AddressOf(_track.Artwork, 900) is { } url) _cover = await ArtworkLoader.Shared.LoadAsync(url, 900, _track.Artwork);
        if (await ArtworkPalette.LoadAsync(_track.Artwork) is { } sampled) _palette = sampled;
        Draw();
    }

    private void Draw() => _card.Child = new Border { CornerRadius = new CornerRadius(24), ClipToBounds = true, Width = Wide, Child = Card() };

    private async void Share()
    {
        try { await Picture.ShareAsync(Card(), Wide, $"{_track.ArtistLine} - {_track.DisplayTitle}", _track.DisplayTitle); }
        catch (Exception e) { AppModel.Current.Report(e); }
    }

    private Panel Card()
    {
        var light = _look == 2;
        IBrush Ink(double opacity = 1) => Look.Solid((light ? Colors.Black : Colors.White).Fade(opacity));
        var side = _story ? 288.0 : 208;
        var cover = new Border
        {
            Width = side, Height = side, CornerRadius = new CornerRadius(16), HorizontalAlignment = HorizontalAlignment.Center,
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 36, OffsetY = 8, Color = Colors.Black.Fade(light ? 0.25 : 0.45) }),
            Child = new Border
            {
                CornerRadius = new CornerRadius(16), ClipToBounds = true, Background = Ink(0.1),
                Child = _cover is { } picture ? new Image { Source = picture, Stretch = Stretch.UniformToFill } : Ui.Icon("music.note", side * 0.3, Ink(0.6)).Center(),
            },
        };
        TextBlock Words(string text, double size, FontWeight weight, double opacity, int lines) => new()
        {
            Text = text, FontSize = size, LineHeight = Math.Round(size * 1.22), FontWeight = weight, LetterSpacing = Ui.Tracking(size), Foreground = Ink(opacity), MaxLines = lines,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center,
        };
        var words = Ui.Column(_story ? 8 : 3, Words(_track.DisplayTitle, _story ? 30 : 22, FontWeight.Bold, 1, _story ? 3 : 1), Words(_track.ArtistLine, _story ? 20 : 16, FontWeight.SemiBold, 0.75, _story ? 2 : 1));
        var name = Ui.Row(6, Ui.Icon("waveform", 14, Ink(0.65)).Center(), Ui.Text("Songless", Style.Footnote, Ink(0.65), FontWeight.Bold)).At(HorizontalAlignment.Center);
        var content = Ui.Column(_story ? 28 : 14, cover, words);
        content.VerticalAlignment = _story ? VerticalAlignment.Center : VerticalAlignment.Top;
        name.VerticalAlignment = VerticalAlignment.Bottom;
        var behind = _look switch
        {
            1 => (IBrush)Look.Solid(Color.FromRgb(15, 15, 15)),
            2 => Look.Solid(Color.FromRgb(245, 245, 245)),
            _ => new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new(_palette.Colors[0], 0), new(_palette.Colors[4], 0.5), new(_palette.Colors[8], 1) },
            },
        };
        return new Panel
        {
            Width = Wide, Height = _story ? 640 : 360, Background = behind,
            Children =
            {
                new Border
                {
                    IsVisible = _look == 0,
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientStops = { new(Colors.Black.Fade(0.1), 0), new(Colors.Black.Fade(0.5), 1) },
                    },
                },
                new Panel { Margin = new Thickness(28, _story ? 40 : 20), Children = { content, name } },
            },
        };
    }
}
