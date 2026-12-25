using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Songless.Mobile.Design;

/// <summary>iOS's text styles at the standard Dynamic Type size.</summary>
public enum Style { LargeTitle, Title, Title2, Title3, Headline, Body, Callout, Subheadline, Footnote, Caption, Caption2 }

/// <summary>Puts children side by side or one below the other like SwiftUI's HStack and VStack: a gap between them, aligned
/// across, and the one marked <see cref="GrowProperty"/> takes what is left over.</summary>
public sealed class Stack : Panel
{
    public static readonly AttachedProperty<double> GrowProperty = AvaloniaProperty.RegisterAttached<Stack, Control, double>("Grow");

    static Stack() => AffectsParentMeasure<Stack>(GrowProperty, IsVisibleProperty);

    public bool Horizontal { get; init; }
    public double Spacing { get; set; }

    protected override Size MeasureOverride(Size available)
    {
        double along = 0, across = 0, grow = 0;
        var shown = 0;
        var room = Horizontal ? available.Width : available.Height;
        var limit = Horizontal ? available.Height : available.Width;
        Size Offer(double a) => Horizontal ? new Size(Math.Max(0, a), limit) : new Size(limit, Math.Max(0, a));
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            shown++;
            var g = child.GetValue(GrowProperty);
            if (g > 0 && !double.IsInfinity(room)) { grow += g; continue; }
            // Across the stack a row's words may take what is left; down a column there is no end.
            child.Measure(Offer(double.IsInfinity(room) ? double.PositiveInfinity : room - along));
            along += Horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;
            across = Math.Max(across, Horizontal ? child.DesiredSize.Height : child.DesiredSize.Width);
        }
        var gaps = Math.Max(0, shown - 1) * Spacing;
        if (grow > 0)
        {
            var left = Math.Max(0, room - along - gaps);
            double used = 0;
            foreach (var child in Children)
            {
                var g = child.GetValue(GrowProperty);
                if (!child.IsVisible || g <= 0) continue;
                child.Measure(Offer(left * g / grow));
                used += Horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;
                across = Math.Max(across, Horizontal ? child.DesiredSize.Height : child.DesiredSize.Width);
            }
            along += used;
        }
        along += gaps;
        return Horizontal ? new Size(along, across) : new Size(across, along);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double fixedSize = 0, grow = 0;
        var shown = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            shown++;
            var g = child.GetValue(GrowProperty);
            if (g > 0) grow += g;
            else fixedSize += Horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;
        }
        var room = (Horizontal ? final.Width : final.Height) - fixedSize - Math.Max(0, shown - 1) * Spacing;
        double at = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var g = child.GetValue(GrowProperty);
            var along = g > 0 ? Math.Max(0, room) * g / grow : Horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;
            child.Arrange(Horizontal ? new Rect(at, 0, along, final.Height) : new Rect(0, at, final.Width, along));
            at += along + Spacing;
        }
        return final;
    }
}

/// <summary>Something to tap: shrinks a little while held (or lights its row), tells a tap from a scroll, and opens the
/// item's menu when held for longer.</summary>
public class Press : Decorator
{
    private readonly Motion _press;
    private readonly ScaleTransform _scale = new(1, 1);
    private Point _start;
    private bool _down, _held;
    private DispatcherTimer? _hold, _again;

    public Action? OnTap { get; set; }
    /// <summary>OnHold: the item's menu. Null has none.</summary>
    public Action<Control>? OnHold { get; set; }
    /// <summary>For a button that steps: held down it goes on, as long as this says so.</summary>
    public Func<bool>? OnHeld { get; set; }
    /// <summary>The size while held: 0.86 for symbols (PressScale), 1 for rows, which light up instead.</summary>
    public double Shrink { get; set; } = 0.97;
    public double Dim { get; set; } = 0.7;

