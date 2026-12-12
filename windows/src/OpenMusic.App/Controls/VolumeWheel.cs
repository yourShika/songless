using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace OpenMusic.App.Controls;

/// <summary>The mouse wheel over a volume slider or the speaker button: 5 % a notch, as Ctrl+Up and Ctrl+Down.</summary>
internal static class VolumeWheel
{
    /// <param name="change">Called with the change in volume, 0.05 for a notch up.</param>
    public static void Attach(UIElement element, Action<double> change)
    {
        var wheel = new WheelSteps();
        element.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            e.Handled = true;
            var point = e.GetCurrentPoint(element).Properties;
            if (point.IsHorizontalMouseWheel) return;
            var steps = wheel.Add(point.MouseWheelDelta);
            if (steps != 0) change(steps * 0.05);
        }), true);
    }
}
