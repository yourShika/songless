using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Design;

/// <summary>A cover in its rounded square (or circle), filled, with a symbol on gray until it is there. The decoded size
/// follows the view's. A cover already in memory shows on the first frame.</summary>
public sealed class ArtworkView : Control
{
    private Artwork? _artwork;
    private Bitmap? _image;
    private Bitmap? _before;
    private double _blend = 1;
    private Uri? _asked;
    /// <summary>What shows, for the checks.</summary>
    internal Bitmap? Shown => _image;

    /// <summary>The artwork <see cref="_image"/> belongs to.</summary>
    private Artwork? _of;

    /// <summary>The views on screen whose cover isn't there, and its address: from the moment they ask, since a new try may be
    /// due before a busy UI thread tells them that the first one failed. Written on the UI thread, read on any.</summary>
    internal static ConcurrentDictionary<Control, Uri> Waiting { get; } = [];
    /// <summary>Counts up with each request: what an earlier one brings doesn't show any more.</summary>
    private int _turn;
    private readonly Motion _fade;

    public double CornerRadius { get; set; } = 8;
    public bool IsCircle { get; init; }
    public string Placeholder { get; init; } = "music.note";
    /// <summary>The hairline around covers on pages.</summary>
    public bool HasBorder { get; init; }

    public ArtworkView(Artwork? artwork)
    {
        _artwork = artwork;
        _fade = new Motion(this, v => { _blend = v; InvalidateVisual(); });
    }

    public Artwork? Artwork
    {
        get => _artwork;
        set
        {
            if (Equals(_artwork, value)) return;
            _artwork = value;
            _asked = null;
            Waiting.TryRemove(this, out _);
            Load();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ArtworkLoader.OwnChanged += OwnChanged;
        ArtworkLoader.Came += Came;
        Load();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ArtworkLoader.OwnChanged -= OwnChanged;
        ArtworkLoader.Came -= Came;
        Waiting.TryRemove(this, out _);
    }

    private void Came(Uri url)
    {
        if (!Waiting.TryGetValue(this, out var waited) || waited != url) return;
        Waiting.TryRemove(this, out _);
        _asked = null;
        Load();
    }

    /// <summary>A song of the listener's may have a picture now, from its file or its match.</summary>
    private void OwnChanged() { if (OwnCover.IsOwn(_artwork?.Url(64))) Load(); }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Load();
    }

    private async void Load()
    {
        var side = Math.Max(Bounds.Width, Bounds.Height);
        if (side <= 0 || TopLevel.GetTopLevel(this) is not { } top) return;
        var pixels = ArtworkLoader.Bucket(side * Math.Max(1, top.RenderScaling));
        var url = ArtworkLoader.AddressOf(_artwork, pixels);
        if (url is null)
        {
            (_image, _of) = (null, null);
            InvalidateVisual();
            return;
        }
        if (url == _asked && _image is not null && _image.PixelSize.Width >= pixels * 0.5) return;
        _asked = url;
        var artwork = _artwork;
        if (ArtworkLoader.Shared.Cached(url, pixels) is { } hit)
        {
            (_image, _of) = (hit, artwork);
            _before = null;
            Waiting.TryRemove(this, out _);
            _blend = 1;
            InvalidateVisual();
            return;
        }
        Waiting[this] = url;
        var turn = ++_turn;
        var image = await ArtworkLoader.Shared.LoadAsync(url, pixels, artwork);
        if (_asked != url || _turn != turn) return;
        if (image is not null && !ArtworkLoader.Shared.IsNear(url)) Waiting.TryRemove(this, out _);
        // Not another song's cover meanwhile.
        if (image is null && _image is not null && !Equals(_of, artwork))
        {
            (_image, _of, _before) = (null, null, null);
            InvalidateVisual();
        }
        if (image is null) return;
        _before = _image;
        (_image, _of) = (image, artwork);
        _blend = 0;
        _fade.Set(0);
        _fade.Ease(1, 0.25, () => { _before = null; InvalidateVisual(); });
    }

    public override void Render(DrawingContext context)
    {
        var box = new Rect(Bounds.Size);
        if (box.Width <= 0 || box.Height <= 0) return;
        var radius = IsCircle ? Math.Min(box.Width, box.Height) / 2 : CornerRadius;
        using (context.PushClip(new RoundedRect(box, radius)))
        {
            if (_image is null || (_blend < 1 && _before is null)) DrawPlaceholder(context, box);
            if (_before is { } old && _blend < 1) Draw(context, old, box);
            if (_image is { } image)
                using (context.PushOpacity(_blend)) Draw(context, image, box);
        }
        if (HasBorder)
            context.DrawRectangle(null, new Pen(Look.Solid(Look.Separator.Color.Fade(0.4)), 0.5), new RoundedRect(box.Deflate(0.25), radius));
    }

    private static void Draw(DrawingContext context, Bitmap image, Rect box)
    {
        var (w, h) = ((double)image.PixelSize.Width, (double)image.PixelSize.Height);
        // Fill: the longer side is cut.
        var k = Math.Min(w / box.Width, h / box.Height);
        var source = new Rect((w - box.Width * k) / 2, (h - box.Height * k) / 2, box.Width * k, box.Height * k);
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            context.DrawImage(image, source * (image.Size.Width / w), box);
    }

    private void DrawPlaceholder(DrawingContext context, Rect box)
    {
        context.FillRectangle(Look.Fill, box);
        if (Symbols.Get(Placeholder) is not { } symbol) return;
        var side = box.Width * 0.4;
        using (context.PushTransform(Matrix.CreateScale(side / 256, side / 256) * Matrix.CreateTranslation((box.Width - side) / 2, (box.Height - side) / 2)))
            context.DrawGeometry(Look.Tertiary, null, symbol);
    }
}
