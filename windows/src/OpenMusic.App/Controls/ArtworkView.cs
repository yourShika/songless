using OpenMusic.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenMusic.App.Controls;

/// <summary>
/// Cover art with rounded corners and a placeholder fill while it loads (or when there is none). Art comes through
/// <see cref="ArtworkLoader"/>, decoded at the size the view is laid out at (its longer side, in effective pixels,
/// times the display's scale). <see cref="Pixels"/> is only the size to ask for before the first layout.
/// <code>&lt;controls:ArtworkView Source="{x:Bind Artwork}" CornerRadius="8" Width="172" Height="172"/&gt;</code>
/// </summary>
public sealed partial class ArtworkView : Grid
{
    // An Image, not an ImageBrush on a Border: XAML draws an Image's source straight from its decoded surface. The
    // Grid's CornerRadius clips it.
    private readonly Image _brush = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(Uri), typeof(ArtworkView), new PropertyMetadata(null, (d, _) => ((ArtworkView)d).Reload()));

    public static readonly DependencyProperty PixelsProperty = DependencyProperty.Register(
        nameof(Pixels), typeof(int), typeof(ArtworkView), new PropertyMetadata(200, (d, _) => ((ArtworkView)d).Reload()));

    public Uri? Source
    {
        get => (Uri?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public int Pixels
    {
        get => (int)GetValue(PixelsProperty);
        set => SetValue(PixelsProperty, value);
    }

    public ArtworkView()
    {
        Children.Add(_brush);
        // Gray at low alpha reads as a placeholder on light and dark backgrounds alike.
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0x80, 0x80, 0x80));
        Loaded += (_, _) => Reload();
        // A view laid out larger than it asked for (or moved to a screen with another scale) asks again.
        SizeChanged += (_, _) => Reload();
    }

    /// <summary>A note where a file of the listener's has no cover: many have none, and a list of gray squares looks broken.</summary>
    private FontIcon? _none;

    private void ShowNone()
    {
        var isNone = OpenMusic.Core.Library.OwnCover.IsOwn(Source) && App.Services.Own.PictureOf(Source!) is null;
        if (!isNone)
        {
            if (_none is not null) _none.Visibility = Visibility.Collapsed;
            return;
        }
        if (_none is null)
        {
            _none = new FontIcon { Glyph = "\uEC4F", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false }.Colored("TextFillColorTertiaryBrush");
            Children.Insert(0, _none);
        }
        _none.Visibility = Visibility.Visible;
        var side = ActualWidth > 0 ? Math.Min(ActualWidth, ActualHeight) : double.IsNaN(Width) ? 40 : Width;
        _none.FontSize = Math.Clamp(Math.Round(side * 0.36), 10, 96);
    }

    private void Reload()
    {
        ShowNone();
        if (Source is null)
        {
            if (Art.GetSource(_brush) is not null) Art.Set(_brush, null, Pixels, 1);
            return;
        }
        var logical = Math.Max(ActualWidth, ActualHeight);
        if (logical <= 0)
        {
            var w = double.IsNaN(Width) ? 0 : Width;
            var h = double.IsNaN(Height) ? 0 : Height;
            logical = Math.Max(w, h);
            // Not laid out yet and no size of its own (a card's art fills its cell): wait for SizeChanged, so the first
            // request is already at the size shown.
            if (logical <= 0) return;
        }
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var pixels = (int)Math.Ceiling(logical);
        // One whose cover didn't come asks again when it's on screen again (the loader decides whether that asks anybody).
        if (Source == Art.GetSource(_brush) && Art.Bucket(pixels * scale) == Art.RequestedPixels(_brush) && !Art.IsMissing(_brush)) return;
        Art.Set(_brush, Source, pixels, scale);
    }
}