    public Press()
    {
        Background = Brushes.Transparent;
        _press = new Motion(this, v =>
        {
            var s = 1 - (1 - Shrink) * v;
            (_scale.ScaleX, _scale.ScaleY) = (s, s);
            Opacity = IsEffectivelyEnabled ? 1 - (1 - Dim) * Math.Clamp(v, 0, 1) : DisabledOpacity;
        });
        RenderTransform = _scale;
        RenderTransformOrigin = RelativePoint.Center;
        // Taps go to the innermost: a heart in a row doesn't also play the row.
        AddHandler(PointerPressedEvent, Down, RoutingStrategies.Bubble);
        AddHandler(PointerReleasedEvent, Up, RoutingStrategies.Bubble);
        AddHandler(PointerMovedEvent, Moved, RoutingStrategies.Bubble);
        AddHandler(PointerCaptureLostEvent, (_, _) => Cancel(), RoutingStrategies.Direct | RoutingStrategies.Bubble);
    }

    public double DisabledOpacity { get; set; } = 0.4;

    private bool? _checked;
    /// <summary>On or off, for a button that switches something (Shuffle, the heart); null for one that only does something.
    /// TalkBack says it.</summary>
    public bool? IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            var was = _checked;
            _checked = value;
            if (Avalonia.Automation.Peers.ControlAutomationPeer.FromElement(this) is { } peer)
                peer.RaisePropertyChangedEvent(Avalonia.Automation.TogglePatternIdentifiers.ToggleStateProperty, was == true ? Avalonia.Automation.Provider.ToggleState.On : Avalonia.Automation.Provider.ToggleState.Off,
                    value == true ? Avalonia.Automation.Provider.ToggleState.On : Avalonia.Automation.Provider.ToggleState.Off);
            Spoken.Changed(this);
        }
    }

    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new PressPeer(this);
    public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<Press>();
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEffectivelyEnabledProperty)
        {
            // (at its end under the finger)
            if (!IsEffectivelyEnabled) Cancel();
            Opacity = IsEffectivelyEnabled ? 1 : DisabledOpacity;
        }
        if (change.Property == Avalonia.Automation.AutomationProperties.NameProperty) Spoken.Changed(this);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background ?? Brushes.Transparent, new Rect(Bounds.Size));
        base.Render(context);
    }

    private void Down(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || (OnTap is null && OnHold is null)) return;
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed) { OnHold?.Invoke(this); e.Handled = true; return; }
        e.Handled = true;
        (_down, _held, _start) = (true, false, e.GetPosition(this));
        _press.Spring(1, 0.22, 0.9);
        if (OnHold is null && OnHeld is null) return;
        _hold ??= new DispatcherTimer(TimeSpan.FromMilliseconds(430), DispatcherPriority.Input, (_, _) =>
        {
            _hold!.Stop();
            if (!_down) return;
            _held = true;
            if (OnHeld is not null) { Again(); return; }
            Haptics.Impact();
            Cancel();
            OnHold?.Invoke(this);
        });
        _hold.Stop();
        _hold.Start();
    }

    private void Again()
    {
        _again ??= new DispatcherTimer(TimeSpan.FromMilliseconds(110), DispatcherPriority.Input, (_, _) => { if (!_down || !IsEffectivelyEnabled || OnHeld?.Invoke() != true) _again!.Stop(); });
        _again.Stop();
        if (OnHeld!()) _again.Start();
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (!_down) return;
        var d = e.GetPosition(this) - _start;
        if (Math.Abs(d.X) > 14 || Math.Abs(d.Y) > 14) Cancel();
    }

    private void Up(object? sender, PointerReleasedEventArgs e)
    {
        if (!_down) return;
        var inside = new Rect(Bounds.Size).Inflate(10).Contains(e.GetPosition(this));
        e.Handled = true;
        Cancel();
        if (inside && !_held && IsEffectivelyEnabled) OnTap?.Invoke();
    }

    private void Cancel()
    {
        if (!_down) return;
        _down = false;
        _hold?.Stop();
        _again?.Stop();
        _press.Spring(0, 0.3, 0.75);
    }
}

/// <summary>The phone's short vibrations; the Android head sets them.</summary>
public static class Haptics
{
    public static Action<int>? Play { get; set; }
    public static void Selection() => Play?.Invoke(0);
    public static void Impact() => Play?.Invoke(1);
    public static void Success() => Play?.Invoke(2);
}

/// <summary>Short ways to write views, named after SwiftUI's.</summary>
public static class Ui
{
    public const double Gutter = 20;

