using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

namespace OpenMusic.App.Services;

/// <summary>A video as the Canvas editor previews and cuts it.</summary>
internal sealed record CanvasEditorSource(string VideoId, double Length, Uri PreviewUrl, string? UserAgent, CanvasStoryboard? Storyboard, object? Inner);

/// <summary>
/// Where Canvas clips come from (iOS: <c>AppModel.canvasYouTube</c> and the provider's Canvas methods): the automatic
/// clip for a song (which honors the listener's choice), and for Choose Canvas… the search, a video's preview and the
/// cut of the chosen stretch. YouTube Music in the app; a local test video in demo self-tests (<c>canvas-mock</c>).
/// </summary>
internal interface ICanvasVideos
{
    Task<CanvasClip?> ClipAsync(Track track, CancellationToken ct);
    /// <summary>The one that is on this device already; nobody is asked.</summary>
    CanvasClip? Saved(Track track);
    Task<IReadOnlyList<Track>> SearchAsync(string query, CancellationToken ct);
    Task<CanvasEditorSource> SourceAsync(Track video, CancellationToken ct);
    Task<string> CutAsync(CanvasChoice.Video choice, CanvasEditorSource source, CancellationToken ct);
    /// <summary>The whole video of the song's Canvas, for playing along (<see cref="CanvasFullVideos"/>); fetched only when
    /// <paramref name="mayFetch"/> (not on a metered connection).</summary>
    Task<CanvasFullVideo?> FullVideoAsync(Track playing, bool mayFetch, CancellationToken ct);
    /// <summary>Remembers what lining the song up with its video found (null: not sure).</summary>
    void RememberLineup(Track playing, string videoId, double? offset);
}

internal sealed class YouTubeCanvasVideos(YouTubeMusicProvider youtube) : ICanvasVideos
{
    public Task<CanvasClip?> ClipAsync(Track track, CancellationToken ct) => youtube.CanvasClipAsync(track, AppServices.CanvasDirectory, ct);

    public CanvasClip? Saved(Track track) =>
        youtube.SavedCanvas(YouTubeMusicProvider.CanvasKey(track), AppServices.CanvasDirectory) is { } saved ? new CanvasClip.File(saved.Path) : null;

    public Task<IReadOnlyList<Track>> SearchAsync(string query, CancellationToken ct) => youtube.SearchCanvasVideosAsync(query, ct);

    public async Task<CanvasEditorSource> SourceAsync(Track video, CancellationToken ct)
    {
        var source = await youtube.CanvasSourceAsync(video.ProviderID, ct);
        return new CanvasEditorSource(source.VideoId, source.Length, source.PreviewUrl, source.UserAgent, source.Storyboard, source);
    }

    public Task<string> CutAsync(CanvasChoice.Video choice, CanvasEditorSource source, CancellationToken ct) =>
        youtube.CutChosenCanvasAsync(choice, AppServices.CanvasDirectory, source.Inner as CanvasSource, ct);

    public Task<CanvasFullVideo?> FullVideoAsync(Track playing, bool mayFetch, CancellationToken ct) =>
        youtube.CanvasFullVideoAsync(playing, AppServices.CanvasDirectory, mayFetch, ct);

    public void RememberLineup(Track playing, string videoId, double? offset) =>
        YouTubeMusicProvider.RememberCanvasLineup(playing, videoId, AppServices.CanvasDirectory, offset);
}

/// <summary>The listener's Canvas choices and the video work around them (Windows' own media editing).</summary>
internal static class CanvasVideos
{
    private static CanvasChoices? _choices;

    /// <summary>Kept for good in the data folder (not the cache): <c>canvas.choices.v1</c> as the iPhone keeps it.</summary>
    public static CanvasChoices Choices => _choices ??= new CanvasChoices(Path.Combine(AppServices.DataDirectory, "canvas-choices.json"));

#if DEBUG
    /// <summary>Demo self-tests: a local test video instead of YouTube (<c>canvas-mock</c>).</summary>
    public static ICanvasVideos? Mock { get; set; }
#endif

