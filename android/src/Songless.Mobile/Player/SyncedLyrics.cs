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
    private readonly Motion _follow;
    private readonly List<LyricRow> _rows = [];
    private readonly DispatcherTimer _tick;
    private int _at = -2;
    private long _handUntil;
    private bool _touched;

    public SyncedLyrics(ShownLyrics shown, string style, Color accent)
    {
        Lyrics = shown.Lyrics;
        _follow = new Motion(this, v => _scroll.Offset = new Vector(0, v));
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
        _scroll.ScrollChanged += (_, _) =>
        {
            if (_follow.IsRunning || !_touched) return;
            var started = _handUntil == 0;
            _handUntil = Environment.TickCount64 + 4000;
            // All lines alike while the listener looks around.
            if (started) _at = -2;
            Run();
        };
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Input, (_, _) => { Follow(false); Run(); });
        _tick.Stop();
        this.OnPlayer(Run, nameof(PlayerController.IsPlaying), nameof(PlayerController.State));
        // Wound while paused: the timer stands still then.
        this.OnPlayer(() => { if (!_tick.IsEnabled) Follow(false); }, nameof(PlayerController.CurrentTime));
        this.While(() => Dispatcher.UIThread.Post(() => Follow(true), DispatcherPriority.Background), _tick.Stop);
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
        if (SungNow is { } told) { told(time); return; }
        _player.Seek(time);
        if (!_player.IsPlaying) _player.Resume();
    }

    private void Follow(bool atOnce)
    {
        if (_rows is not { Count: > 0 } || Bounds.Height <= 0) return;
        var now = Lyrics.LineIndex(_player.ExactTime + Lead) ?? -1;
        var byHand = _handUntil > 0;
        if (byHand && Environment.TickCount64 > _handUntil)
        {
            (_handUntil, _touched, byHand) = (0, false, false);
            _at = -2;
        }
        if (now == _at && !atOnce) return;
        _at = now;
        for (var i = 0; i < _rows.Count; i++) _rows[i].Show(i.CompareTo(now), byHand ? 0 : Math.Abs(i - Math.Max(0, now)), atOnce);
        if (byHand) return;
        // No line yet: the top.
        var goal = now < 0 ? 0 : Math.Max(0, _rows[now].Bounds.Center.Y + Above - Bounds.Height * 0.32);
        goal = Math.Min(goal, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height));
        if (atOnce) { _follow.Set(goal); return; }
        _follow.Set(_scroll.Offset.Y);
        _follow.Spring(goal, 0.6, 1);
    }
}
