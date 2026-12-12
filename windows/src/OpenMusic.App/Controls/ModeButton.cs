using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace OpenMusic.App.Controls;

/// <summary>
/// Shuffle and repeat beside the transport, as on the iPhone (ModeToggle in NowPlayingView.swift): the symbol dips while
/// pressed and springs back, changes into the next one, and a small dot pops up under it when it's on. Shuffle &amp;
/// Discover adds a sparkle. With animation effects off, everything changes at once.
/// </summary>
public sealed partial class ModeButton : Button
{
    private const float Size = 36;

    /// <summary>A four-pointed star, 10 px.</summary>
    public const string SparkleData = "M5,0 C5.4,3.2 6.8,4.6 10,5 C6.8,5.4 5.4,6.8 5,10 C4.6,6.8 3.2,5.4 0,5 C3.2,4.6 4.6,3.2 5,0 Z";

    private readonly Grid _root = new() { Width = Size, Height = Size, Background = null };
    private readonly Grid _dot, _sparkle;
    private Grid? _glyph;
    private string _shown = "";
    private bool _on, _discover, _ready;

    public ModeButton()
    {
        Style = (Style)Application.Current.Resources["TransportButtonStyle"];
        _dot = Layer(new Ellipse { Width = 4, Height = 4, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3), Style = (Style)Application.Current.Resources["ModeMarkStyle"] });
        _sparkle = Layer(new Path { Data = Sparkle(), Width = 9, Height = 9, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 3, 0), Style = (Style)Application.Current.Resources["ModeMarkStyle"] });
        _root.Children.Add(_dot);
        _root.Children.Add(_sparkle);
        ElementCompositionPreview.GetElementVisual(_dot).Opacity = 0;
        ElementCompositionPreview.GetElementVisual(_sparkle).Opacity = 0;
        Content = _root;
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => Press(true)), handledEventsToo: true);
        foreach (var released in new[] { PointerReleasedEvent, PointerCanceledEvent, PointerCaptureLostEvent })
            AddHandler(released, new PointerEventHandler((_, _) => Press(false)), handledEventsToo: true);
        Loaded += (_, _) => _ready = true;
    }

    public static Microsoft.UI.Xaml.Media.Geometry Sparkle() =>
        (Microsoft.UI.Xaml.Media.Geometry)XamlBindingHelper.ConvertValue(typeof(Microsoft.UI.Xaml.Media.Geometry), SparkleData);

    /// <summary>The symbol, whether it's on (the dot), and whether Discover is (the sparkle).</summary>
    public void Show(string glyph, bool on, bool discover = false)
    {
        var animate = _ready && Motion.Enabled;
        if (glyph != _shown || _glyph is null)
        {
            var old = _glyph;
            _shown = glyph;
            _glyph = Layer(new TextBlock { Text = glyph, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            _root.Children.Insert(0, _glyph);
            if (old is not null) Leave(old, animate);
            if (animate && old is not null) Pop(_glyph, show: true, animate, from: 0.4f);
        }
        else if (animate && (on != _on || discover != _discover))
        {
            Bounce();
        }
        ((TextBlock)_glyph.Children[0]).Style = (Style)Application.Current.Resources[on ? "ModeGlyphOnStyle" : "ModeGlyphOffStyle"];
        if (on != _on) Pop(_dot, on, animate, from: 0);
        if (discover != _discover) Pop(_sparkle, discover, animate, from: 0);
        (_on, _discover) = (on, discover);
    }

    private static Grid Layer(FrameworkElement element)
    {
        var layer = new Grid { Width = Size, Height = Size, IsHitTestVisible = false };
        layer.Children.Add(element);
        var visual = ElementCompositionPreview.GetElementVisual(layer);
        // Marks grow from where they are, not from the middle of the button.
        visual.CenterPoint = element switch { Ellipse => new Vector3(Size / 2, Size - 5, 0), Path => new Vector3(Size - 7.5f, 8.5f, 0), _ => new Vector3(Size / 2, Size / 2, 0) };
        return layer;
    }

    private void Press(bool down)
    {
        if (!Motion.Enabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(_root);
        visual.CenterPoint = new Vector3(Size / 2, Size / 2, 0);
        if (down) Ease(visual, new Vector3(0.82f, 0.82f, 1), 90);
        else Spring(visual, Vector3.One, 0.42f);
    }

    /// <summary>The symbol stays but its state changed (from the keyboard too): a short hop.</summary>
    private void Bounce()
    {
        var visual = ElementCompositionPreview.GetElementVisual(_glyph!);
        visual.Scale = new Vector3(0.7f, 0.7f, 1);
        Spring(visual, Vector3.One, 0.45f);
    }

    private void Leave(Grid old, bool animate)
    {
        if (!animate)
        {
            _root.Children.Remove(old);
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(old);
        var batch = visual.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Ease(visual, new Vector3(0.4f, 0.4f, 1), 140);
        Fade(visual, 0, 120);
        batch.End();
        batch.Completed += (_, _) => _root.Children.Remove(old);
    }

    private static void Pop(Grid layer, bool show, bool animate, float from)
    {
        var visual = ElementCompositionPreview.GetElementVisual(layer);
        if (!animate)
        {
            visual.StopAnimation("Scale");
            visual.StopAnimation("Opacity");
            visual.Scale = Vector3.One;
            visual.Opacity = show ? 1 : 0;
            return;
        }
        if (show)
        {
            visual.Scale = new Vector3(from, from, 1);
            visual.Opacity = 0;
            Fade(visual, 1, 110);
            Spring(visual, Vector3.One, 0.5f);
        }
        else
        {
            Ease(visual, new Vector3(0.2f, 0.2f, 1), 160);
            Fade(visual, 0, 140);
        }
    }

    private static void Spring(Visual visual, Vector3 to, float damping)
    {
        var spring = visual.Compositor.CreateSpringVector3Animation();
        spring.FinalValue = to;
        spring.DampingRatio = damping;
        spring.Period = TimeSpan.FromMilliseconds(55);
        visual.StartAnimation("Scale", spring);
    }

    private static void Ease(Visual visual, Vector3 to, double milliseconds)
    {
        var ease = visual.Compositor.CreateVector3KeyFrameAnimation();
        ease.InsertKeyFrame(1, to, visual.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0), new Vector2(0, 1)));
        ease.Duration = TimeSpan.FromMilliseconds(milliseconds);
        visual.StartAnimation("Scale", ease);
    }

    private static void Fade(Visual visual, float to, double milliseconds)
    {
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, to);
        fade.Duration = TimeSpan.FromMilliseconds(milliseconds);
        visual.StartAnimation("Opacity", fade);
    }
}
