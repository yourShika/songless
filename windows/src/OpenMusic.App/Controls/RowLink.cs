using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App.Controls;

/// <summary>
/// An artist or album in a song row: plain text that underlines under the pointer and opens its page with a click. Not a
/// button, so a drag still takes the row along, and not a Tab stop: the row's menu has Go to Artist and Go to Album for
/// the keyboard.
/// </summary>
public sealed partial class RowLink : Grid
{
    private readonly TextBlock _text = new() { Style = Ui.Style("CardSubtitleTextStyle"), HorizontalAlignment = HorizontalAlignment.Left };

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(RowLink),
        new PropertyMetadata("", (d, e) => ((RowLink)d)._text.Text = (string?)e.NewValue ?? ""));

    public static readonly DependencyProperty IsLinkProperty = DependencyProperty.Register(nameof(IsLink), typeof(bool), typeof(RowLink),
        new PropertyMetadata(true, (d, _) => ((RowLink)d).Hover(false)));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>False: only text (Downloads' sizes, History's times).</summary>
    public bool IsLink
    {
        get => (bool)GetValue(IsLinkProperty);
        set => SetValue(IsLinkProperty, value);
    }

    /// <summary>The text was clicked (with the mouse or a pen).</summary>
    public event EventHandler? Click;

    public RowLink()
    {
        Children.Add(_text);
        _text.PointerEntered += (_, e) => Hover(e.Pointer.PointerDeviceType != PointerDeviceType.Touch);
        _text.PointerExited += (_, _) => Hover(false);
        _text.PointerCanceled += (_, _) => Hover(false);
        _text.PointerCaptureLost += (_, _) => Hover(false);
        _text.Tapped += (_, e) =>
        {
            // A finger can't aim that well: its taps select and play the row, as they did.
            if (!Opens || e.PointerDeviceType == PointerDeviceType.Touch) return;
            e.Handled = true;
            Hover(false);
            Click?.Invoke(this, EventArgs.Empty);
        };
        // The second click of a double-click: the first opened the page, so the row doesn't play too.
        _text.DoubleTapped += (_, e) => e.Handled = Opens && e.PointerDeviceType != PointerDeviceType.Touch;
    }

#if DEBUG
    internal void Press() => Click?.Invoke(this, EventArgs.Empty);
#endif

    /// <summary>With Shift or Ctrl held a click adds to the selection, wherever in the row it is.</summary>
    private bool Opens => IsLink && Text.Length > 0 && !Held(Windows.System.VirtualKey.Control) && !Held(Windows.System.VirtualKey.Shift);

    internal static bool Held(Windows.System.VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void Hover(bool on)
    {
        on &= IsLink && Text.Length > 0;
        _text.TextDecorations = on ? Windows.UI.Text.TextDecorations.Underline : Windows.UI.Text.TextDecorations.None;
        ProtectedCursor = on ? InputSystemCursor.Create(InputSystemCursorShape.Hand) : null;
    }
}
