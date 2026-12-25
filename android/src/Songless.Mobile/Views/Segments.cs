using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Songless.Mobile.Views;

/// <summary>iOS's segmented control: a few choices side by side, the thumb sliding to the one taken.</summary>
public sealed class Segments : Panel
{
    private readonly Border _track, _thumb;
    private readonly Press[] _cells;
    private readonly TextBlock[] _words;
    private readonly Motion _slide;
    private readonly bool _calm, _hugs;
    private double[] _widths = [];
    private int _at;

    /// <param name="calm">The transition editor's: flatter, grey but for the one taken, and a long word has more room than a short
    /// one.</param>
    /// <param name="hugs">Only as wide as its words, else over the whole width.</param>
    /// <param name="dots">A colour for each, before its word.</param>
    public Segments(IReadOnlyList<string> names, int at, Action<int> changed, bool dark = false, double height = 36, IReadOnlyList<string>? spoken = null, bool calm = false, bool hugs = false, IReadOnlyList<Color>? dots = null)
    {
        (_at, _calm, _hugs, Height) = (at, calm, hugs, height);
        var round = calm ? 10 : height / 2;
        _track = new Border { CornerRadius = new CornerRadius(round), Background = calm ? Look.White(0.08) : dark ? Look.White(0.12) : Look.Fill };
        _thumb = new Border { CornerRadius = new CornerRadius(round - 2), Background = calm ? Look.White(0.2) : dark || Look.IsDark ? Look.Solid(Color.Parse("#636366")) : Brushes.White };
        _words = [.. names.Select(name => Ui.Text(name, Style.Subheadline, dark ? Brushes.White : null, calm ? FontWeight.Medium : FontWeight.SemiBold))];
        _cells = [.. _words.Select((words, i) => new Press
        {
            Shrink = 1, IsChecked = i == at, OnTap = () =>
            {
                if (_at == i) return;
                Haptics.Selection();
                Choose(i);
                changed(i);
            },
            Child = new Fit { Child = dots is null ? words : Ui.Row(6, new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = Look.Solid(dots[i]), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, words) }
                .Center().PadX(hugs ? 12 : calm ? 6 : names.Count > 3 ? 4 : 10),
        }.Named((spoken ?? names)[i]))];
        // (drawn lower than a finger needs)
        if (calm) foreach (var cell in _cells) cell.Reach(0, Math.Max(0, (48 - height) / 2));
        _slide = new Motion(this, _ => InvalidateArrange());
        _slide.Set(at);
        Children.Add(_track);
        Children.Add(_thumb);
        Children.AddRange(_cells);
        Ink();
    }

    /// <summary>The one taken is another one, without a tap.</summary>
    public void Choose(int at)
    {
        if (at == _at) return;
        _slide.Spring(_at = at, 0.3, 0.9);
        for (var i = 0; i < _cells.Length; i++) _cells[i].IsChecked = i == at;
        Ink();
    }

    private void Ink()
    {
        if (_calm) for (var i = 0; i < _words.Length; i++) _words[i].Foreground = i == _at ? Brushes.White : Look.White(0.6);
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var cell in _cells) cell.Measure(new Size(double.PositiveInfinity, available.Height));
        var own = _cells.Select(c => c.DesiredSize.Width).ToArray();
        var (all, most) = (own.Sum(), own.Max());
        var wide = double.IsInfinity(available.Width) || _hugs && all < available.Width ? _hugs ? all : most * own.Length : available.Width;
        _widths = [.. own.Select(w => !_hugs && (!_calm || most <= wide / own.Length) ? wide / own.Length : all <= wide ? w + (wide - all) / own.Length : w * wide / all)];
        for (var i = 0; i < _cells.Length; i++) _cells[i].Measure(new Size(_widths[i], available.Height));
        _track.Measure(new Size(wide, Height));
        _thumb.Measure(new Size(wide, Height));
        return new Size(wide, Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        // (shared out anew where it is given another width than it was asked with)
        var (more, x) = (_widths.Sum() is > 0 and var all ? final.Width / all : 1, 0.0);
        _track.Arrange(new Rect(final));
        var edges = new double[_cells.Length + 1];
        for (var i = 0; i < _cells.Length; i++)
        {
            var wide = _widths[i] * more;
            _cells[i].Arrange(new Rect(x, 0, wide, final.Height));
            edges[i + 1] = x += wide;
        }
        // Between two cells its width goes over too.
        var at = Math.Clamp(_slide.Value, 0, _cells.Length - 1);
        var (from, part) = ((int)at, at - (int)at);
        double Edge(int i) => edges[i] + (edges[Math.Min(i + 1, _cells.Length)] - edges[i]) * part;
        _thumb.Arrange(new Rect(Edge(from) + 2, 2, Math.Max(0, Edge(from + 1) - Edge(from) - 4), Math.Max(0, final.Height - 4)));
        return final;
    }
}
