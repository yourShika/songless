using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace OpenMusic.App.Controls;

/// <summary>
/// The line under a song in a playlist with Flow on. Its children, in this order: the tempo, Edit Transition (a button around a
/// <see cref="FirstFitPanel"/>: symbol with words, symbol alone), what the pair's own transition says (a
/// <see cref="FirstFitPanel"/>, collapsed without one), and a text never seen, as wide as a tempo still being measured may get.
/// Where they don't fit beside each other, the button gives its words up first, so that the transition is the listener's own
/// still stands there.
/// </summary>
public sealed partial class FlowRowLine : Panel
{
    private const double Gap = 10;
    private bool _bySymbol;

    public static readonly DependencyProperty PairLineProperty = DependencyProperty.Register(nameof(PairLine), typeof(string), typeof(FlowRowLine),
        new PropertyMetadata("", (d, _) => ((FlowRowLine)d).UpdateTip()));

    /// <summary>All of what the pair's own transition says: the button's tooltip while it has its words.</summary>
    public string PairLine
    {
        get => (string)GetValue(PairLineProperty);
        set => SetValue(PairLineProperty, value);
    }

    /// <summary>How far the line may go on to the right (under the song's length) before something in it is cut: the pair's words
    /// where they don't even fit beside the symbol, and the button's own where the pair has none.</summary>
    public double Overhang { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count < 4) return default;
        var (tempo, button, pair, widest) = (Children[0], Children[1], (FirstFitPanel)Children[2], Children[3]);
        var (width, open) = (availableSize.Width, new Size(double.PositiveInfinity, availableSize.Height));
        foreach (var child in Children) child.Measure(open);

        var hasPair = pair.Visibility == Visibility.Visible;
        var words = button.DesiredSize.Width;
        // Decided for the widest tempo until it is known: the words may come with it, but never go and come back.
        var needed = Math.Max(tempo.DesiredSize.Width, widest.DesiredSize.Width) + Gap + words;
        _bySymbol = button.Visibility == Visibility.Visible && (hasPair ? needed + Gap + pair.LeastWidth > width : needed > width + Overhang);
        // As high with the symbol as with the words, so the title above doesn't move.
        var height = Math.Max(tempo.DesiredSize.Height, button.DesiredSize.Height);
        if (_bySymbol) button.Measure(new Size(Math.Max(0, words - 1), availableSize.Height));

        var end = tempo.DesiredSize.Width + Gap + button.DesiredSize.Width;
        if (hasPair)
        {
            var room = Math.Max(0, width - end - Gap);
            pair.Measure(new Size(room < pair.LeastWidth ? room + Overhang : room, availableSize.Height));
            end += Gap + pair.DesiredSize.Width;
        }
        return new Size(Math.Min(end, width), Math.Max(height, pair.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count < 4) return finalSize;
        var (tempo, button, pair) = (Children[0], Children[1], Children[2]);
        tempo.Arrange(new Rect(0, 0, tempo.DesiredSize.Width, finalSize.Height));
        var x = tempo.DesiredSize.Width + Gap;
        // The symbol alone is small to click: half the gap on both sides is the button's too.
        var more = _bySymbol ? Gap / 2 : 0;
        button.Arrange(new Rect(x - more, 0, button.DesiredSize.Width + 2 * more, finalSize.Height));
        pair.Arrange(new Rect(x + button.DesiredSize.Width + Gap, 0, pair.DesiredSize.Width, finalSize.Height));
        Children[3].Arrange(new Rect(-10000, 0, Children[3].DesiredSize.Width, Children[3].DesiredSize.Height));
        UpdateTip();
        return finalSize;
    }

    /// <summary>The symbol alone says what it does; beside its words that would say nothing new.</summary>
    private void UpdateTip()
    {
        if (Children.Count < 2) return;
        var tip = _bySymbol ? AutomationProperties.GetName(Children[1]) : PairLine;
        if (!Equals(ToolTipService.GetToolTip(Children[1]), tip)) ToolTipService.SetToolTip(Children[1], tip);
    }
}