    /// <summary>Android's font size (Settings › Display › Font size), as far as the layouts take it: 0.85 to 1.3. Set as
    /// the app starts; a change while it runs counts from its next start.</summary>
    public static double TextScale { get; set; } = 1;

    private static (double Size, double Line, FontWeight Weight) Metrics(Style style)
    {
        var (size, line, weight) = Unscaled(style);
        return (Math.Round(size * TextScale, 1), Math.Round(line * TextScale, 1), weight);
    }

    private static (double Size, double Line, FontWeight Weight) Unscaled(Style style) => style switch
    {
        Style.LargeTitle => (34, 41, FontWeight.Regular),
        Style.Title => (28, 34, FontWeight.Regular),
        Style.Title2 => (22, 28, FontWeight.Regular),
        Style.Title3 => (20, 25, FontWeight.Regular),
        Style.Headline => (17, 22, FontWeight.SemiBold),
        Style.Body => (17, 22, FontWeight.Regular),
        Style.Callout => (16, 21, FontWeight.Regular),
        Style.Subheadline => (15, 20, FontWeight.Regular),
        Style.Footnote => (13, 18, FontWeight.Regular),
        Style.Caption => (12, 16, FontWeight.Regular),
        _ => (11, 13, FontWeight.Regular),
    };

    public static double SizeOf(Style style) => Metrics(style).Size;

    /// <summary>Inter is drawn a little wider than San Francisco: closer together, the more the larger.</summary>
    public static double Tracking(double size) => size >= 26 ? -size * 0.026 : size >= 19 ? -size * 0.022 : size >= 15 ? -size * 0.016 : -size * 0.006;

