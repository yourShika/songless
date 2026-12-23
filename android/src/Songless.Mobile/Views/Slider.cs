using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Songless.Mobile.Views;

/// <summary>iOS's slider, lying or standing: a line filled with the accent color and a white knob. It takes the finger at
/// once, so the page under it doesn't scroll along.</summary>
public sealed class Slider : Control
{
    private readonly double _from, _to, _step;
    private readonly Motion _press;
    private double _value;
    private bool _down;

    public Slider(double value, double from, double to, double step)
    {
        (_from, _to, _step, _value) = (from, to, step, value);
        _press = new Motion(this, _ => InvalidateVisual());
        Height = 34;
        PointerPressed += (_, e) =>
        {
            if (!IsEffectivelyEnabled) return;
            _down = true;
            e.PreventGestureRecognition();
            e.Pointer.Capture(this);
            e.Handled = true;
            _press.Spring(1, 0.2, 0.9);
            Follow(e);
        };
        PointerMoved += (_, e) => { if (_down) { Follow(e); e.Handled = true; } };
        PointerReleased += (_, _) => Let();
        PointerCaptureLost += (_, _) => Let();
    }

    /// <summary>Stands upright, the most at the top.</summary>
    public bool Upright { get; init; }
    /// <summary>Filled from here on instead of from the lowest (the equalizer's 0 dB).</summary>
    public double? Origin { get; init; }
    public IBrush? Ink { get; init; }
    public Action<double>? Changed { get; set; }
    /// <summary>The finger let go.</summary>
    public Action? Done { get; set; }

    public double From => _from;
    public double To => _to;
    public double Step => _step;

    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new SliderPeer(this);

    /// <summary>Set without a finger: from TalkBack, or a button beside it.</summary>
    public void Take(double value)
    {
        Move(value);
        Done?.Invoke();
    }

    public double Value
    {
        get => _value;
        set { if (_value != value) { _value = value; InvalidateVisual(); Spoken.Changed(this); } }
    }

    private const double KnobLength = 34, KnobWidth = 22;

    private void Follow(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        var part = Upright ? 1 - (p.Y - KnobLength / 2) / Math.Max(1, Bounds.Height - KnobLength) : (p.X - KnobLength / 2) / Math.Max(1, Bounds.Width - KnobLength);
        Move(_from + Math.Clamp(part, 0, 1) * (_to - _from));
    }

    private void Move(double value)
    {
        value = Math.Clamp(value, _from, _to);
        if (_step > 0) value = Math.Clamp(_from + Math.Round((value - _from) / _step) * _step, _from, _to);
        value = Math.Round(value, 4);
        if (value == _value) return;
        _value = value;
        if (_step > 0) Haptics.Selection();
        InvalidateVisual();
        Spoken.Changed(this);
        Changed?.Invoke(value);
    }

    private void Let()
    {
        if (!_down) return;
        _down = false;
        _press.Spring(0, 0.3, 0.85);
        Done?.Invoke();
    }

    protected override Size MeasureOverride(Size available) => new(Upright ? 34 : double.IsInfinity(available.Width) ? 200 : available.Width, Upright ? 170 : 34);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        double Part(double v) => Math.Clamp((v - _from) / (_to - _from), 0, 1);
        var ink = Ink ?? Look.Accent;
        var length = (Upright ? Bounds.Height : Bounds.Width) - KnobLength;
        var across = (Upright ? Bounds.Width : Bounds.Height) / 2;
        Rect Along(double a, double b, double wide)
        {
            var (low, high) = (Math.Min(a, b), Math.Max(a, b));
            return Upright ? new Rect(across - wide / 2, Bounds.Height - high, wide, high - low) : new Rect(low, across - wide / 2, high - low, wide);
        }
        var at = KnobLength / 2 + Part(_value) * length;
        var origin = Origin is { } o ? KnobLength / 2 + Part(o) * length : 0;
        context.DrawRectangle(Look.Fill, null, new RoundedRect(Along(0, length + KnobLength, 6), 3));
        context.DrawRectangle(ink, null, new RoundedRect(Along(origin, at, 6), 3));
        var grown = 1 + 0.08 * _press.Value;
        var knob = Along(at - KnobLength / 2 * grown, at + KnobLength / 2 * grown, KnobWidth * grown);
        Shade.Draw(context, knob, KnobWidth * grown / 2, 6, 2, Color.FromArgb(0x38, 0, 0, 0));
        context.DrawRectangle(Brushes.White, null, new RoundedRect(knob, KnobWidth * grown / 2));
    }
}
