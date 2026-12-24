using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.PlayerViews;

/// <summary>Karaoke (LyricsStyles.swift): the sung line large and centered, filling word by word from left to right in the
/// song's color, the next line below it. Drawn with the screen's frames, and only while a word fills.</summary>
internal sealed class KaraokeLyrics : Panel
{
    private const double Size = 36;

    private readonly PlayerController _player = AppModel.Current.Player;
    private readonly ShownLyrics _shown;
    private readonly IReadOnlyList<KaraokeTiming.Line?> _timing;
    private readonly Color _accent;
    private readonly Panel _now = new(), _next = new();
    private KaraokeLine? _line;
    private readonly SteadyTime _time = new(0.5);
    private int _at = -2;
    private bool _running;

    public KaraokeLyrics(ShownLyrics shown, Color accent)
    {
        (_shown, _accent, _timing) = (shown, accent, KaraokeTiming.Lines(shown.Lyrics));
        var stage = Ui.Column(30, _now, _next).Do(c => { c.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center; c.Margin = new Thickness(28, 44, 66, 24); });  // right: the column of buttons, as the lyrics have it
        // It is taken out of what this phone plays.
        Children.Add(Ui.Column(0, Ui.Layers(stage).Grow(), AppModel.Current is { Mixer: null, IsDemo: false } ? null : new ReduceVocalsControl()));
        this.OnPlayer(Run, nameof(PlayerController.IsPlaying), nameof(PlayerController.State), nameof(PlayerController.CurrentTime));
    }

    private void Run()
    {
        if (_running) return;
        Step();
        if (!_player.IsPlaying || TopLevel.GetTopLevel(this) is not { } top) return;
        _running = true;
        top.RequestAnimationFrame(_ => { _running = false; Run(); });
    }

    private void Step()
    {
        // A tenth of a second early, so the first word starts filling on the beat.
        var now = _time.Of(_player.ExactTime, _player.IsPlaying);
        var at = KaraokeTiming.LineAt(_shown.Lyrics, now + 0.1) ?? -1;
        if (at != _at) Write(at);
        _line?.Sing(now);
    }

    private void Write(int at)
    {
        var first = _at == -2;
        _at = at;
        _line = null;
        if (at >= 0 && _timing[at] is { Words.Count: > 0 } line)
        {
            _line = new KaraokeLine(line, _accent, Size);
            var below = _shown.Below?[at];
            Put(_now, below is null ? _line : Ui.Column(10, _line, Centered(below, Size * 0.55, FontWeight.SemiBold, 0.8)), first ? 0 : 24);
        }
        else Put(_now, Centered("♪", Size, FontWeight.ExtraBold, 0.6), 0);
        var next = Enumerable.Range(at + 1, _shown.Lyrics.Lines.Count - at - 1).FirstOrDefault(i => _shown.Lyrics.Lines[i].Text.Length > 0, -1);
        if (next < 0) _next.Children.Clear();
        else Put(_next, Centered(_shown.Lyrics.Lines[next].Text, Size * 0.6, FontWeight.Bold, 0.5), first ? 0 : 16);
    }

    private static TextBlock Centered(string text, double size, FontWeight weight, double opacity) => new()
    {
        Text = text, FontSize = size, LineHeight = size * 1.2, FontWeight = weight, LetterSpacing = Ui.Tracking(size), Foreground = Look.White(opacity), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
    };

    /// <summary>The new line fades in from a little below.</summary>
    private void Put(Panel place, Control view, double from)
    {
        place.Children.Clear();
        place.Children.Add(view);
        if (from <= 0) return;
        var slide = new TranslateTransform();
        view.RenderTransform = slide;
        var come = new Motion(this, v => { view.Opacity = v; slide.Y = (1 - v) * from; });
        come.Set(0);
        come.Spring(1, 0.35, 1);
    }
}

