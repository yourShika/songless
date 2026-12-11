using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Media.Ocr;
using Windows.Storage;

namespace OpenMusic.App.Services;

/// <summary>
/// Tells a lyric video by its picture (iOS: <c>CanvasText</c>): the words of the song written large over most of it,
/// different words from frame to frame. A channel's logo or a title card stays the same or shows once, so it takes big
/// text in most sampled frames and several different lines among them. Read with Windows' own text recognition.
/// </summary>
public static class CanvasText
{
    private const int Frames = 6;
    private const int TextFrames = 3;
    private const int DifferentLines = 3;
    /// <summary>Text lower than this share of the frame's height is a caption, a logo or credits, not lyrics.</summary>
    private const double MinimumHeight = 0.045;
    private const int MinimumLetters = 6;

    /// <summary>Why the clip makes no Canvas ("is a lyric video (…)"), or null (or when it can't be read).</summary>
    public static async Task<string?> LyricsAsync(string path, CancellationToken ct)
    {
        try
        {
            // Every installed text-recognition language (Russian lyrics need the Russian one): each frame is read by all
            // of them and the reading with the most letters counts.
            var engines = OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).Where(e => e is not null).ToList();
            if (engines.Count == 0 && OcrEngine.TryCreateFromUserProfileLanguages() is { } fallback) engines.Add(fallback);
            if (engines.Count == 0) return null;
            var file = await StorageFile.GetFileFromPathAsync(path);
            var clip = await MediaClip.CreateFromFileAsync(file);
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            var length = clip.OriginalDuration.TotalSeconds;
            if (length < 1) return null;
            var read = 0;
            var withText = 0;
            var lines = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < Frames; i++)
            {
                ct.ThrowIfCancellationRequested();
                var t = TimeSpan.FromSeconds(0.3 + (length - 0.6) * i / (Frames - 1));
                using var stream = await composition.GetThumbnailAsync(t, 960, 540, VideoFramePrecision.NearestFrame);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                read++;
                var text = "";
                foreach (var engine in engines)
                {
                    var reading = Big(await engine!.RecognizeAsync(bitmap), bitmap.PixelHeight);
                    if (reading.Count(char.IsLetter) > text.Count(char.IsLetter)) text = reading;
                }
                if (text.Count(char.IsLetter) >= MinimumLetters)
                {
                    withText++;
                    lines.Add(text);
                }
            }
            if (read < Frames - 2) return null;
            var summary = $"text in {withText} of {Frames} frames, {lines.Count} different" + (lines.FirstOrDefault() is { } l ? $", e.g. “{l}”" : "");
            OpenMusic.App.Services.Log.Info("canvas: " + summary);
            return withText >= TextFrames && lines.Count >= DifferentLines ? $"is a lyric video ({summary})" : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            OpenMusic.App.Services.Log.Info($"canvas: reading text failed ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }

    /// <summary>The big words, lowercased, letters and spaces only.</summary>
    private static string Big(OcrResult result, int height)
    {
        var words = result.Lines.SelectMany(line => line.Words).Where(w => w.BoundingRect.Height >= MinimumHeight * height).Select(w => w.Text);
        var joined = string.Join(' ', words).ToLowerInvariant();
        return string.Join(' ', new string(joined.Select(c => char.IsLetter(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
