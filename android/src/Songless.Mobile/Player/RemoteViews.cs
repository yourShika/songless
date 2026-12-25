using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.Devices;

namespace Songless.Mobile.PlayerViews;

/// <summary>The line of another device's song: like this phone's own <see cref="Scrubber"/>, the place sent when the finger
/// lifts.</summary>
public sealed class RemoteScrubber : Control
{
    private readonly RemoteClock _clock;
    private readonly HubService _hub;
    private readonly Motion _grow;
    private readonly DispatcherTimer _tick;
    private double? _drag;
    private double _length;

    public RemoteScrubber(HubService hub, RemoteClock clock)
    {
        (_hub, _clock) = (hub, clock);
        Height = 46;
        _grow = new Motion(this, _ => InvalidateVisual());
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => { if (_drag is null && IsEffectivelyVisible) InvalidateVisual(); }) { IsEnabled = false };
        PointerPressed += (_, e) => { if (_length <= 0) return; _drag = At(e); e.Pointer.Capture(this); _grow.Spring(1, 0.25, 0.8); e.Handled = true; InvalidateVisual(); };
        PointerMoved += (_, e) => { if (_drag is null) return; _drag = At(e); InvalidateVisual(); };
        PointerReleased += (_, _) => Let(true);
        PointerCaptureLost += (_, _) => Let(false);
        DetachedFromVisualTree += (_, _) => _tick.Stop();
    }

    public void Show(RemotePlayback remote)
    {
        _length = (remote.Track.DurationMs ?? 0) / 1000.0;
        // It only moves while the device plays.
        _tick.IsEnabled = remote.State.IsPlaying;
        InvalidateVisual();
    }

    private double At(PointerEventArgs e) => Math.Clamp(e.GetPosition(this).X / Math.Max(1, Bounds.Width), 0, 1);

    private void Let(bool take)
    {
        if (_drag is not { } at) return;
        _drag = null;
        _grow.Spring(0, 0.3, 0.85);
        if (take) _clock.Seek(at * _length);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var seconds = _drag is { } d ? d * _length : _hub.Remote is { } remote ? _clock.Now(remote) : 0;
        var part = _length > 0 ? Math.Clamp(seconds / _length, 0, 1) : 0;
        var (tall, y) = (4 + 2 * _grow.Value, 14.0);
        var line = new Rect(0, y - tall / 2, Bounds.Width, tall);
        context.DrawRectangle(Look.White(0.24), null, new RoundedRect(line, tall / 2));
        context.DrawRectangle(Brushes.White, null, new RoundedRect(line.WithWidth(Math.Max(tall, Bounds.Width * part)), tall / 2));
        var knob = 12 + 4 * _grow.Value;
        context.DrawEllipse(Brushes.White, null, new Point(Math.Max(knob / 2, Math.Min(Bounds.Width * part, Bounds.Width - knob / 2)), y), knob / 2, knob / 2);
        Draw(Ui.Clock(seconds), false);
        Draw(_length > 0 ? "-" + Ui.Clock(Math.Max(0, _length - seconds)) : "--:--", true);

        void Draw(string words, bool right)
        {
            var text = new FormattedText(words, L.Culture, FlowDirection.LeftToRight, new Typeface("fonts:Inter#Inter", weight: FontWeight.Medium), 12, Look.White(0.6));
            text.SetFontFeatures([FontFeature.Parse("tnum")]);
            context.DrawText(text, new Point(right ? Bounds.Width - text.Width : 0, 27));
        }
    }
}

/// <summary>The lyrics of the song another device plays, looked up here and following its clock; a tap on a line goes there.</summary>
public sealed class RemoteLyricsView : Panel
{
    private readonly AppModel _model;
    private readonly RemoteClock _clock;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    private readonly LyricsScroll _follow;
    /// <summary>The other device answers a jump up to this much behind the place asked for (<see cref="RemoteClock"/>).</summary>
    private readonly SteadyTime _time = new(1.2);
    private readonly DispatcherTimer _tick;
    private readonly List<(TextBlock Text, ScaleTransform Size)> _lines = [];
    private Lyrics? _lyrics;
    private string? _song;
    private Track? _track;
    /// <summary>What shows, with or without times.</summary>
    private Lyrics? _found;
    private int _at = -2;
    private long _handUntil;

