using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace OpenMusic.App.Controls;

/// <summary>
/// Words in lines that wrap like text (iOS <c>FlowLayout</c>): left-aligned for the lyrics, centered for karaoke. Each
/// word is its own element, so it can move (Wave) or fill (karaoke) on its own. Also a row of buttons that may need a
/// second line.
/// </summary>
public sealed partial class FlowPanel : Panel
{
    public bool Centered { get; set; }
    public double Spacing { get; set; }
    public double LineSpacing { get; set; }

    private readonly List<(List<int> Items, double Width, double Height)> _rows = [];

    private void Rows(double maxWidth)
    {
        _rows.Clear();
        var items = new List<int>();
        double width = 0, height = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            var size = Children[i].DesiredSize;
            // Hidden: no gap either.
            if (size.Width == 0 && size.Height == 0) continue;
            var w = Math.Min(size.Width, maxWidth);
            var needed = items.Count == 0 ? w : width + Spacing + w;
            // A pixel of slack: arranged at its own measured width (rounded), a row must not wrap again.
            if (needed > maxWidth + 1 && items.Count > 0)
            {
                _rows.Add((items, width, height));
                items = [];
                width = height = 0;
            }
            width = items.Count == 0 ? w : width + Spacing + w;
            height = Math.Max(height, size.Height);
            items.Add(i);
        }
        if (items.Count > 0) _rows.Add((items, width, height));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        Rows(availableSize.Width);
        var height = _rows.Sum(r => r.Height) + LineSpacing * Math.Max(0, _rows.Count - 1);
        var widest = _rows.Count == 0 ? 0 : _rows.Max(r => r.Width);
        return new Size(double.IsInfinity(availableSize.Width) || !Centered ? widest : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Rows(finalSize.Width);
        var y = 0.0;
        foreach (var (items, width, height) in _rows)
        {
            var x = Centered ? (finalSize.Width - width) / 2 : 0;
            foreach (var i in items)
            {
                var size = Children[i].DesiredSize;
                var w = Math.Min(size.Width, finalSize.Width);
                Children[i].Arrange(new Rect(x, y + (height - size.Height) / 2, w, size.Height));
                x += w + Spacing;
            }
            y += height + LineSpacing;
        }
        return finalSize;
    }
}
