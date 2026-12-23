using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Songless.Mobile.Views;

/// <summary>Rows, a grid or a sideways row of cards that makes only what is near the screen: a list of thousands of songs
/// costs as much as a short one.</summary>
public sealed class Lazy : Panel
{
    private readonly Dictionary<int, Control> _live = [];
    private Rect _seen;
    private int _first, _last = -1, _columns = 1;
    private double _cell, _line;
    private int _count;

    public Lazy(int count, Func<int, Control> make)
    {
        (_count, Make) = (count, make);
        EffectiveViewportChanged += (_, e) =>
        {
            _seen = e.EffectiveViewport;
            if (Find()) InvalidateMeasure();
        };
    }

    public Func<int, Control> Make { get; set; }
    /// <summary>One row's height, or a card's width when <see cref="Horizontal"/>.</summary>
    public double Extent { get; init; } = 60;
    /// <summary>A sideways row's height.</summary>
    public double Tall { get; init; }
    public bool Horizontal { get; init; }
    /// <summary>A grid with as many columns as fit at this width; 0 is a list.</summary>
    public double MinCell { get; init; }
    /// <summary>What a grid's cell has below its square.</summary>
    public double Below { get; init; }
    public double Spacing { get; init; }
    public double LineSpacing { get; init; }
    /// <summary>The end is near: time to load more.</summary>
    public Action? NearEnd { get; set; }
    /// <summary>A cell that stays while it is out of sight: the one a finger drags along while the list scrolls.</summary>
    public int Holding { get; set; } = -1;

    /// <summary>More items at the end; those shown stay.</summary>
    public int Count
    {
        get => _count;
        set
        {
            _count = value;
            _last = -1;
            Find();
            InvalidateMeasure();
        }
    }

    /// <summary>The items changed: everything on screen is made anew.</summary>
    public void Refresh(int count)
    {
        foreach (var view in _live.Values) Children.Remove(view);
        _live.Clear();
        Count = count;
    }

    /// <summary>Items came, went or moved: those on screen stay, at the place <paramref name="now"/> says for the one they had.
    /// -1: it is gone, or is made anew.</summary>
    public void Move(int count, Func<int, int> now)
    {
        var live = _live.ToList();
        _live.Clear();
        foreach (var (index, view) in live)
            if (now(index) is >= 0 and var at) _live[at] = view;
            else Children.Remove(view);
        Count = count;
    }

    private bool Find()
    {
        int first, last;
        if (_seen.Width <= 0 && _seen.Height <= 0) return false;
        if (Horizontal)
        {
            var step = Extent + Spacing;
            first = (int)Math.Floor((_seen.X - 60) / step);
            last = (int)Math.Ceiling((_seen.Right + 160) / step);
        }
        else
        {
            if (_line <= 0) return false;
            var step = _line + LineSpacing;
            first = (int)Math.Floor((_seen.Y - 250) / step) * _columns;
            last = ((int)Math.Ceiling((_seen.Bottom + 350) / step) + 1) * _columns - 1;
        }
        (first, last) = (Math.Clamp(first, 0, Math.Max(0, _count)), Math.Min(_count - 1, last));
        if (first == _first && last == _last) return false;
        (_first, _last) = (first, last);
        if (_last >= _count - 12) NearEnd?.Invoke();
        return true;
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Horizontal)
        {
            if (_seen == default) (_first, _last) = (0, Math.Min(_count - 1, 3));
        }
        else
        {
            var width = double.IsInfinity(available.Width) ? 360 : available.Width;
            _columns = MinCell > 0 ? Math.Max(1, (int)((width + Spacing) / (MinCell + Spacing))) : 1;
            _cell = (width - Spacing * (_columns - 1)) / _columns;
            _line = MinCell > 0 ? _cell + Below : Extent;
            if (_seen == default) (_first, _last) = (0, Math.Min(_count - 1, 14));
            else Find();
        }
        foreach (var (index, view) in _live.Where(p => (p.Key < _first || p.Key > _last) && p.Key != Holding).ToList())
        {
            _live.Remove(index);
            Children.Remove(view);
        }
        for (var i = _first; i <= _last; i++)
        {
            if (!_live.ContainsKey(i))
            {
                var view = Make(i);
                _live[i] = view;
                Children.Add(view);
            }
            _live[i].Measure(Horizontal ? new Size(Extent, Tall) : new Size(_cell, _line));
        }
        if (Horizontal) return new Size(Math.Max(0, _count * (Extent + Spacing) - Spacing), Tall);
        var lines = (_count + _columns - 1) / _columns;
        return new Size(double.IsInfinity(available.Width) ? _cell : available.Width, Math.Max(0, lines * (_line + LineSpacing) - LineSpacing));
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (var (i, view) in _live)
            view.Arrange(Horizontal
                ? new Rect(i * (Extent + Spacing), 0, Extent, final.Height)
                : new Rect(i % _columns * (_cell + Spacing), i / _columns * (_line + LineSpacing), _cell, _line));
        return final;
    }
}
