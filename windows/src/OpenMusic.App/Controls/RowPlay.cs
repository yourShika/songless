using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>
/// Play on a song row's cover or number while the pointer is on the row. Like <see cref="RowLink"/> not a button: that
/// would keep the mouse to itself, and a drag from the cover couldn't take the row along. With Shift or Ctrl held the
/// click selects. Not a Tab stop: Enter plays the row.
/// </summary>
public sealed partial class RowPlay : Grid
{
    public event EventHandler? Click;

    public RowPlay()
    {
        // Clicks count on all of it, not only on the icon.
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Tapped += (_, e) =>
        {
            if (!Plays(e.PointerDeviceType)) return;
            e.Handled = true;
            Press();
        };
        // The second click of a double-click: the first played the row already.
        DoubleTapped += (_, e) => e.Handled = Plays(e.PointerDeviceType);
    }

    internal void Press() => Click?.Invoke(this, EventArgs.Empty);

    private static bool Plays(PointerDeviceType device) =>
        device != PointerDeviceType.Touch && !RowLink.Held(Windows.System.VirtualKey.Control) && !RowLink.Held(Windows.System.VirtualKey.Shift);

    /// <summary>For Narrator and other assistive technology it is a button.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed partial class Peer(RowPlay owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
        protected override object? GetPatternCore(PatternInterface patternInterface) => patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);
        public void Invoke() => owner.DispatcherQueue.TryEnqueue(owner.Press);
    }
}
