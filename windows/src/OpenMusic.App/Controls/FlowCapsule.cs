using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.Core;
using Windows.UI;

namespace OpenMusic.App.Controls;

/// <summary>The capsule of <see cref="Services.FlowMarkerOverlay"/> as it is drawn and moved (<see cref="FlowMarkMotion"/>):
/// by the compositor alone, from a handful of numbers it carries from here to there. Every movement starts at what is on
/// screen at that moment. The slider's own line gives way to it for real, so it is clean over a picture too: while there is
/// a capsule the line is drawn in three parts, before it, behind it (which fades as the capsule comes) and after it.</summary>
internal sealed class FlowCapsule
{
    public const double Thickness = 8, Gap = 1.5;
    private const float Line = 4, Round = (float)Thickness / 2;
    /// <summary>How far the glint shines to each side, in widths of the capsule.</summary>
    private const float Reach = 0.4f;

    private readonly Slider _slider;
    private readonly Canvas _host;
    private readonly Compositor _compositor;
    /// <summary>What moves. Start, End: its ends (px). Open: 0 as high as the line, 1 all its height and the air around it.
    /// Strength: 0 clear, 1 full. Knob: 0 the slider's thumb doesn't show, 1 it does and gets its room. Thumb: its middle.
    /// Glint: its middle, in widths of the capsule.</summary>
    private readonly CompositionPropertySet _at;
    private readonly CompositionEasingFunction _easeOut, _easeIn, _easeInOut, _linear;
    private readonly CompositionColorGradientStop _left, _right;
    private readonly CompositionColorGradientStop[] _shine = new CompositionColorGradientStop[5];
    private readonly ShapeVisual _visual;
    private readonly CompositionSpriteShape[] _glint = new CompositionSpriteShape[2];
    private readonly CompositionClip _before, _behind, _after;
    private readonly ExpressionAnimation _clear;
    private (Rectangle Track, Rectangle Value, Rectangle[] More)? _line;
    private int _movement, _light, _running;
    /// <summary>When the light begins to run (<see cref="Environment.TickCount64"/>).</summary>
    private long _lightAt;

    /// <param name="room">How far the capsule stays from the thumb's middle.</param>
    public FlowCapsule(Slider slider, Canvas host, double room)
    {
        (_slider, _host) = (slider, host);
        var c = _compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        _easeOut = CompositionEasingFunction.CreatePowerEasingFunction(c, CompositionEasingFunctionMode.Out, (float)FlowMarkMotion.Power);
        _easeIn = CompositionEasingFunction.CreatePowerEasingFunction(c, CompositionEasingFunctionMode.In, (float)FlowMarkMotion.Power);
        _easeInOut = CompositionEasingFunction.CreatePowerEasingFunction(c, CompositionEasingFunctionMode.InOut, (float)FlowMarkMotion.Power);
        _linear = c.CreateLinearEasingFunction();
        _at = c.CreatePropertySet();
        foreach (var name in new[] { "Start", "End", "Open", "Strength", "Thumb", "Middle" }) _at.InsertScalar(name, 0);
        _at.InsertScalar("Knob", 1);
        _at.InsertScalar("Scale", 1);
        _at.InsertScalar("Glint", -Reach);

        // Its two parts, before the thumb and after it. Without the thumb they reach into each other by their round ends
        // while it fades, and then the second one is all of it. (All in one expression: a value of a property set that an
        // expression moves doesn't reach the shapes.)
        var away = FormattableString.Invariant($"(at.Knob * {room + Round:0.0##} - {Round:0.0##})");
        var from = $"(at.Knob <= 0 ? at.Start : Max(at.Start, at.Thumb + {away}))";
        var parts = new[]
        {
            Part("at.Start", $"(at.Knob <= 0 ? 0 : Max(0, Min(at.End, at.Thumb - {away}) - at.Start))"),
            Part(from, $"Max(0, at.End - {from})"),
        };

        (_left, _right) = (c.CreateColorGradientStop(0, default), c.CreateColorGradientStop(1, default));
        var fill = Gradient(_left, _right);
        fill.StartAnimation("StartPoint", Expression("Vector2(at.Start, 0)"));
        fill.StartAnimation("EndPoint", Expression("Vector2(at.End, 0)"));
        for (var i = 0; i < _shine.Length; i++) _shine[i] = c.CreateColorGradientStop(i / (_shine.Length - 1f), default);
        var shine = Gradient(_shine);
        shine.StartAnimation("StartPoint", Expression(FormattableString.Invariant($"Vector2(at.Start + (at.Glint - {Reach:0.0##}) * (at.End - at.Start), 0)")));
        shine.StartAnimation("EndPoint", Expression(FormattableString.Invariant($"Vector2(at.Start + (at.Glint + {Reach:0.0##}) * (at.End - at.Start), 0)")));

        _visual = c.CreateShapeVisual();
        foreach (var shape in parts) _visual.Shapes.Add(c.CreateSpriteShape(shape));
        foreach (CompositionSpriteShape shape in _visual.Shapes) shape.FillBrush = fill;
        for (var i = 0; i < 2; i++)
        {
            _glint[i] = c.CreateSpriteShape(parts[i]);
            _glint[i].FillBrush = shine;
        }
        _visual.StartAnimation("Opacity", Expression("at.Strength"));

        // The line's three parts: the air beside the capsule opens with it. Until there is a capsule to see they meet on a
        // whole pixel (half of one from either side would be a hairline in the line).
        string Cut(string at) => $"Lerp(Round({at} * at.Scale) / at.Scale, {at}, Min(1, at.Strength * 4))";
        var gap = FormattableString.Invariant($"{Gap} * at.Open");
        var (left, right) = (Cut($"(at.Start - {gap})"), Cut($"(at.End + {gap})"));
        _before = Clip("Vector2(-100, -100)", $"Vector2({left} + 100, 300)");
        _behind = Clip($"Vector2({left}, -100)", $"Vector2({right} - {left}, 300)");
        _after = Clip($"Vector2({right}, -100)", "Vector2(10000, 300)");
        _clear = Expression("1 - at.Strength");

        CompositionRoundedRectangleGeometry Part(string start, string width)
        {
            var shape = c.CreateRoundedRectangleGeometry();
            // A piece that has only begun to show beside the thumb is a dot.
            var height = FormattableString.Invariant($"Min({Line} + {Thickness - Line} * at.Open, {width})");
            shape.StartAnimation("Size", Expression($"Vector2({width}, {height})"));
            shape.StartAnimation("Offset", Expression($"Vector2({start}, at.Middle - {height} / 2)"));
            shape.StartAnimation("CornerRadius", Expression($"Vector2({height} / 2, {height} / 2)"));
            return shape;
        }
        CompositionLinearGradientBrush Gradient(params CompositionColorGradientStop[] stops)
        {
            var brush = c.CreateLinearGradientBrush();
            (brush.MappingMode, brush.InterpolationSpace) = (CompositionMappingMode.Absolute, CompositionColorSpace.Rgb);
            foreach (var stop in stops) brush.ColorStops.Add(stop);
            return brush;
        }
        CompositionClip Clip(string offset, string size)
        {
            var shape = c.CreateRectangleGeometry();
            shape.StartAnimation("Offset", Expression(offset));
            shape.StartAnimation("Size", Expression(size));
            return c.CreateGeometricClip(shape);
        }
    }

