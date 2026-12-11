using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>
/// Covers cut from a music video often carry the video's black bars burnt in (a 16:9 frame in a square or 4:3
/// thumbnail). They're cut off here, once, when the file is downloaded, so every view shows the picture alone, as on
/// the iPhone. Only bars on both sides, alike and clearly black, with a real picture between them, count.
/// </summary>
public static class VideoBars
{
    private const int SampleWidth = 64;

    public static async Task<byte[]> CropAsync(byte[] file)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(file.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            uint width = decoder.OrientedPixelWidth, height = decoder.OrientedPixelHeight;
            if (width < 64 || height < 64) return file;
            var sampleHeight = (uint)Math.Max(16, Math.Round((double)SampleWidth * height / width));
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform { ScaledWidth = SampleWidth, ScaledHeight = sampleHeight, InterpolationMode = BitmapInterpolationMode.Linear },
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            var px = data.DetachPixelData();
            int w = SampleWidth, h = (int)sampleHeight;
            bool Dark(int x, int y)
            {
                var i = (y * w + x) * 4;
                return Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])) < 22;
            }
            bool DarkRow(int y)
            {
                var dark = 0;
                for (var x = 0; x < w; x++) if (Dark(x, y)) dark++;
                return dark >= w * 0.97;
            }
            bool DarkColumn(int x)
            {
                var dark = 0;
                for (var y = 0; y < h; y++) if (Dark(x, y)) dark++;
                return dark >= h * 0.97;
            }
            int top = 0, bottom = 0, left = 0, right = 0;
            while (top < h && DarkRow(top)) top++;
            while (bottom < h - top && DarkRow(h - 1 - bottom)) bottom++;
            while (left < w && DarkColumn(left)) left++;
            while (right < w - left && DarkColumn(w - 1 - right)) right++;
            static bool Bars(int a, int b, int size) => a >= size * 0.06 && b >= size * 0.06 && Math.Abs(a - b) <= size * 0.07 && size - a - b >= size * 0.4;
            var rows = Bars(top, bottom, h);
            var columns = Bars(left, right, w);
            if (!rows && !columns) return file;
            // In the file's pixels, a little inside the bars (their edge is soft).
            double sy = (double)height / h, sx = (double)width / w;
            uint y0 = rows ? (uint)Math.Ceiling((top + 0.5) * sy) : 0, y1 = rows ? (uint)Math.Floor((h - bottom - 0.5) * sy) : height;
            uint x0 = columns ? (uint)Math.Ceiling((left + 0.5) * sx) : 0, x1 = columns ? (uint)Math.Floor((w - right - 0.5) * sx) : width;
            if (y1 <= y0 + 32 || x1 <= x0 + 32) return file;
            stream.Seek(0);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateForTranscodingAsync(output, decoder);
            encoder.BitmapTransform.Bounds = new BitmapBounds { X = x0, Y = y0, Width = x1 - x0, Height = y1 - y0 };
            await encoder.FlushAsync();
            var bytes = new byte[output.Size];
            output.Seek(0);
            await output.ReadAsync(bytes.AsBuffer(), (uint)output.Size, InputStreamOptions.None);
            return bytes.Length > 0 ? bytes : file;
        }
        catch (Exception)
        {
            return file;
        }
    }
}
