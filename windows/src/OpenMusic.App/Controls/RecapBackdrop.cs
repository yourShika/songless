using System.Numerics;
using OpenMusic.App.Services;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Color = Windows.UI.Color;

namespace OpenMusic.App.Controls;

/// <summary>
/// The Recap's slowly drifting mesh of colors (iOS RecapMesh): soft radial blobs of the page's palette over its base
/// color, each wandering on the compositor (no UI-thread work while it drifts), the colors easing into the next page's.
/// Built in a 1000 × 1000 space scaled to the control's size.
/// </summary>
public sealed partial class RecapBackdrop : Grid
{
    /// <summary>Each Recap page's colors (iOS RecapView.palettes: SwiftUI's indigo, purple, pink, …), base first.</summary>
    public static readonly Color[][] Palettes =
    [
        [Hex(0x5856D6), Hex(0xAF52DE), Hex(0xFF2D55), Hex(0x007AFF), Hex(0x32ADE6), Hex(0xAF52DE)],
        [Hex(0x30B0C7), Hex(0x32ADE6), Hex(0x007AFF), Hex(0x00C7BE), Hex(0x5856D6), Hex(0x34C759)],
        [Hex(0xFF9500), Hex(0xFF3B30), Hex(0xFF2D55), Hex(0xFFCC00), Hex(0xAF52DE), Hex(0xFF9500)],
        [Hex(0xFF2D55), Hex(0xAF52DE), Hex(0x5856D6), Hex(0xFF3B30), Hex(0xFF9500), Hex(0xFF2D55)],
        [Hex(0x007AFF), Hex(0x5856D6), Hex(0xAF52DE), Hex(0x32ADE6), Hex(0x30B0C7), Hex(0x007AFF)],
        [Hex(0x34C759), Hex(0x00C7BE), Hex(0x30B0C7), Hex(0x32ADE6), Hex(0x007AFF), Hex(0x34C759)],
        [Hex(0xFF3B30), Hex(0xFF9500), Hex(0xFFCC00), Hex(0xFF2D55), Hex(0xAF52DE), Hex(0xFF3B30)],
        [Hex(0x32ADE6), Hex(0x007AFF), Hex(0x5856D6), Hex(0x30B0C7), Hex(0xAF52DE), Hex(0xFF2D55)],
    ];

    private Compositor? _compositor;
    private ContainerVisual? _root;
    private CompositionColorBrush? _base;
    private readonly List<(CompositionColorGradientStop Inner, CompositionColorGradientStop Outer)> _stops = [];
    private Color[] _palette = Palettes[0];
    private readonly bool _moving;
    private readonly List<AnimationController> _drifts = [];

    public RecapBackdrop() : this(moving: true) { }

    /// <param name="moving">Drift (the Recap and its banner); still for a picture.</param>
    public RecapBackdrop(bool moving)
    {
        _moving = moving && Motion.Allowed;
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(_palette[0]);
        Loaded += (_, _) => Build();
        Unloaded += (_, _) => TearDown();
        SizeChanged += (_, e) => Fit(e.NewSize);
    }

    /// <summary>The colors of the page shown; eased over 1.2 s when <paramref name="animate"/>.</summary>
    public void SetPalette(Color[] palette, bool animate = true)
    {
        _palette = palette;
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(palette[0]);
        if (_compositor is null || _base is null) return;
        if (!animate || !Motion.Enabled)
        {
            _base.Color = palette[0];
            for (var i = 0; i < _stops.Count; i++)
            {
                _stops[i].Inner.Color = Blob(i);
                _stops[i].Outer.Color = Clear(Blob(i));
            }
            return;
        }
        Animate(_base, "Color", palette[0]);
        for (var i = 0; i < _stops.Count; i++)
        {
            Animate(_stops[i].Inner, "Color", Blob(i));
            Animate(_stops[i].Outer, "Color", Clear(Blob(i)));
        }
    }

    private Color Blob(int i) => _palette[1 + i % (_palette.Length - 1)];