    public RemoteLyricsView(AppModel model, RemoteClock clock)
    {
        (_model, _clock) = (model, clock);
        _follow = new LyricsScroll(this, _scroll);
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => Follow(false)) { IsEnabled = false };
        OpacityMask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(Colors.Transparent, 0), new(Colors.Black, 0.11), new(Colors.Black, 0.92), new(Colors.Transparent, 1) },
        };
        // Scrolling by hand stops the following for a moment.
        _scroll.AddHandler(PointerMovedEvent, (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Pointer.Type == PointerType.Touch) { _handUntil = Environment.TickCount64 + 4000; Run(); } }, RoutingStrategies.Tunnel);
        _follow.Moved += () => { if (_handUntil > 0) _follow.Leave(); };
        SizeChanged += (_, _) => Again();
        this.While(() => { model.Hub.Changed += Now; Now(); }, () => { model.Hub.Changed -= Now; _tick.Stop(); });
        this.While(() => model.Lyrics.Changed += AskAgain, () => model.Lyrics.Changed -= AskAgain);
    }

    /// <summary>After a Private Session, for one of the listener's files: lyrics that show stay until there are others.</summary>
    private void AskAgain(string id)
    {
        if (_track is { } track && track.Id == id && _song is { } song && OpenMusic.Core.Library.OwnShare.IsOwnOrFor(track) && !_model.Lyrics.Knows(track)) Load(track, song, _found);
    }

    private void Now()
    {
        if (_model.Hub.Remote is not { } remote) return;
        if (HubTracks.Key(remote.Track) != _song)
        {
            (_song, _track, _found) = (HubTracks.Key(remote.Track), HubTracks.FromHub(remote.Track), null);
            Load(_track, _song);
        }
        Run();
        Follow(false);
    }

    /// <summary>While it plays, and until the lines are back from where the listener looked.</summary>
    private void Run() => _tick.IsEnabled = _lyrics is not null && (_handUntil > 0 || _model.Hub.Remote?.State.IsPlaying == true);

    private void Put(Control view)
    {
        Children.Clear();
        _lines.Clear();
        (_lyrics, _at) = (null, -2);
        Children.Add(view);
    }

    private async void Load(Track? track, string song, Lyrics? shown = null)
    {
        if (shown is null) Put(new Spinner { Width = 30, Height = 30, Foreground = Look.White(0.7) }.Center());
        var lyrics = shown;
        try { if (track is not null) lyrics = await _model.Lyrics.LoadAsync(track); }
        catch (Exception e) { Log.Error("lyrics for another device", e); }
        if (song != _song || shown is not null && lyrics?.Lines.SequenceEqual(shown.Lines) == true) return;
        _found = lyrics is { Lines.Count: > 0 } ? lyrics : null;
        if (lyrics is not { Lines.Count: > 0 })
        {
            Put(Ui.Column(10, Ui.Icon("quote.bubble", 44, Look.White(0.5)).Center(), Ui.Text(L.T("No Lyrics"), Style.Title3, Brushes.White, FontWeight.Bold).Centered(),
                Ui.Text(L.T("Lyrics aren't available for this song."), Style.Subheadline, Look.White(0.6), lines: 3).Centered()).At(HorizontalAlignment.Center).Pad(36, 0, 36, 60));
            return;
        }
        var column = new Stack { Margin = lyrics.IsSynced ? new Thickness(24, 140, 24, 320) : new Thickness(24, 56, 24, 60), Spacing = lyrics.IsSynced ? 0 : 14 };
        Put(_scroll);
        _scroll.Content = column;
        _follow.Set(0);
        foreach (var line in lyrics.Lines)
        {
            if (!lyrics.IsSynced)
            {
                column.Children.Add(Ui.Text(line.Text, Style.Title3, Look.White(0.85), FontWeight.SemiBold, 0));
                continue;
            }
            var size = new ScaleTransform(0.95, 0.95);
            // A pause in the singing is a line of its own.
            var text = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text, FontSize = 30, LineHeight = 36, FontWeight = FontWeight.Bold, LetterSpacing = Ui.Tracking(30), Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap,
                Opacity = 0.5, RenderTransform = size, RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative), Margin = new Thickness(0, 13),
            };
            _lines.Add((text, size));
            column.Children.Add(new Press { Shrink = 1, Dim = 0.7, Child = text, OnTap = () => { if (line.Time is { } time) { Haptics.Selection(); _handUntil = 0; Run(); _time.Forget(); _clock.Seek(time); } } });
        }
        if (lyrics.Source is { } source) column.Children.Add(Ui.Text(L.F("Lyrics: %@", source), Style.Footnote, Look.White(0.5)).Pad(0, 16, 0, 0));
        if (!lyrics.IsSynced) return;
        _lyrics = lyrics;
        Run();
        column.SizeChanged += (_, _) => Again();
        Again();
    }

    private void Again() => Dispatcher.UIThread.Post(() => Follow(true), DispatcherPriority.Background);

    private void Follow(bool atOnce)
    {
        if (_lyrics is null || _lines.Count == 0) return;
        if (_handUntil > 0)
        {
            if (Environment.TickCount64 < _handUntil) return;
            (_handUntil, _at) = (0, -2);
            Run();
        }
        if (!IsEffectivelyVisible || _model.Hub.Remote is not { } remote) return;
        var now = _lyrics.LineIndex(_time.Of(_clock.Now(remote), remote.State.IsPlaying) + 0.25) ?? -1;
        if (now == _at && !atOnce) return;
        var next = _at != -2 && Math.Abs(now - _at) == 1;
        _at = now;
        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i].Text.Opacity = i == now ? 1 : 0.5;
            _lines[i].Size.ScaleX = _lines[i].Size.ScaleY = i == now ? 1 : 0.95;
        }
        var line = (Control)_lines[Math.Max(0, now)].Text.Parent!;
        var goal = now < 0 ? 0 : Math.Clamp(line.Bounds.Center.Y + 140 - Bounds.Height * 0.32, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height));
        if (atOnce) _follow.Set(goal);
        else _follow.Go(goal, next);
    }
}