/// <summary>Karaoke's experimental Reduce Vocals slider.</summary>
internal sealed class ReduceVocalsControl : Panel
{
    public ReduceVocalsControl()
    {
        var model = AppModel.Current;
        Margin = new Thickness(28, 0, 28, 10);
        var percent = Ui.Text("", Style.Subheadline, Look.White(0.7));
        var about = Ui.Text(L.T("Lowers what's sung in the middle of the mix. Works best on studio recordings."), Style.Caption, Look.White(0.65), lines: 3);
        void Now()
        {
            percent.Text = Math.Round(model.ReduceVocals * 100) + " %";
            about.Opacity = model.ReduceVocals > 0 ? 1 : 0;
        }
        var slider = new Views.Slider(model.ReduceVocals, 0, 1, 0.01) { Ink = Brushes.White, Changed = v => { model.ReduceVocals = v; Now(); } };
        Children.Add(Ui.Column(4,
            Ui.Row(8, Ui.Icon("mic.slash", 17, Brushes.White), Ui.Text(L.T("Reduce Vocals"), Style.Subheadline, Brushes.White, FontWeight.SemiBold),
                Ui.Rounded(Ui.Text(L.T("Experimental"), Style.Caption2, Brushes.White, FontWeight.Bold), Look.White(0.16), 9, new Thickness(6, 2)).Do(b => b.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center), Ui.Spacer(), percent),
            slider.Named(L.T("Reduce Vocals")), about));
        Now();
    }
}

/// <summary>The sung line: each word white until it's sung, then filled with the song's color from its left edge.</summary>
internal sealed class KaraokeLine : Control
{
    private readonly KaraokeTiming.Line _line;
    private readonly IBrush _accent;
    private readonly double _size;
    private readonly double[] _sung;
    private (TextLayout Quiet, TextLayout Loud, Point At)[] _words = [];

    public KaraokeLine(KaraokeTiming.Line line, Color accent, double size)
    {
        (_line, _accent, _size, _sung) = (line, Look.Solid(accent), size, new double[line.Words.Count]);
        this.Named(string.Join(' ', line.Words.Select(w => w.Text)));
    }

    public void Sing(double now)
    {
        var changed = false;
        for (var i = 0; i < _sung.Length; i++)
        {
            var sung = _line.Words[i].Progress(now);
            if (Math.Abs(sung - _sung[i]) < 0.0005) continue;
            _sung[i] = sung;
            changed = true;
        }
        if (changed) InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available)
    {
        var face = new Typeface(TextElement.GetFontFamily(this), weight: FontWeight.ExtraBold);
        var wide = double.IsFinite(available.Width) ? available.Width : 10_000;
        TextLayout Set(string text, IBrush brush) => new(text, face, _size, brush, letterSpacing: Ui.Tracking(_size), maxWidth: wide, textWrapping: TextWrapping.Wrap);
        _words = [.. _line.Words.Select(w => (Set(w.Text, Look.White(0.55)), Set(w.Text, _accent), default(Point)))];
        double x = 0, y = 0, tall = 0;
        var start = 0;
        void EndRow(int end)
        {
            var left = (wide - x) / 2;
            for (var i = start; i < end; i++) _words[i].At = new Point(_words[i].At.X + left, y);
            (x, y, tall, start) = (0, y + tall + _size * 0.1, 0, end);
        }
        for (var i = 0; i < _words.Length; i++)
        {
            var size = _words[i].Quiet;
            if (i > start && x + _size * 0.27 + size.WidthIncludingTrailingWhitespace > wide) EndRow(i);
            if (i > start) x += _size * 0.27;
            _words[i].At = new Point(x, 0);
            x += size.WidthIncludingTrailingWhitespace;
            tall = Math.Max(tall, size.Height);
        }
        EndRow(_words.Length);
        return new Size(wide, Math.Max(0, y - _size * 0.1));
    }

    public override void Render(DrawingContext context)
    {
        for (var i = 0; i < _words.Length; i++)
        {
            var (quiet, loud, at) = _words[i];
            var sung = _sung[i];
            if (sung < 1) quiet.Draw(context, at);
            if (sung <= 0) continue;
            if (sung >= 1) { loud.Draw(context, at); continue; }
            // Opaque up to the sung part, then a short soft edge.
            const double edge = 0.14;
            var to = Math.Min(1, sung * (1 + edge));
            var sweep = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new(Colors.Black, Math.Max(0, to - edge)), new(Colors.Transparent, to) },
            };
            var box = new Rect(at.X, at.Y - _size * 0.1, quiet.WidthIncludingTrailingWhitespace, quiet.Height + _size * 0.2);
            using (context.PushOpacityMask(sweep, box)) loud.Draw(context, at);
        }
    }
}