    public static TextBlock Text(string? text, Style style = Style.Body, IBrush? color = null, FontWeight? weight = null, int lines = 1)
    {
        var (size, line, normal) = Metrics(style);
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            LineHeight = line,
            LetterSpacing = Tracking(size),
            FontWeight = weight ?? normal,
            Foreground = color ?? Look.Label,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = lines == 1 ? TextWrapping.NoWrap : TextWrapping.Wrap,
            MaxLines = lines,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static Symbol Icon(string name, double size, IBrush? color = null) => new(name, size, color ?? Look.Label);

    public static Stack Row(double spacing, params Control?[] children) => Fill(new Stack { Horizontal = true, Spacing = spacing }, children);
    public static Stack Column(double spacing, params Control?[] children) => Fill(new Stack { Spacing = spacing }, children);

    private static Stack Fill(Stack stack, Control?[] children)
    {
        foreach (var child in children)
        {
            if (child is null) continue;
            // In a row, columns of words stand in the middle.
            if (stack.Horizontal && child is Stack { VerticalAlignment: VerticalAlignment.Stretch } inner) inner.VerticalAlignment = VerticalAlignment.Center;
            stack.Children.Add(child);
        }
        return stack;
    }

    /// <summary>Children on top of each other (ZStack).</summary>
    public static Panel Layers(params Control?[] children)
    {
        var panel = new Panel();
        foreach (var child in children)
            if (child is not null) panel.Children.Add(child);
        return panel;
    }

    public static Control Spacer() => new Control { IsHitTestVisible = false }.Grow();

    public static T Grow<T>(this T control, double share = 1) where T : Control
    {
        control.SetValue(Stack.GrowProperty, share);
        return control;
    }

    public static T Pad<T>(this T control, double all) where T : Control => control.Pad(all, all, all, all);
    public static T PadX<T>(this T control, double x) where T : Control => control.Pad(x, 0, x, 0);
    public static T Pad<T>(this T control, double left, double top, double right, double bottom) where T : Control
    {
        // On top of what is already there, as SwiftUI's paddings add up.
        var m = control.Margin;
        control.Margin = new Thickness(m.Left + left, m.Top + top, m.Right + right, m.Bottom + bottom);
        return control;
    }

    public static T Frame<T>(this T control, double width = double.NaN, double height = double.NaN) where T : Control
    {
        control.Width = width;
        control.Height = height;
        return control;
    }

    public static T At<T>(this T control, HorizontalAlignment x, VerticalAlignment y = VerticalAlignment.Center) where T : Control
    {
        control.HorizontalAlignment = x;
        control.VerticalAlignment = y;
        return control;
    }

    public static T Leading<T>(this T control) where T : Control { control.HorizontalAlignment = HorizontalAlignment.Left; return control; }
    public static T Center<T>(this T control) where T : Control => control.At(HorizontalAlignment.Center);
    public static T Top<T>(this T control) where T : Control { control.VerticalAlignment = VerticalAlignment.Top; return control; }
    public static T Bottom<T>(this T control) where T : Control { control.VerticalAlignment = VerticalAlignment.Bottom; return control; }
    public static TextBlock Centered(this TextBlock text) { text.TextAlignment = TextAlignment.Center; return text; }

    public static T Do<T>(this T control, Action<T> with) { with(control); return control; }

    /// <summary>A finger's room around a small button (48 dp, Android's least): it takes taps that far out but looks and sits
    /// as before. <paramref name="x"/> and <paramref name="y"/> are what it gains on each side.</summary>
    public static T Reach<T>(this T press, double x, double y) where T : Press
    {
        press.Padding = new Thickness(press.Padding.Left + x, press.Padding.Top + y, press.Padding.Right + x, press.Padding.Bottom + y);
        press.Margin = new Thickness(press.Margin.Left - x, press.Margin.Top - y, press.Margin.Right - x, press.Margin.Bottom - y);
        if (!double.IsNaN(press.Width)) press.Width += 2 * x;
        if (!double.IsNaN(press.Height)) press.Height += 2 * y;
        return press;
    }

    /// <summary>For screen readers.</summary>
    public static T Named<T>(this T control, string name) where T : Control
    {
        Avalonia.Automation.AutomationProperties.SetName(control, name);
        return control;
    }

    public static Press Tap(this Control content, Action? tapped, Action<Control>? held = null, double shrink = 0.97) =>
        new() { Child = content, OnTap = tapped, OnHold = held, Shrink = shrink };

    /// <summary>A symbol with a touch area of its own (44 pt), shrinking while pressed like the transport buttons.</summary>
    public static Press IconButton(string icon, double size, Action tapped, IBrush? color = null, double area = 44, string? name = null)
    {
        var press = new Press { Child = Icon(icon, size, color), OnTap = tapped, Shrink = 0.86, Width = area, Height = area };
        return name is null ? press : press.Named(name);
    }

    public static Border Rounded(Control? child, IBrush? background, double radius, Thickness padding = default) =>
        new() { Child = child, Background = background, CornerRadius = new CornerRadius(radius), Padding = padding };

    public static Control Divider(double left = 0, double right = 0) =>
        new Border { Height = 0.5, Background = Look.Separator, Margin = new Thickness(left, 0, right, 0), IsHitTestVisible = false };

    public static string Clock(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return "0:00";
        var s = (long)Math.Floor(seconds);
        return s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }
}

/// <summary>A line that gets smaller to fit, down to <see cref="Least"/> of its size, instead of breaking a word (the
/// iPhone's minimumScaleFactor); past that it ends in "…".</summary>
public sealed class Fit : Decorator
{
    public double Least { get; init; } = 0.7;
    private double _scale = 1;

    protected override Size MeasureOverride(Size available)
    {
        if (Child is null) return default;
        Child.Measure(new Size(double.PositiveInfinity, available.Height));
        var whole = Child.DesiredSize;
        _scale = double.IsInfinity(available.Width) || whole.Width <= available.Width || whole.Width <= 0 ? 1 : Math.Max(Least, available.Width / whole.Width);
        // Only where it ends in "…": held to a width it needn't be, longer words that come later would stay in it, cut off.
        if (whole.Width * _scale > available.Width + 0.01) Child.Measure(new Size(available.Width / _scale, available.Height));
        // The height stays: what follows doesn't move up when a title is long.
        return new Size(Math.Min(Child.DesiredSize.Width * _scale, double.IsInfinity(available.Width) ? double.MaxValue : available.Width), Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (Child is null) return final;
        // Smaller about its left middle: it keeps its place in the line.
        Child.RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative);
        Child.RenderTransform = _scale < 1 ? new ScaleTransform(_scale, _scale) : null;
        Child.Arrange(new Rect(0, 0, final.Width / _scale, final.Height));
        return final;
    }
}
