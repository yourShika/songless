using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using OpenMusic.Providers.YouTube.InnerTube;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

namespace OpenMusic.App.Services;

/// <summary>
/// Whether a video's picture is worth showing as a Canvas (iOS: <c>CanvasStill</c> and <c>CanvasText</c>): not one still
/// picture with the song under it, not black, not a lyric video. Official music videos are only read for lyrics.
/// </summary>
internal static class CanvasPicture
{
    /// <summary>Why the clip makes no Canvas, or null.</summary>
    public static async Task<string?> CheckAsync(string path, bool official, CancellationToken ct) =>
        (official ? null : await StillAsync(path, ct)) ?? await CanvasText.LyricsAsync(path, ct);

    private static async Task<string?> StillAsync(string path, CancellationToken ct)
    {
        try
        {
            var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            var length = clip.OriginalDuration.TotalSeconds;
            if (length < 1) return null;
            var frames = new List<byte[]>();
            for (var i = 0; i < 4; i++)
            {
                ct.ThrowIfCancellationRequested();
                using var stream = await composition.GetThumbnailAsync(TimeSpan.FromSeconds(0.4 + (length - 0.8) * i / 3), 160, 90, VideoFramePrecision.NearestFrame);
                frames.Add(await GrayAsync(await BitmapDecoder.CreateAsync(stream), CanvasStill.FrameWidth, CanvasStill.FrameHeight));
            }
            return CanvasStill.Clip(frames);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info($"canvas: couldn't compare frames ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }

    /// <summary>Why a video makes no Canvas by its scrub thumbnails (one small sheet of them), or null.</summary>
    public static async Task<string?> StoryboardAsync(CanvasStoryboard board, CancellationToken ct)
    {
        try
        {
            if (board.Sheets.Count == 0) return null;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", InnerTubeProfile.VisionOS.UserAgent);
            using var stream = new MemoryStream(await http.GetByteArrayAsync(board.Sheets[0], ct));
            var decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
            int width = (int)decoder.PixelWidth, height = (int)decoder.PixelHeight;
            return CanvasStill.Storyboard(await GrayAsync(decoder, width, height), width, height, board.Width, board.Height, board.Columns, board.Rows, board.Count);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Log.Info($"canvas: no scrub thumbnails ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }

    private static async Task<byte[]> GrayAsync(BitmapDecoder decoder, int width, int height)
    {
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var px = data.DetachPixelData();
        var gray = new byte[width * height];
        for (var i = 0; i < gray.Length; i++) gray[i] = (byte)((px[4 * i + 2] * 299 + px[4 * i + 1] * 587 + px[4 * i] * 114) / 1000);
        return gray;
    }
}
