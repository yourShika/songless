using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Songless.Mobile.Design;

public static partial class Symbols
{
    private static readonly Dictionary<string, Geometry> Parsed = new(StringComparer.Ordinal);

    /// <summary>The icon for an SF Symbols name, in a 256 x 256 box. An unknown name draws nothing.</summary>
    public static Geometry? Get(string name)
    {
        if (Parsed.TryGetValue(name, out var known)) return known;
        if (!Data.TryGetValue(name, out var data)) return null;
        return Parsed[name] = StreamGeometry.Parse(data);
    }
}

/// <summary>An icon as large as its font size says (SwiftUI's <c>Image(systemName:)</c>), in the color around it.</summary>
public sealed class Symbol : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextBlock.ForegroundProperty.AddOwner<Symbol>();

    static Symbol() => AffectsRender<Symbol>(ForegroundProperty);

    private string _name;
    private double _size;

    public Symbol(string name, double size, IBrush? foreground = null)
    {
        _name = name;
        _size = size;
        if (foreground is not null) Foreground = foreground;
        IsHitTestVisible = false;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
    }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public string Icon
    {
        get => _name;
        set
        {
            if (_name == value) return;
            _name = value;
            InvalidateVisual();
        }
    }

    /// <summary>The font size it stands beside; its box is a little larger, as SF Symbols' are.</summary>
    public double Size
    {
        get => _size;
        set
        {
            _size = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    private double Box => _size * 1.24;

    protected override Size MeasureOverride(Size availableSize) => new(Box, Box);

    public override void Render(DrawingContext context)
    {
        if (Symbols.Get(_name) is not { } geometry) return;
        var side = Math.Min(Bounds.Width, Bounds.Height);
        var scale = side / 256;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - side) / 2, (Bounds.Height - side) / 2)))
            context.DrawGeometry(Foreground, null, geometry);
    }
}
