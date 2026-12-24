using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>The lines follow the song, the sung one a third down the screen. Scrolling by hand stops that for a moment; a
/// tap on a line goes there, or says that it is sung now while the lyrics are being moved.</summary>
internal sealed class SyncedLyrics : Panel
{
    private const double Lead = 0.25, Above = 140;

    private readonly PlayerController _player = AppModel.Current.Player;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    private readonly LyricsScroll _follow;
    private readonly SteadyTime _time = new(0.5);
    private readonly List<LyricRow> _rows = [];
    private readonly DispatcherTimer _tick;
    private int _at = -2;
    private long _handUntil;
    private bool _touched;

    public SyncedLyrics(ShownLyrics shown, string style, Color accent)
    {
        Lyrics = shown.Lyrics;
        _follow = new LyricsScroll(this, _scroll);
        LyricsView.FadeEdges(_scroll);
        var column = new Stack { Margin = new Thickness(24, Above, 60, 320) };
        for (var i = 0; i < Lyrics.Lines.Count; i++)
        {
            var at = i;
            var row = new LyricRow(Lyrics.Lines[i].Text, shown.Below?[i], style, accent) { OnTap = () => Tapped(at) };
            _rows.Add(row);
            column.Children.Add(row);
        }
        if (LyricsView.Credit(Lyrics) is { } credit) column.Children.Add(credit);
        _scroll.Content = column;
        Children.Add(_scroll);
        _scroll.AddHandler(PointerPressedEvent, (_, _) => _touched = true, RoutingStrategies.Tunnel);
        _follow.Moved += () =>
        {
            if (!_touched) return;
            _follow.Leave();
            var started = _handUntil == 0;
            _handUntil = Environment.TickCount64 + 4000;
            // All lines alike while the listener looks around.
            if (started) _at = -2;
            Run();
        };
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Input, (_, _) => { Follow(false); Run(); });
        _tick.Stop();
        this.OnPlayer(Run, nameof(PlayerController.IsPlaying), nameof(PlayerController.State));
        // A jump at once: the timer stands still while paused, and Pause right after a jump stops it before it looked.
        this.OnPlayer(() => Follow(false), nameof(PlayerController.CurrentTime));
        // Other heights, another place: it doesn't wait for the next line.
        void Again() => Dispatcher.UIThread.Post(() => Follow(true), DispatcherPriority.Background);
        SizeChanged += (_, _) => Again();
        column.SizeChanged += (_, _) => Again();
        this.While(Again, _tick.Stop);
    }

    /// <summary>Moved by the listener: the same lines at other times.</summary>
    public Lyrics Lyrics { get; set { field = value; Follow(false); } }

    /// <summary>A tap means "sung now", told with the line's time.</summary>
    public Action<double>? SungNow { get; set; }

    private void Run() => _tick.IsEnabled = TopLevel.GetTopLevel(this) is not null && (_player.IsPlaying || _handUntil > 0);

    private void Tapped(int line)
    {
        if (Lyrics.Lines[line].Time is not { } time) return;
        Haptics.Selection();
        (_handUntil, _touched, _at) = (0, false, -2);
        _time.Forget();
        if (SungNow is { } told) { told(time); return; }
        _player.Seek(time);
        if (!_player.IsPlaying) _player.Resume();
    }

    private void Follow(bool atOnce)
    {
        if (_rows is not { Count: > 0 } || Bounds.Height <= 0) return;
        var now = Lyrics.LineIndex(_time.Of(_player.ExactTime, _player.IsPlaying) + Lead) ?? -1;
        var byHand = _handUntil > 0;
        if (byHand && Environment.TickCount64 > _handUntil)
        {
            (_handUntil, _touched, byHand) = (0, false, false);
            _at = -2;
        }
        if (now == _at && !atOnce) return;
        var next = _at != -2 && Math.Abs(now - _at) == 1;
        _at = now;
        // No line yet: the top.
        var goal = now < 0 ? 0 : Math.Max(0, _rows[now].Bounds.Center.Y + Above - Bounds.Height * 0.32);
        goal = Math.Min(goal, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height));
        var far = !byHand && !atOnce && _follow.IsFar(goal, next);
        for (var i = 0; i < _rows.Count; i++)
        {
            // After a jump only what is still on screen changes softly; the lines there come lit.
            var box = _rows[i].Bounds;
            _rows[i].Show(i.CompareTo(now), byHand ? 0 : Math.Abs(i - Math.Max(0, now)), atOnce || far && !_follow.Shows(box.Top + Above, box.Bottom + Above));
        }
        if (byHand) return;
        if (atOnce) _follow.Set(goal);
        else _follow.Go(goal, next);
    }
}
