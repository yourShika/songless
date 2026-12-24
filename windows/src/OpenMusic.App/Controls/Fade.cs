using Microsoft.UI.Xaml;
using OpenMusic.Core;

namespace OpenMusic.App.Controls;

/// <summary>An opacity that changes softly, once, when what it is bound to does (on the compositor). At once for an element
/// that isn't on screen yet; with Windows' animation effects off a shorter fade.</summary>
public static class Fade
{
    public static readonly DependencyProperty ToProperty = DependencyProperty.RegisterAttached("To", typeof(double), typeof(Fade), new PropertyMetadata(1.0, (o, e) =>
    {
        if (o is not FrameworkElement element) return;
        element.OpacityTransition = element.IsLoaded
            ? new ScalarTransition { Duration = TimeSpan.FromSeconds(Motion.Enabled ? FlowMarkMotion.WordsSeconds : FlowMarkMotion.CalmSeconds) }
            : null;
        element.Opacity = (double)e.NewValue;
    }));

    public static double GetTo(DependencyObject o) => (double)o.GetValue(ToProperty);
    public static void SetTo(DependencyObject o, double value) => o.SetValue(ToProperty, value);
}
