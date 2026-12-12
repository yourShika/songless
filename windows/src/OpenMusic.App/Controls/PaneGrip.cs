using OpenMusic.App.Services;
using OpenMusic.Core.Support;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace OpenMusic.App.Controls;

/// <summary>The right pane's left edge: drag it, or focus it and press Left and Right, to make the pane wider or narrower;
/// a double click (or Home) goes back to the standard width.</summary>
internal sealed partial class PaneGrip : UserControl
{
    private readonly Border _line;
    private bool _pressed;
    private bool _dragging;
    private bool _over;
    private double _startX;
    private double _startWidth;

    /// <summary>The pane's width now.</summary>
    public Func<double> PaneWidthNow { get; init; } = () => 0;
    /// <summary>The listener asks for this width, and may go on.</summary>
    public event Action<double>? Dragged;
    /// <summary>Let go, with the width before it all: the one now is to be remembered.</summary>
    public event Action<double>? Released;
    public event Action? ResetRequested;

    public PaneGrip()
    {
        Width = 10;
        Margin = new Thickness(-1, 0, 0, 0);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        _line = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0 };
        _line.Style = Ui.Style("OpenMusicPaneGripStyle");
        Content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { _line } };
        var name = Strings.T("Width of the Right Pane");
        AutomationProperties.SetName(this, name);
        AutomationProperties.SetAutomationId(this, "PaneGrip");
        AutomationProperties.SetHelpText(this, Strings.T("Drag to change the width. Double-click for the standard width."));
        ToolTipService.SetToolTip(this, Strings.T("Drag to change the width. Double-click for the standard width."));

        PointerEntered += (_, _) => Show(over: true);
        PointerExited += (_, _) => Show(over: false);
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse) return;
            _pressed = CapturePointer(e.Pointer);
            _startX = X(e);
            _startWidth = PaneWidthNow();
            e.Handled = true;
            Show(_over);
        };
        PointerMoved += (_, e) =>
        {
            if (!_pressed) return;
            e.Handled = true;
            // A click trembles a little; that is no drag.
            if (!_dragging && Math.Abs(X(e) - _startX) < 3) return;
            _dragging = true;
            Dragged?.Invoke(_startWidth + _startX - X(e));
        };
        PointerReleased += (_, e) => End();
        PointerCaptureLost += (_, _) => End();
        DoubleTapped += (_, e) =>
        {
            ResetRequested?.Invoke();
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case VirtualKey.Left: SetWidth(PaneWidthNow() + PaneWidth.Step); break;
                case VirtualKey.Right: SetWidth(PaneWidthNow() - PaneWidth.Step); break;
                case VirtualKey.Home: ResetRequested?.Invoke(); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    /// <summary>From the window's edge: the grip itself moves with the pane.</summary>
    private static double X(PointerRoutedEventArgs e) => e.GetCurrentPoint(null).Position.X;

    private void End()
    {
        if (!_pressed) return;
        var dragged = _dragging;
        _pressed = _dragging = false;
        ReleasePointerCaptures();
        Show(_over);
        // Pressed without moving it (the first half of a double click) is no choice.
        if (dragged) Released?.Invoke(_startWidth);
    }

    /// <summary>In one go: a key, or a screen reader.</summary>
    internal void SetWidth(double width)
    {
        var before = PaneWidthNow();
        Dragged?.Invoke(width);
        Released?.Invoke(before);
    }

    private void Show(bool over)
    {
        _over = over;
        _line.Opacity = over || _pressed ? 1 : 0;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>A slider of the pane's width, for screen readers.</summary>
    private sealed partial class Peer(PaneGrip owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override string GetClassNameCore() => nameof(PaneGrip);
        protected override object? GetPatternCore(PatternInterface pattern) => pattern == PatternInterface.RangeValue ? this : base.GetPatternCore(pattern);
        public bool IsReadOnly => false;
        public double LargeChange => PaneWidth.Step * 3;
        public double SmallChange => PaneWidth.Step;
        public double Minimum => PaneWidth.Min;
        public double Maximum => PaneWidth.Max;
        public double Value => owner.PaneWidthNow();
        public void SetValue(double value) => owner.SetWidth(value);
    }
}
