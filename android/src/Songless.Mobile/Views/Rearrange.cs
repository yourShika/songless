using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Songless.Mobile.Views;

/// <summary>Rows that are put in order by their handles, as iOS's lists in edit mode: the row lifts off, the others make
/// room, and near the edge of the screen the list scrolls on.</summary>
public sealed class DragList : Panel
{
    private readonly int _count;
    private readonly double _extent;
    private readonly Func<int, Control> _make;
    private readonly Action<int, int> _move;
    private readonly Dictionary<int, Slot> _slots = [];
    private Control? _ghost;
    private double _grab;
    private int _from = -1, _to = -1;
    private DispatcherTimer? _scroll;
    private ScrollViewer? _scroller;
    private double _pace;
    private Point _last;

    /// <param name="move">From a row's place to the one it stands at after that.</param>
    public DragList(int count, double extent, Func<int, Control> make, Action<int, int> move)
    {
        (_count, _extent, _make, _move) = (count, extent, make, move);
        Children.Add(new Lazy(count, i => new Slot(this, i)) { Extent = extent });
        PointerMoved += (_, e) =>
        {
            if (_from < 0) return;
            _last = e.GetPosition(this);
            Follow();
            Edge(e);
        };
        PointerReleased += (_, _) => Drop(true);
        PointerCaptureLost += (_, _) => Drop(false);
    }

    private static Control Handle() => new Border { Width = 48, Background = Brushes.Transparent, Child = Ui.Icon("line.3.horizontal", 20, Look.Tertiary).Center() };

    private void Lift(int at, PointerPressedEventArgs e)
    {
        (_from, _to, _last, _grab) = (at, at, e.GetPosition(this), e.GetPosition(this).Y - at * _extent);
        _ghost = new Border
        {
            Background = Look.IsDark ? Look.Solid(Color.Parse("#E62C2C2E")) : Look.Card, CornerRadius = new CornerRadius(14), Height = _extent, IsHitTestVisible = false,
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 22, OffsetY = 6, Color = Color.FromArgb(0x50, 0, 0, 0) }), Child = Ui.Row(0, _make(at).Grow(), Handle()),
        }.Top();
        Children.Add(_ghost);
        if (_slots.TryGetValue(at, out var slot)) slot.Opacity = 0;
        Haptics.Impact();
        // The list keeps the finger: the row under it may scroll out of what is drawn. The page around it must not take it
        // for a scroll.
        e.PreventGestureRecognition();
        e.Pointer.Capture(this);
        e.Handled = true;
        Follow();
    }

    private void Follow()
    {
        var y = Math.Clamp(_last.Y - _grab, -_extent / 2, (_count - 0.5) * _extent);
        _ghost!.RenderTransform = new TranslateTransform(0, y);
        var to = Math.Clamp((int)Math.Round(y / _extent), 0, _count - 1);
        if (to == _to) return;
        _to = to;
        Haptics.Selection();
        foreach (var slot in _slots.Values) slot.Shift(ShiftOf(slot.At));
    }

    private double ShiftOf(int at) => _from < 0 || at == _from ? 0 : at > _from && at <= _to ? -_extent : at < _from && at >= _to ? _extent : 0;

    /// <summary>Scrolls while the finger is near the top or the bottom.</summary>
    private void Edge(PointerEventArgs e)
    {
        _scroller ??= this.FindAncestorOfType<ScrollViewer>();
        if (_scroller is null) return;
        var y = e.GetPosition(_scroller).Y;
        var room = _scroller.Bounds.Height;
        _pace = y < 130 ? -(130 - y) / 9 : y > room - 150 ? (y - room + 150) / 9 : 0;
        if (_pace == 0) { _scroll?.Stop(); return; }
        _scroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            var before = _scroller.Offset.Y;
            _scroller.Offset = new Vector(0, Math.Clamp(before + _pace, 0, Math.Max(0, _scroller.Extent.Height - _scroller.Viewport.Height)));
            if (_scroller.Offset.Y == before) return;
            _last = _last.WithY(_last.Y + _scroller.Offset.Y - before);
            Follow();
        });
        _scroll.Start();
    }

    private void Drop(bool takes)
    {
        if (_from < 0) return;
        var (from, to) = (_from, _to);
        _from = -1;
        _scroll?.Stop();
        Children.Remove(_ghost!);
        _ghost = null;
        foreach (var slot in _slots.Values) { slot.Opacity = 1; slot.Shift(0, atOnce: true); }
        if (takes && from != to) _move(from, to);
    }

    private sealed class Slot : Panel
    {
        private readonly Motion _shift;
        public int At { get; }

        public Slot(DragList list, int at)
        {
            At = at;
            _shift = new Motion(this, v => RenderTransform = new TranslateTransform(0, v));
            var handle = Handle();
            handle.PointerPressed += (_, e) => list.Lift(at, e);
            Children.Add(Ui.Row(0, list._make(at).Grow(), handle.Named(L.T("Move"))));
            Shift(list.ShiftOf(at), atOnce: true);
            if (list._from == at) Opacity = 0;
            this.While(() => list._slots[at] = this, () => { if (list._slots.GetValueOrDefault(at) == this) list._slots.Remove(at); });
        }

        public void Shift(double by, bool atOnce = false)
        {
            if (atOnce) _shift.Set(by);
            else if (_shift.Goal != by) _shift.Spring(by, 0.28, 0.95);
        }
    }
}

/// <summary>A row that goes when it is pulled to the left (swipeActions).</summary>
public sealed class SwipeRow : Panel
{
    private readonly Motion _side;
    private bool _down, _swiping;
    private Point _start;
    private readonly Action _act;

    /// <param name="stays">The row asks first: it comes back by itself.</param>
    public SwipeRow(Control row, Action act, string symbol = "trash", bool stays = false)
    {
        _act = act;
        ClipToBounds = true;
        var bin = new Border { Background = Look.Solid(Color.Parse("#FF453A")), Child = Ui.Icon(symbol, 22, Brushes.White).At(Avalonia.Layout.HorizontalAlignment.Right).Pad(0, 0, 28, 0), IsVisible = false };
        Children.Add(bin);
        Children.Add(row);
        var place = new TranslateTransform();
        var old = row.RenderTransform;
        _side = new Motion(this, v =>
        {
            place.X = v;
            row.RenderTransform = v == 0 ? old : place;
            bin.IsVisible = v < 0;
            // The red only beside the row, which lets the page shine through.
            bin.Margin = new Thickness(Math.Max(0, Bounds.Width + v), 0, 0, 0);
        });
        AddHandler(PointerPressedEvent, (_, e) => (_down, _swiping, _start) = (true, false, e.GetPosition(this)), RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (!_down) return;
            var d = e.GetPosition(this) - _start;
            if (!_swiping && Math.Abs(d.Y) > 14) { _down = false; return; }
            if (!_swiping && d.X < -14 && Math.Abs(d.X) > Math.Abs(d.Y) * 1.5) { _swiping = true; e.Pointer.Capture(this); }
            if (!_swiping) return;
            _side.Set(Math.Min(0, d.X));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, _) => Let(), RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerCaptureLost += (_, _) => Let();

        void Let()
        {
            _down = false;
            if (!_swiping) return;
            _swiping = false;
            if (_side.Value < -90)
            {
                Haptics.Impact();
                if (stays) { _side.Spring(0, 0.3, 0.9); _act(); }
                else _side.Ease(-Bounds.Width, 0.16, _act);
            }
            else _side.Spring(0, 0.3, 0.9);
        }
    }
}
