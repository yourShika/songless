using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Songless.Mobile.Views;

/// <summary>iOS' slider: a thin line with a white knob. The color runs from <see cref="Origin"/> to the knob, so a value
/// that goes both ways starts in the middle. A drag up or down still scrolls the page.</summary>
public sealed class SpanSlider : Control
{
    private readonly double _least, _most, _step;
    private double _value;
    private Point? _from;
    private bool _drags;

    public SpanSlider(double least, double most, double step, double value)
    {
        (_least, _most, _step, _value) = (least, most, step, value);
        Origin = least;
        Height = 40;
        PointerPressed += (_, e) => (_from, _drags) = (e.GetPosition(this), false);
        PointerMoved += (_, e) =>
        {
            if (_from is not { } from) return;
            var at = e.GetPosition(this);
            if (!_drags)
            {
                if (Math.Abs(at.X - from.X) < 6 || Math.Abs(at.X - from.X) < Math.Abs(at.Y - from.Y)) return;
                _drags = true;
                e.Pointer.Capture(this);
            }
            Go(at.X);
            e.Handled = true;
        };
        PointerReleased += (_, e) => Let(e.GetPosition(this).X, true);
        PointerCaptureLost += (_, _) => Let(0, false);
    }

    /// <summary>Where the colored part starts.</summary>
    public double Origin { get; init; }
    /// <summary>Its color; null takes the accent.</summary>
    public IBrush? Ink { get; init; }
    /// <summary>While it moves.</summary>
    public Action<double>? Changed { get; init; }
    /// <summary>The finger let go.</summary>
    public Action? Chosen { get; set; }

    public double Value
    {
        get => _value;
        set { _value = Math.Clamp(value, _least, _most); InvalidateVisual(); }
    }

    private double Knob => Ink is null ? 26 : 16;

    private void Go(double x)
    {
        var part = Math.Clamp((x - Knob / 2) / Math.Max(1, Bounds.Width - Knob), 0, 1);
        var value = Math.Clamp(Math.Round((_least + part * (_most - _least)) / _step) * _step, _least, _most);
        if (value == _value) return;
        if (value == Origin) Haptics.Selection();
        Value = value;
        Changed?.Invoke(value);
    }

    private void Let(double x, bool tapped)
    {
        if (_from is null) return;
        _from = null;
        if (!_drags && !tapped) return;
        if (!_drags) Go(x);
        _drags = false;
        Chosen?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var y = Bounds.Height / 2;
        double At(double value) => Knob / 2 + (value - _least) / (_most - _least) * (Bounds.Width - Knob);
        var (here, from) = (At(_value), Origin <= _least ? 0 : At(Origin));
        context.DrawRectangle(Ink is null ? Look.FillStrong : Look.White(0.24), null, new RoundedRect(new Rect(0, y - 2, Bounds.Width, 4), 2));
        context.DrawRectangle(Ink ?? Look.Accent, null, new RoundedRect(new Rect(Math.Min(here, from), y - 2, Math.Abs(here - from), 4), 2));
        context.DrawRectangle(Brushes.White, null, new RoundedRect(new Rect(here - Knob / 2, y - Knob / 2, Knob, Knob), Knob / 2),
            new BoxShadows(new BoxShadow { Blur = 8, OffsetY = 2, Color = Colors.Black.Fade(0.3) }));
    }
}
