using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>Share Lyrics (LyricsShareCard.swift): pick up to six lines, see them on a card in the song's colors, and share
/// the card as a picture.</summary>
public sealed class LyricsCardSheet : Panel
{
    private const int MaxLines = 6;

    private readonly Track _track;
    private readonly Lyrics _lyrics;
    private readonly Color _accent;
    private readonly SortedSet<int> _chosen = [];
    private readonly Viewbox _card = new() { Width = 270, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Press _share;
    private Bitmap? _cover;
    private bool _dark = true;

    /// <param name="start">The line sung now, chosen at the start.</param>
    public LyricsCardSheet(Track track, Lyrics lyrics, Color accent, int? start = null)
    {
        (_track, _lyrics, _accent) = (track, lyrics, accent);
        if (start is { } line && line < lyrics.Lines.Count && !string.IsNullOrWhiteSpace(lyrics.Lines[line].Text)) _chosen.Add(line);
        _share = new Press { Height = 44, OnTap = Share, Child = Ui.Text(L.T("Share"), Style.Headline, Look.Accent).Center() }.Named(L.T("Share"));
        var bar = new Panel
        {
            Height = 44, Margin = new Thickness(20, 18, 20, 8),
            Children =
            {
                new Press { Height = 44, OnTap = () => Sheet.CloseFrom(this), Child = Ui.Text(L.T("Cancel"), Style.Body, Look.Accent).Center() }.Named(L.T("Cancel")).At(HorizontalAlignment.Left),
                Ui.Text(L.T("Share Lyrics"), Style.Headline).Center(), _share.At(HorizontalAlignment.Right),
            },
        };
        var lines = new Stack();
        for (var i = 0; i < lyrics.Lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lyrics.Lines[i].Text)) continue;
            if (lines.Children.Count > 0) lines.Children.Add(Ui.Divider(16, 16));
            lines.Children.Add(Line(i));
        }
        var list = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = Ui.Column(8, new Border { Background = Look.IsDark ? Look.Solid(Color.Parse("#2C2C2E")) : Look.Card, CornerRadius = new CornerRadius(26), ClipToBounds = true, Child = lines },
                Ui.Text(L.F("Up to %lld lines.", MaxLines), Style.Footnote, Look.Secondary).PadX(16)).Pad(16, 12, 16, 40 + Shell.Current.Safe.Bottom),
        };
        var dark = new Segments([L.T("Dark"), L.T("Light")], 0, which => { _dark = which == 0; Draw(); }) { Margin = new Thickness(24, 14, 24, 8) };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"), Children = { bar, _card, dark, list } };
        for (var i = 0; i < 4; i++) Grid.SetRow(grid.Children[i], i);
        Children.Add(grid);
        Draw();
        Cover();
    }

    private IReadOnlyList<string> Picked => [.. _chosen.Select(i => _lyrics.Lines[i].Text)];

    private Control Line(int index)
    {
        var text = Ui.Text(_lyrics.Lines[index].Text, Style.Body, lines: 3);
        var check = Ui.Icon("circle", 22, Look.Secondary);
        void Now()
        {
            var on = _chosen.Contains(index);
            text.Foreground = on ? Look.Label : Look.Secondary;
            (check.Icon, check.Foreground) = on ? ("checkmark.circle.fill", Look.Accent) : ("circle", Look.Secondary);
        }
        Now();
        return new RowPress
        {
            MinHeight = 50, Child = Ui.Row(12, text.Grow(), check.Center()).Pad(16, 12, 16, 12), OnTap = () =>
            {
                if (!_chosen.Remove(index) && _chosen.Count < MaxLines) _chosen.Add(index);
                Haptics.Selection();
                Now();
                Draw();
            },
        }.Named(_lyrics.Lines[index].Text);
    }

    private async void Cover()
    {
        if (ArtworkLoader.AddressOf(_track.Artwork, 150) is not { } url) return;
        _cover = await ArtworkLoader.Shared.LoadAsync(url, 150, _track.Artwork);
        if (_cover is not null) Draw();
    }

    private void Draw()
    {
        (_share.IsEnabled, _share.Opacity) = (_chosen.Count > 0, _chosen.Count > 0 ? 1 : 0.4);
        _card.Child = new Panel { Width = 300, Children = { Card(_chosen.Count > 0 ? Picked : [L.T("Pick the lines for your card.")]) } };
    }

    private async void Share()
    {
        try { await Picture.ShareAsync(Card(Picked), 360, $"{_track.ArtistLine} - {_track.DisplayTitle}", _track.DisplayTitle); }
        catch (Exception e) { AppModel.Current.Report(e); }
    }

    /// <summary>The lines large, the song above them, its color behind.</summary>
    private Control Card(IReadOnlyList<string> lines)
    {
        var ink = _dark ? Colors.White : Colors.Black;
        IBrush Ink(double opacity = 1) => Look.Solid(ink.Fade(opacity));
        Control cover = _cover is { } picture ? new Image { Source = picture, Stretch = Stretch.UniformToFill } : new Border { Background = Ink(0.1), Child = Ui.Icon("music.note", 22, Ink(0.6)).Center() };
        var content = Ui.Column(18,
            Ui.Row(12, new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = cover },
                Ui.Column(2, Ui.Text(_track.DisplayTitle, Style.Headline, Ink()), Ui.Text(_track.ArtistLine, Style.Subheadline, Ink(0.7))).At(HorizontalAlignment.Stretch).Grow()),
            Ui.Column(6, [.. lines.Select(line => new TextBlock { Text = line, FontSize = 24, LineHeight = 29, FontWeight = FontWeight.Bold, LetterSpacing = Ui.Tracking(24), Foreground = Ink(), TextWrapping = TextWrapping.Wrap })]),
            Ui.Row(6, Ui.Icon("waveform", 13, Ink(0.6)).Center(), Ui.Text("Songless", Style.Caption, Ink(0.6), FontWeight.Bold)));
        content.Margin = new Thickness(24);
        return new Border
        {
            CornerRadius = new CornerRadius(24), ClipToBounds = true, Background = _dark ? Brushes.Black : Brushes.White,
            Child = new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = { new(_accent.Fade(_dark ? 0.85 : 0.45), 0), new(_accent.Fade(_dark ? 0.35 : 0.15), 1) },
                },
                Child = content,
            },
        };
    }
}
