using OpenMusic.Core.Library;
using Microsoft.UI.Xaml.Media.Imaging;

namespace OpenMusic.App.Controls;

/// <summary>
/// win-n-data: a Songless playlist's own cover photo (Edit Details, or made on the iPhone) as an image, decoded at the
/// size asked for and kept for the session (the newest 48), so pages and the sidebar don't decode it again.
/// </summary>
internal static class MixCoverImage
{
    private static readonly Dictionary<(Guid Id, int Hash, int Pixels), BitmapImage> Cache = [];
    private static readonly Queue<(Guid, int, int)> Order = new();

    public static BitmapImage? For(Mix mix, int pixels)
    {
        if (mix.Cover is not { Length: > 0 } bytes) return null;
        var hash = new HashCode();
        hash.AddBytes(bytes);
        var key = (mix.Id, hash.ToHashCode(), pixels);
        if (Cache.TryGetValue(key, out var hit)) return hit;
        var image = new BitmapImage { DecodePixelWidth = pixels, DecodePixelType = DecodePixelType.Physical };
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            image.SetSource(stream.AsRandomAccessStream());
        }
        catch (Exception e)
        {
            Services.Log.Info($"mix cover: can't read the photo of {mix.Id}: {e.Message}");
            return null;
        }
        Cache[key] = image;
        Order.Enqueue(key);
        while (Order.Count > 48) Cache.Remove(Order.Dequeue());
        return image;
    }
}
