using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>The lyrics (LyricsView.swift): large lines that follow the song, the one sung bright, the rest faded and
/// blurred the further away they are. Scrolling by hand stops the following for a moment; a tap on a line goes there.</summary>
public sealed partial class LyricsView : Panel
{
    private const double Lead = 0.25;

    private readonly AppModel _model;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    private readonly Motion _follow;
    private readonly List<LineView> _lines = [];
    private Lyrics? _lyrics;
    private Track? _track;
    private int _at = -2;
    private long _handUntil;
    private DispatcherTimer? _tick;

    public LyricsView(AppModel model)
    {
        _model = model;
        _follow = new Motion(this, v => _scroll.Offset = new Vector(0, v));
        // Faded at both edges.
        OpacityMask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(Colors.Transparent, 0), new(Colors.Black, 0.11), new(Colors.Black, 0.92), new(Colors.Transparent, 1) },
        };
        this.OnPlayer(Load, nameof(PlayerController.Current));
        _scroll.AddHandler(PointerPressedEvent, (_, _) => { _touched = true; }, RoutingStrategies.Tunnel);
        _scroll.ScrollChanged += (_, _) =>
        {
            if (_follow.IsRunning || !_touched || _lyrics is null) return;
            if (_handUntil == 0) foreach (var line in _lines) line.Blurred(0);
            _handUntil = Environment.TickCount64 + 4000;
        };
    }

    private bool _touched;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Input, (_, _) => Follow(false));
        _tick.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _tick?.Stop();
    }

    private async void Load()
    {
        if (_model.Player.Current is not { } track || track.Id == _track?.Id) return;
        _track = track;
        if (!_model.Lyrics.Knows(track))
            Put(new Spinner { Width = 30, Height = 30, Foreground = Look.White(0.7) }.Center());
        var lyrics = await _model.Lyrics.LoadAsync(track);
        if (_track?.Id != track.Id) return;
        Write(lyrics);
    }

    private void Put(Control view)
    {
        Children.Clear();
        _lines.Clear();
        Children.Add(view);
    }

    private void Write(Lyrics? lyrics)
    {
        _lyrics = null;
        _at = -2;
        if (lyrics is null || lyrics.Lines.Count == 0)
        {
            Put(Ui.Column(10, Ui.Icon("quote.bubble", 44, Look.White(0.5)).Center(), Ui.Text(L.T("No Lyrics"), Style.Title3, Brushes.White, FontWeight.Bold).Centered(),
                Ui.Text(L.T("Lyrics aren't available for this song."), Style.Subheadline, Look.White(0.6), lines: 3).Centered()).At(HorizontalAlignment.Center).Pad(36, 0, 36, 60));
            return;
        }
        var column = new Stack();
        Put(_scroll);
        _scroll.Content = column;
        _scroll.Offset = default;
        if (!lyrics.IsSynced)
        {
            column.Spacing = 14;
            column.Margin = new Thickness(24, 56, 24, 60);
            foreach (var line in lyrics.Lines) column.Children.Add(Ui.Text(line.Text, Style.Title3, Look.White(0.85), FontWeight.SemiBold, 0));
            Source(lyrics, column);
            return;
        }
        _lyrics = lyrics;
        column.Margin = new Thickness(24, 140, 24, 320);
        for (var i = 0; i < lyrics.Lines.Count; i++)
        {
            var time = lyrics.Lines[i].Time;
            var line = new LineView(lyrics.Lines[i].Text) { OnTap = () => { if (time is { } t) { Haptics.Selection(); _handUntil = 0; _touched = false; _model.Player.Seek(t); if (!_model.Player.IsPlaying) _model.Player.Resume(); } } };
            _lines.Add(line);
            column.Children.Add(line);
        }
        Source(lyrics, column);
        Dispatcher.UIThread.Post(() => Follow(true), DispatcherPriority.Background);
    }

    private static void Source(Lyrics lyrics, Stack column)
    {
        if (lyrics.Source is { } source) column.Children.Add(Ui.Text(L.F("Lyrics: %@", source), Style.Footnote, Look.White(0.5)).Pad(0, 16, 0, 0));
    }

    private void Follow(bool atOnce)
    {
        if (_lyrics is null || _lines.Count == 0) return;
        var now = _lyrics.LineIndex(_model.Player.ExactTime + Lead) ?? -1;
        var byHand = _handUntil > 0;
        if (byHand && Environment.TickCount64 > _handUntil)
        {
            (_handUntil, _touched, byHand) = (0, false, false);
            _at = -2;
        }
        if (now == _at && !atOnce) return;
        _at = now;
        for (var i = 0; i < _lines.Count; i++) _lines[i].Show(i.CompareTo(now), byHand ? 0 : Math.Abs(i - now), atOnce);
        if (byHand) return;
        var line = _lines[Math.Max(0, now)];
        var goal = now < 0 ? 0 : Math.Max(0, line.Bounds.Center.Y + 140 - Bounds.Height * 0.32);
        goal = Math.Min(goal, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height));
        if (atOnce) { _follow.Set(goal); return; }
        _follow.Set(_scroll.Offset.Y);
        _follow.Spring(goal, 0.6, 1);
    }

    /// <summary>One line, at its full size while sung, a little smaller otherwise.</summary>
    private sealed class LineView : Press
    {
        private readonly TextBlock _text;
        private readonly Motion _light;
        private readonly ScaleTransform _size = new(0.95, 0.95);
        private double _blur = -1, _from = 0.56, _to = 0.56;
        private bool _on;

        public LineView(string text)
        {
            (Shrink, Dim) = (1, 0.7);
            // A pause in the singing is a line of its own.
            var words = string.IsNullOrWhiteSpace(text) ? "♪" : text;
            _text = new TextBlock
            {
                Text = words, FontSize = 30, LineHeight = 36, FontWeight = FontWeight.Bold, LetterSpacing = Ui.Tracking(30), Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap,
                Opacity = 0.56, RenderTransform = _size, RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative), Margin = new Thickness(0, 13),
            };
            Child = _text;
            _light = new Motion(this, v =>
            {
                _text.Opacity = _from + (_to - _from) * Math.Clamp(v, 0, 1);
                var s = _on ? 0.95 + 0.05 * v : 1 - 0.05 * Math.Min(1, v);
                if (_on || _size.ScaleX > 0.951) (_size.ScaleX, _size.ScaleY) = (s, s);
            });
        }

        /// <param name="where">-1 sung, 0 now, 1 to come.</param>
        public void Show(int where, int distance, bool atOnce)
        {
            Blurred(distance > 1 && !Motion.Reduced ? Math.Min(2.4, (distance - 1) * 0.8) : 0);
            var (on, to) = (where == 0, where == 0 ? 1 : where < 0 ? 0.5 : 0.56);
            if (on == _on && Math.Abs(to - _to) < 0.001 && !atOnce) return;
            (_from, _to, _on) = (_text.Opacity, to, on);
            if (atOnce) { _light.Set(1); (_size.ScaleX, _size.ScaleY) = on ? (1, 1) : (0.95, 0.95); return; }
            _light.Set(0);
            _light.Spring(1, 0.4, 1);
        }

        public void Blurred(double radius)
        {
            if (Math.Abs(radius - _blur) < 0.01) return;
            _blur = radius;
            _text.Effect = radius <= 0 ? null : new ImmutableBlurEffect(radius * 2);
        }
    }
}
