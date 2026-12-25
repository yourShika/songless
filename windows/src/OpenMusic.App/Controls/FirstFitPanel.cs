using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace OpenMusic.App.Controls;

/// <summary>Shows the first of its children that fits the width, the longest wording first; when none does, the last one,
/// shortened. The others lie outside. With a name of its own (AutomationProperties.Name) it is read out as one text, all of
/// it however little is shown.</summary>
public sealed partial class FirstFitPanel : Panel
{
    private int _shown;

    /// <summary>What the last, shortest child takes whole, as last measured.</summary>
    public double LeastWidth { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return default;
        Children[^1].Measure(new Size(double.PositiveInfinity, availableSize.Height));
        LeastWidth = Children[^1].DesiredSize.Width;
        for (_shown = 0; _shown < Children.Count; _shown++)
        {
            Children[_shown].Measure(new Size(double.PositiveInfinity, availableSize.Height));
            if (Children[_shown].DesiredSize.Width <= availableSize.Width) return Children[_shown].DesiredSize;
        }
        Children[--_shown].Measure(availableSize);
        return Children[_shown].DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(i == _shown ? new Rect(default, finalSize) : new Rect(-10000, 0, Children[i].DesiredSize.Width, Children[i].DesiredSize.Height));
        return finalSize;
    }

    protected override AutomationPeer? OnCreateAutomationPeer() => AutomationProperties.GetName(this).Length > 0 ? new Peer(this) : base.OnCreateAutomationPeer();

    private sealed partial class Peer(FirstFitPanel owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override string GetClassNameCore() => nameof(FirstFitPanel);
    }
}