    /// <summary>A choice was set: Canvas views look again.</summary>
    public static event Action? ChoicesChanged;

    /// <summary>One of the listener's files has another match: the clip found with the one before goes.</summary>
    public static void MatchChanged(string song)
    {
        YouTubeMusicProvider.ForgetCanvas(song, AppServices.CanvasDirectory);
        if (App.Services.Player.Current is { } now && YouTubeMusicProvider.CanvasKey(now) == song) ChoicesChanged?.Invoke();
    }

    /// <summary>A Private Session began or ended while one of the listener's files plays: Canvas views look again, but for a
    /// saved loop that shows. A lookup that waits ends, and afterwards it is made up for.</summary>
    public static event Action? PrivacyTurned;

    public static void PrivacyChanged()
    {
        if (App.Services.Player.Current is { } now && OpenMusic.Core.Library.OwnShare.IsOwnOrFor(now)) PrivacyTurned?.Invoke();
    }

    /// <summary>The listener's other devices get it: the song whose Canvas was chosen here, and the choice (null: back to
    /// automatic).</summary>
    public static Action<string, JsonObject?>? ShareChoice { get; set; }
    /// <summary>A restored backup brought choices.</summary>
    public static Action? ShareRestored { get; set; }

    /// <summary>The listener's choice for <paramref name="track"/>: off, their stretch of a video, or null (automatic).</summary>
    public static CanvasChoice? Choice(Track track) => Choices.Choice(YouTubeMusicProvider.CanvasKey(track));

