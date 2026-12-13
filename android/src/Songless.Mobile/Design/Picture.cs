using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace Songless.Mobile.Design;

/// <summary>A view as a PNG, to share.</summary>
public static class Picture
{
    private const double Scale = 3;

    /// <summary>Draws the view as wide as given (in points, three pixels each) and as high as it needs, and opens the share
    /// sheet with it.</summary>
    public static async Task ShareAsync(Control view, double width, string name, string title)
    {
        var folder = Platform.Current.ShareDirectory;
        var path = Path.Combine(folder, string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ".png");
        using var picture = Draw(view, width);
        await Task.Run(() =>
        {
            // Only the last one is kept.
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);
            picture.Save(path);
        });
        Platform.Current.ShareFile(path, title, "image/png");
    }

    public static RenderTargetBitmap Draw(Control view, double width)
    {
        view.Width = width;
        view.Measure(new Size(width, double.PositiveInfinity));
        var size = new Size(width, Math.Ceiling(view.DesiredSize.Height));
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        var picture = new RenderTargetBitmap(new PixelSize((int)(size.Width * Scale), (int)(size.Height * Scale)), new Vector(96 * Scale, 96 * Scale));
        picture.Render(view);
        return picture;
    }
}
