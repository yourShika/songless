using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace OpenMusic.App.Controls;

/// <summary>
/// Now Playing's backdrop: the cover's 3x3 palette as a soft mesh, darkening toward the bottom where the controls sit
/// (iOS NowPlayingView's Backdrop). A new song's colors flow in over 0.9 s instead of jumping. Still between songs, so
/// a paused player draws nothing.
/// </summary>
public sealed partial class PaletteBackdrop : Grid
{
    private const int MeshPixels = 32;
    private readonly Image _under = new() { Stretch = Stretch.Fill };
    private readonly Image _over = new() { Stretch = Stretch.Fill, Opacity = 0 };
    private readonly Rectangle _dim = new() { Fill = new SolidColorBrush(Microsoft.UI.Colors.Black), Opacity = 0 };
    private Storyboard? _fade;
    private ArtworkPalette? _shown;

    public PaletteBackdrop()
    {
        IsHitTestVisible = false;
        Children.Add(_under);
        Children.Add(_over);
        // Cover colors at the top fading into near black at the bottom.
        Children.Add(new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(64, 0, 0, 0), Offset = 0.45 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(158, 0, 0, 0), Offset = 1 },
                },
            },
        });
        Children.Add(_dim);
        Show(ArtworkPalette.Songless, animate: false);
    }

    /// <summary>Darker under a lot of white text (lyrics), so dim lines keep their contrast on light covers.</summary>
    public double Dim
    {
        get => _dim.Opacity;
        set => _dim.Opacity = value;
    }

    public void Show(ArtworkPalette palette, bool animate)
    {
        if (ReferenceEquals(palette, _shown)) return;
        _shown = palette;
        var bitmap = Render(palette);
        _fade?.Stop();
        if (!animate || _under.Source is null)
        {
            _under.Source = bitmap;
            _over.Opacity = 0;
            return;
        }
        _over.Source = bitmap;
        _over.Opacity = 0;
        var fade = new DoubleAnimation
        {
            From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(900),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(fade, _over);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard();
        story.Children.Add(fade);
        story.Completed += (_, _) =>
        {
            if (_fade != story) return;
            _under.Source = bitmap;
            _over.Opacity = 0;
            _over.Source = null;
        };
        _fade = story;
        story.Begin();
    }

    private static WriteableBitmap Render(ArtworkPalette palette)
    {
        var bitmap = new WriteableBitmap(MeshPixels, MeshPixels);
        using (var stream = bitmap.PixelBuffer.AsStream())
            stream.Write(palette.RenderMesh(MeshPixels));
        bitmap.Invalidate();
        return bitmap;
    }
}

/// <summary>
/// A soft glow of the playing song's colors at the top of a page (iOS ColorGlow): three radial washes from the cover's
/// top left, top right and middle, over the Songless sea green. Crossfades when the song changes.
/// </summary>
public sealed partial class ColorGlow : Grid
{
    private Grid _current;
    private ArtworkPalette? _shown;
    private Storyboard? _fade;

    public ColorGlow()
    {
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Top;
        Height = 560;
        // The Songless wash under the song's colors: sea green from the top, fading out.
        Children.Add(new Rectangle
        {
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0),
                EndPoint = new Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(70, 0x3F, 0x6B, 0x6F), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(30, 0x0B, 0x13, 0x19), Offset = 0.5 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, 0x0B, 0x13, 0x19), Offset = 1 },
                },
            },
        });
        _current = Layer(ArtworkPalette.Songless);
        Children.Add(_current);
    }

    /// <summary>How strong the glow is (Home 1, other pages less).</summary>
    public double Strength
    {
        get => Opacity;
        set => Opacity = value;
    }

    public void Show(ArtworkPalette palette, bool animate)
    {
        if (ReferenceEquals(palette, _shown)) return;
        _shown = palette;
        var next = Layer(palette);
        _fade?.Stop();
        if (!animate)
        {
            Children.Remove(_current);
            _current = next;
            Children.Add(next);
            return;
        }
        next.Opacity = 0;
        Children.Add(next);
        var old = _current;
        _current = next;
        var fade = new DoubleAnimation
        {
            From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(800),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(fade, next);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard();
        story.Children.Add(fade);
        story.Completed += (_, _) =>
        {
            next.Opacity = 1;
            // Every layer under the newest one goes (a quick run of skips leaves no stack behind).
            foreach (var child in Children.OfType<Grid>().Where(g => g != _current).ToList()) Children.Remove(child);
        };
        _fade = story;
        story.Begin();
        _ = old;
    }

    private static Grid Layer(ArtworkPalette p)
    {
        var black = Windows.UI.Color.FromArgb(255, 0, 0, 0);
        var grid = new Grid { Opacity = 1 };
        grid.Children.Add(Wash(ArtworkPalette.Mix(p.Colors[0], black, 0.2), new Point(0, 0), 520, 0.9));
        grid.Children.Add(Wash(ArtworkPalette.Mix(p.Colors[2], black, 0.3), new Point(1, 0), 460, 0.9));
        grid.Children.Add(Wash(ArtworkPalette.Mix(p.Colors[4], black, 0.35), new Point(0.5, 0.3), 360, 0.6));
        return grid;
    }

    /// <summary>A radial wash: <paramref name="color"/> at a point of the box (relative), fading to clear over
    /// <paramref name="radius"/> pixels.</summary>
    private static Rectangle Wash(Windows.UI.Color color, Point at, double radius, double alpha)
    {
        var rect = new Rectangle();
        void Apply()
        {
            var w = Math.Max(1, rect.ActualWidth);
            var h = Math.Max(1, rect.ActualHeight);
            rect.Fill = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
                Center = at,
                GradientOrigin = at,
                RadiusX = radius / w,
                RadiusY = radius / h,
                GradientStops =
                {
                    new GradientStop { Color = ArtworkPalette.WithAlpha(color, alpha), Offset = 0 },
                    new GradientStop { Color = ArtworkPalette.WithAlpha(color, alpha * 0.45), Offset = 0.55 },
                    new GradientStop { Color = ArtworkPalette.WithAlpha(color, 0), Offset = 1 },
                },
            };
        }
        rect.SizeChanged += (_, _) => Apply();
        Apply();
        return rect;
    }
}