    public static void SetChoice(CanvasChoice? choice, Track track)
    {
        var song = YouTubeMusicProvider.CanvasKey(track);
        if (!Choices.Set(choice, song))
        {
            Log.Info("canvas: the file with the choices can't be read or written now");
            ShellPage.Current?.ShowNotice(Strings.T("The Canvas couldn't be saved. Try again."), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            return;
        }
        Log.Info($"canvas: {track.Title}: {choice switch { CanvasChoice.Off => "no Canvas", CanvasChoice.Video v => $"chosen {v.Id}", _ => "automatic" }}");
        ShareChoice?.Invoke(song, choice is null ? null : Json(new Dictionary<string, CanvasChoice> { [song] = choice }).GetValueOrDefault(song));
        ChoicesChanged?.Invoke();
        var text = choice switch
        {
            CanvasChoice.Video => Strings.T("Canvas set"),
            CanvasChoice.Off => Strings.T("No Canvas for this song"),
            _ => Strings.T("Automatic Canvas"),
        };
        ShellPage.Current?.ShowNotice(text, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success);
    }

    /// <summary>The choices as a backup carries them, each song's JSON as the iPhone writes it.</summary>
    public static Dictionary<string, JsonObject> BackupChoices() => Json(Choices.All);

    private static Dictionary<string, JsonObject> Json(Dictionary<string, CanvasChoice> choices) =>
        (JsonNode.Parse(CanvasChoices.Encode(choices)) as JsonObject ?? []).Where(p => p.Value is JsonObject)
            .ToDictionary(p => p.Key, p => (JsonObject)p.Value!.DeepClone(), StringComparer.Ordinal);

    /// <summary>Takes a restored backup's choices; what plays shows its Canvas at once.</summary>
    public static void TakeBackupChoices(Dictionary<string, JsonObject> choices)
    {
        var all = new JsonObject(choices.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value.DeepClone())));
        var changed = Choices.Merge(CanvasChoices.Decode(Encoding.UTF8.GetBytes(all.ToJsonString())));
        if (changed == 0) return;
        Log.Info($"canvas: {changed} choices from the backup");
        ShareRestored?.Invoke();
        ChoicesChanged?.Invoke();
    }

    /// <summary>Choices made on another device; null: back to automatic. What plays shows its Canvas at once.</summary>
    public static void TakeSharedChoices(IReadOnlyDictionary<string, JsonObject?> choices)
    {
        var all = new JsonObject(choices.Where(p => p.Value is not null).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value!.DeepClone())));
        Choices.Merge(CanvasChoices.Decode(Encoding.UTF8.GetBytes(all.ToJsonString())));
        foreach (var (song, choice) in choices)
            if (choice is null) Choices.Set(null, song);
        Log.Info($"canvas: {choices.Count} choices from another device");
        ChoicesChanged?.Invoke();
    }

    /// <summary>Whether this version knows this kind of choice.</summary>
    public static bool IsReadable(JsonObject choice) =>
        CanvasChoices.Decode(Encoding.UTF8.GetBytes(new JsonObject { ["x"] = choice.DeepClone() }.ToJsonString())).Count == 1;

    /// <summary>Writes <paramref name="length"/> seconds from <paramref name="start"/> of <paramref name="source"/> to
    /// <paramref name="target"/>, exactly (re-encoded, silent), for a chosen Canvas.</summary>
    public static async Task TrimAsync(string source, double start, double length, string target, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(source);
        var clip = await MediaClip.CreateFromFileAsync(file);
        var total = clip.OriginalDuration;
        clip.TrimTimeFromStart = TimeSpan.FromSeconds(Math.Clamp(start, 0, Math.Max(0, total.TotalSeconds - 0.5)));
        var end = clip.TrimTimeFromStart + TimeSpan.FromSeconds(length);
        clip.TrimTimeFromEnd = end < total ? total - end : TimeSpan.Zero;
        var composition = new MediaComposition();
        composition.Clips.Add(clip);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllBytesAsync(target, [], ct);
        var output = await StorageFile.GetFileFromPathAsync(target);
        var encoding = clip.GetVideoEncodingProperties();
        var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(Windows.Media.MediaProperties.VideoEncodingQuality.HD1080p);
        if (encoding.Width > 0 && encoding.Height > 0)
        {
            profile.Video.Width = encoding.Width;
            profile.Video.Height = encoding.Height;
        }
        profile.Audio = null;
        var result = Windows.Media.Transcoding.TranscodeFailureReason.Unknown;
        if (!AppGraphics.OnProcessor) result = await composition.RenderToFileAsync(output, MediaTrimmingPreference.Precise, profile).AsTask(ct);
        else
        {
            // A MediaComposition doesn't render without a graphics card (0xC00D6D60); the transcoder does.
            var transcoder = new Windows.Media.Transcoding.MediaTranscoder
            {
                HardwareAccelerationEnabled = false, AlwaysReencode = true, TrimStartTime = clip.TrimTimeFromStart, TrimStopTime = end < total ? end : total,
            };
            var ready = await transcoder.PrepareFileTranscodeAsync(file, output, profile).AsTask(ct);
            if (ready.CanTranscode) await ready.TranscodeAsync().AsTask(ct);
            result = ready.FailureReason;
        }
        if (result != Windows.Media.Transcoding.TranscodeFailureReason.None) throw new IOException($"render: {result}");
    }

    /// <summary>Frames of a saved clip as small images (the editor's filmstrip for a local video).</summary>
    public static async Task<List<ImageSource?>> FileThumbnailsAsync(string path, double length, int count, CancellationToken ct)
    {
        var result = new List<ImageSource?>();
        try
        {
            var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            var (w, h) = Thumb(clip);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var t = TimeSpan.FromSeconds(Math.Min(clip.OriginalDuration.TotalSeconds - 0.1, length * (i + 0.5) / count));
                using var stream = await composition.GetThumbnailAsync(t, w, h, VideoFramePrecision.NearestKeyFrame);
                var image = new BitmapImage();
                await image.SetSourceAsync(stream);
                result.Add(image);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info($"canvas: no filmstrip ({e.GetType().Name}: {e.Message})");
        }
        return result;
    }

    /// <summary>The thumbnails of a YouTube video's storyboard (a few sprite sheets) for the filmstrip.</summary>
    public static async Task<List<ImageSource?>> StoryboardThumbnailsAsync(CanvasStoryboard board, double length, string? userAgent, int count, CancellationToken ct)
    {
        var result = new List<ImageSource?>();
        var sheets = new Dictionary<int, byte[]?>();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (userAgent is not null) http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        for (var i = 0; i < count; i++)
        {
            var (sheet, x, y, w, h) = board.Cell(length * (i + 0.5) / count);
            if (!sheets.TryGetValue(sheet, out var bytes))
            {
                try { bytes = sheet < board.Sheets.Count ? await http.GetByteArrayAsync(board.Sheets[sheet], ct) : null; }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { bytes = null; }
                sheets[sheet] = bytes;
            }
            result.Add(bytes is null ? null : await CropAsync(bytes, x, y, w, h));
        }
        return result;
    }

    private static async Task<ImageSource?> CropAsync(byte[] bytes, int x, int y, int w, int h)
    {
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            if (x + w > decoder.PixelWidth || y + h > decoder.PixelHeight) return null;
            var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform { Bounds = new BitmapBounds { X = (uint)x, Y = (uint)y, Width = (uint)w, Height = (uint)h } },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            return source;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>A thumbnail size in the clip's own shape (a thumbnail of another shape would come with bars of its own).</summary>
    private static (int W, int H) Thumb(MediaClip clip, int width = 160)
    {
        var p = clip.GetVideoEncodingProperties();
        var aspect = p.Width > 0 && p.Height > 0 ? (double)p.Width / p.Height : 16.0 / 9;
        return (width, (int)Math.Max(16, Math.Round(width / aspect)));
    }

    // MARK: Black bars

    private static readonly Dictionary<string, CanvasLetterbox.Box?> Bars = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The burnt-in black bars of a saved clip (iOS <c>CanvasLetterbox.detect</c>): three frames, a band counts
    /// only where it is dark in all of them. Remembered per file for the session.</summary>
    public static async Task<CanvasLetterbox.Box?> BarsAsync(string path, CancellationToken ct)
    {
        lock (Bars) if (Bars.TryGetValue(path, out var known)) return known;
        CanvasLetterbox.Box? box = null;
        try
        {
            var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            var length = clip.OriginalDuration.TotalSeconds;
            var (w, h) = Thumb(clip, 360); // fine enough that a bar's last part-dark row is small
            var frames = new List<CanvasLetterbox.Box?>();
            foreach (var t in new[] { 0.5, length / 2, length - 0.5 })
            {
                ct.ThrowIfCancellationRequested();
                using var stream = await composition.GetThumbnailAsync(TimeSpan.FromSeconds(Math.Clamp(t, 0, Math.Max(0, length - 0.05))), w, h, VideoFramePrecision.NearestFrame);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                    new BitmapTransform { ScaledWidth = (uint)w, ScaledHeight = (uint)h }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                // Each pixel's brightest channel: dark violet isn't black.
                frames.Add(CanvasLetterbox.Frame(CanvasLetterbox.Brightest(data.DetachPixelData()), (int)w, (int)h));
            }
            box = CanvasLetterbox.Combine(frames);
            Log.Info(box is { } b
                ? FormattableString.Invariant($"canvas: black bars in {Path.GetFileName(path)}: top {b.Top:P0}, bottom {1 - b.Bottom:P0}, left {b.Left:P0}, right {1 - b.Right:P0}")
                : $"canvas: no black bars in {Path.GetFileName(path)}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            Log.Info($"canvas: couldn't look for black bars ({e.GetType().Name}: {e.Message})");
            return null;
        }
        lock (Bars) Bars[path] = box;
        return box;
    }
}
