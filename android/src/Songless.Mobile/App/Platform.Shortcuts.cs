using SkiaSharp;

namespace Songless.Mobile.App;

/// <param name="Opens">A songless:// link, or what <see cref="AppModel.OpenFrom"/> knows.</param>
/// <param name="Picture">A PNG that fills Android's round or square icon to its edges.</param>
public sealed record Shortcut(string Id, string Title, string Opens, byte[] Picture)
{
    /// <summary>One of the app's icons, white on the deep sea of its own icon.</summary>
    internal static byte[] Draw(string symbol)
    {
        const int size = 324, inner = 108;
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        var canvas = surface.Canvas;
        using var sea = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, size), [new SKColor(0x1F, 0x5C, 0x5C), new SKColor(0x0B, 0x24, 0x2B)], SKShaderTileMode.Clamp);
        using var back = new SKPaint { Shader = sea };
        canvas.DrawRect(0, 0, size, size, back);
        using var path = SKPath.ParseSvgPathData(Design.Symbols.PathData(symbol) ?? "");
        using var ink = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.Translate((size - inner) / 2f, (size - inner) / 2f);
        canvas.Scale(inner / 256f);
        canvas.DrawPath(path, ink);
        using var image = surface.Snapshot();
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}

public partial class Platform
{
    /// <summary>The shortcuts Android shows when the app's icon is held down, the first nearest to it.</summary>
    public virtual void SetShortcuts(IReadOnlyList<Shortcut> shortcuts) { }
}