    private void Animate(CompositionObject target, string property, Color to)
    {
        var animation = _compositor!.CreateColorKeyFrameAnimation();
        animation.InsertKeyFrame(1, to);
        animation.Duration = TimeSpan.FromSeconds(1.2);
        target.StartAnimation(property, animation);
    }

    private static readonly Vector2[] Homes = [new(150, 150), new(850, 200), new(500, 520), new(180, 850), new(830, 820)];

    private void Build()
    {
        if (_root is not null) return;
        var visual = ElementCompositionPreview.GetElementVisual(this);
        _compositor = visual.Compositor;
        _root = _compositor.CreateContainerVisual();
        _root.Size = new Vector2(1000, 1000);
        var plate = _compositor.CreateSpriteVisual();
        _base = _compositor.CreateColorBrush(_palette[0]);
        plate.Brush = _base;
        plate.Size = new Vector2(1000, 1000);
        _root.Children.InsertAtTop(plate);
        _stops.Clear();
        for (var i = 0; i < Homes.Length; i++)
        {
            var brush = _compositor.CreateRadialGradientBrush();
            var inner = _compositor.CreateColorGradientStop(0, Blob(i));
            var outer = _compositor.CreateColorGradientStop(1, Clear(Blob(i)));
            brush.ColorStops.Add(inner);
            brush.ColorStops.Add(outer);
            _stops.Add((inner, outer));
            var blob = _compositor.CreateSpriteVisual();
            blob.Brush = brush;
            blob.Size = new Vector2(900, 900);
            blob.AnchorPoint = new Vector2(0.5f, 0.5f);
            blob.Offset = new Vector3(Homes[i], 0);
            _root.Children.InsertAtTop(blob);
            if (_moving)
            {
                // Each wanders its own loop, as iOS's sine wobble of the mesh points.
                var drift = _compositor.CreateVector3KeyFrameAnimation();
                var r = 120 + 30 * i;
                drift.InsertKeyFrame(0.25f, new Vector3(Homes[i] + new Vector2(r, -r / 2), 0));
                drift.InsertKeyFrame(0.5f, new Vector3(Homes[i] + new Vector2(-r / 3, r), 0));
                drift.InsertKeyFrame(0.75f, new Vector3(Homes[i] + new Vector2(-r, -r / 3), 0));
                drift.InsertKeyFrame(1f, new Vector3(Homes[i], 0));
                drift.Duration = TimeSpan.FromSeconds(16 + 3 * i);
                drift.IterationBehavior = AnimationIterationBehavior.Forever;
                blob.StartAnimation("Offset", drift);
                if (blob.TryGetAnimationController("Offset") is { } controller) _drifts.Add(controller);
            }
        }
        if (_moving)
        {
            WindowSight.Changed += Sight;
            WindowSight.Moves(this, true);
            Sight();
        }
        ElementCompositionPreview.SetElementChildVisual(this, _root);
        Fit(new Windows.Foundation.Size(ActualWidth, ActualHeight));
    }

    /// <summary>The drift stands still while nobody sees it, and goes on from there.</summary>
    private void Sight()
    {
        foreach (var drift in _drifts)
        {
            if (WindowSight.Rests) drift.Pause();
            else drift.Resume();
        }
    }

    private void Fit(Windows.Foundation.Size size)
    {
        if (_root is null) return;
        _root.Scale = new Vector3((float)(size.Width / 1000), (float)(size.Height / 1000), 1);
        // Blobs past the edges are cut at the control's bounds.
        _root.Clip ??= _compositor!.CreateInsetClip();
    }

    private void TearDown()
    {
        WindowSight.Changed -= Sight;
        WindowSight.Moves(this, false);
        _drifts.Clear();
        ElementCompositionPreview.SetElementChildVisual(this, null);
        _root?.Dispose();
        _root = null;
        _base = null;
        _stops.Clear();
    }

    private static Color Clear(Color c) => Color.FromArgb(0, c.R, c.G, c.B);

    private static Color Hex(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>Brand-free white text on the mesh.</summary>
    public static readonly Microsoft.UI.Xaml.Media.SolidColorBrush White = new(Colors.White);
}