    private ExpressionAnimation Expression(string words)
    {
        var expression = _compositor.CreateExpressionAnimation(words);
        expression.SetReferenceParameter("at", _at);
        return expression;
    }

    // MARK: Moving

    /// <summary>Everything started inside belongs to one movement; <paramref name="then"/> runs when it is over, unless
    /// another one was started meanwhile.</summary>
    public void Move(Action start, Action? then = null)
    {
        var movement = ++_movement;
        Watch(start, () =>
        {
            if (movement == _movement) then?.Invoke();
        });
    }

    private void Watch(Action start, Action over)
    {
        var batch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            _running--;
            over();
        };
        _running++;
        start();
        batch.End();
    }

    /// <summary>Its ends, by the compositor from where they are; null seconds: at once.</summary>
    public void Ends(FlowMarkMotion.Place to, double? seconds, FlowCurve curve = FlowCurve.InOut)
    {
        To("Start", to.Start, seconds, curve);
        To("End", to.End, seconds, curve);
    }

    public void Open(double to, double? seconds, FlowCurve curve = FlowCurve.Linear) => To("Open", to, seconds, curve);

    public void Strength(double to, double? seconds, FlowCurve curve = FlowCurve.Linear) => To("Strength", to, seconds, curve);

    /// <summary>The slider's thumb shows (the capsule makes room for it) or doesn't.</summary>
    public void Knob(bool shows, double? seconds) => To("Knob", shows ? 1 : 0, seconds, FlowCurve.Linear);

    public void Thumb(double x) => _at.InsertScalar("Thumb", (float)x);

    private void To(string name, double value, double? seconds, FlowCurve curve)
    {
        if (seconds is not { } time)
        {
            _at.StopAnimation(name);
            _at.InsertScalar(name, (float)value);
            return;
        }
        // No first key: it starts from what is on screen.
        var move = _compositor.CreateScalarKeyFrameAnimation();
        move.InsertKeyFrame(1, (float)value, Curve(curve));
        move.Duration = TimeSpan.FromSeconds(time);
        _at.StartAnimation(name, move);
    }

    private CompositionEasingFunction Curve(FlowCurve curve) => curve switch
    {
        FlowCurve.Out => _easeOut,
        FlowCurve.In => _easeIn,
        FlowCurve.InOut => _easeInOut,
        _ => _linear,
    };

    public void Colors(Color left, Color right, double? seconds)
    {
        Color(_left, left);
        Color(_right, right);

        void Color(CompositionColorGradientStop stop, Color to)
        {
            if (seconds is not { } time)
            {
                stop.StopAnimation("Color");
                stop.Color = to;
                return;
            }
            var flow = _compositor.CreateColorKeyFrameAnimation();
            flow.InsertKeyFrame(1, to, _linear);
            flow.InterpolationColorSpace = CompositionColorSpace.Rgb;
            flow.Duration = TimeSpan.FromSeconds(time);
            stop.StartAnimation("Color", flow);
        }
    }

    /// <summary>One soft light runs over it, from left to right.</summary>
    public void Glint(Color light, double after)
    {
        Shine(light);
        foreach (var shape in _glint)
            if (!_visual.Shapes.Contains(shape)) _visual.Shapes.Add(shape);
        var run = _compositor.CreateScalarKeyFrameAnimation();
        run.InsertKeyFrame(0, (float)FlowMarkMotion.Glint(0, Reach));
        run.InsertKeyFrame(1, (float)FlowMarkMotion.Glint(1, Reach), _easeOut);
        run.Duration = TimeSpan.FromSeconds(FlowMarkMotion.GlintSeconds);
        run.DelayTime = TimeSpan.FromSeconds(after);
        run.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        _lightAt = Environment.TickCount64 + (long)(after * 1000);
        var number = ++_light;
        Watch(() => _at.StartAnimation("Glint", run), () =>
        {
            if (number == _light) EndGlint();
        });
    }

    /// <summary>What the light is made of: it depends on the capsule's colors.</summary>
    public void Shine(Color light)
    {
        for (var i = 0; i < _shine.Length; i++)
        {
            // Bell-shaped, so it has no edge.
            var share = Math.Pow(Math.Sin(Math.PI * i / (_shine.Length - 1)), 2);
            _shine[i].Color = Windows.UI.Color.FromArgb((byte)(light.A * share), light.R, light.G, light.B);
        }
    }

    /// <summary>The light is through, or isn't wanted any more.</summary>
    /// <param name="running">Also one on its way over the capsule.</param>
    public void EndGlint(bool running = true)
    {
        if (!running && Environment.TickCount64 >= _lightAt) return;
        _light++;
        foreach (var shape in _glint) _visual.Shapes.Remove(shape);
        _at.StopAnimation("Glint");
    }

    // MARK: On the slider

    /// <summary>In the tree and the line in its parts.</summary>
    public void Attach(double width, double height)
    {
        _visual.Size = new Vector2((float)width, (float)height);
        _at.InsertScalar("Middle", (float)height / 2);
        _at.InsertScalar("Scale", (float)(_slider.XamlRoot?.RasterizationScale ?? 1));
        if (_host.Visibility == Visibility.Collapsed)
        {
            _host.Visibility = Visibility.Visible;
            ElementCompositionPreview.SetElementChildVisual(_host, _visual);
        }
        if (_line is { } known && known.Track.IsLoaded) return;
        SplitLine();
    }

    public void Detach()
    {
        _movement++;
        EndGlint();
        _host.Visibility = Visibility.Collapsed;
        ElementCompositionPreview.SetElementChildVisual(_host, null);
        if (_line is not { } line) return;
        _line = null;
        foreach (var whole in new[] { line.Track, line.Value }) ElementCompositionPreview.GetElementVisual(whole).Clip = null;
        if (line.Track.Parent is Panel panel)
            foreach (var part in line.More) panel.Children.Remove(part);
    }

    /// <summary>The template's two rectangles keep what lies before the capsule; copies of them, under the thumb as they are,
    /// have the rest.</summary>
    private void SplitLine()
    {
        if (Find(_slider, "HorizontalTrackRect") is not Rectangle track || Find(_slider, "HorizontalDecreaseRect") is not Rectangle value || track.Parent is not Grid grid) return;
        var more = new List<Rectangle>();
        var index = grid.Children.IndexOf(value) + 1;
        foreach (var whole in new[] { track, value }) ElementCompositionPreview.GetElementVisual(whole).Clip = _before;
        foreach (var clip in new[] { _behind, _after })
            foreach (var whole in new[] { track, value })
            {
                var part = new Rectangle { IsHitTestVisible = false, RadiusX = whole.RadiusX, RadiusY = whole.RadiusY, Height = whole.Height };
                part.SetBinding(Shape.FillProperty, new Binding { Source = whole, Path = new PropertyPath("Fill") });
                part.SetBinding(FrameworkElement.WidthProperty, new Binding { Source = whole, Path = new PropertyPath("Width") });
                Grid.SetRow(part, Grid.GetRow(whole));
                Grid.SetColumn(part, Grid.GetColumn(whole));
                Grid.SetColumnSpan(part, Grid.GetColumnSpan(whole));
                var visual = ElementCompositionPreview.GetElementVisual(part);
                visual.Clip = clip;
                if (clip == _behind) visual.StartAnimation("Opacity", _clear);
                grid.Children.Insert(index++, part);
                more.Add(part);
            }
        _line = (track, value, [.. more]);
    }

#if DEBUG
    internal string DebugState => $"{_running} movements, line {(_line is null ? "whole" : "parted")}, {_visual.Shapes.Count} shapes";
#endif

    /// <summary>A named part of a control's template.</summary>
    internal static FrameworkElement? Find(DependencyObject root, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && element.Name == name) return element;
            if (Find(child, name) is { } found) return found;
        }
        return null;
    }
}

internal enum FlowCurve { Linear, Out, In, InOut }
