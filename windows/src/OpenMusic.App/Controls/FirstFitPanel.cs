using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace OpenMusic.App.Controls;

/// <summary>Shows the first of its children that fits the width, the longest wording first; when none does, the last one,
/// shortened. The others lie outside.</summary>
public sealed partial class FirstFitPanel : Panel
{
    private int _shown;

    protected override Size MeasureOverride(Size availableSize)
    {
        for (_shown = 0; _shown < Children.Count; _shown++)
        {
            Children[_shown].Measure(new Size(double.PositiveInfinity, availableSize.Height));
            if (Children[_shown].DesiredSize.Width <= availableSize.Width) return Children[_shown].DesiredSize;
        }
        if (Children.Count == 0) return default;
        Children[--_shown].Measure(availableSize);
        return Children[_shown].DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(i == _shown ? new Rect(default, finalSize) : new Rect(-10000, 0, Children[i].DesiredSize.Width, Children[i].DesiredSize.Height));
        return finalSize;
    }
}
