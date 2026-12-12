#if DEBUG
using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

namespace OpenMusic.App.Services;

/// <summary>
/// win-par-lyrics: Canvas in demo self-tests without YouTube. <c>canvas-mock</c> makes a local 20-second test video with
/// black bars burnt in (top and bottom, 12.5 % each) and serves it as every song's automatic Canvas, as Choose Canvas…'s
/// search results and preview, and as the source a chosen stretch is cut from (with Windows' own trimming, as in the app).
/// <c>canvas-choose &lt;start&gt; &lt;length&gt; &lt;pan&gt;</c> sets a choice for the current song directly,
/// <c>canvas-auto</c> and <c>canvas-none</c> the other two; <c>canvas-state</c> logs the choice.
/// </summary>
internal static class SelfTestCanvas
{
    public static async Task<bool> Run(string command, string arg)
    {
        switch (command)
        {
            case "canvas-mock":
                var path = await MakeVideoAsync();
                CanvasVideos.Mock = new MockCanvasVideos(path);
                Log.Info($"selftest: mock Canvas video {path} ({new FileInfo(path).Length / 1024} KB)");
                return true;
            case "canvas-choose" when App.Services.Player.Current is { } track:
                var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var choice = new CanvasChoice.Video("mockvideo01", parts[0], parts[1], parts.Length > 2 ? parts[2] : 0);
                if (CanvasVideos.Mock is { } mock) await mock.CutAsync(choice, await mock.SourceAsync(MockCanvasVideos.Video("mockvideo01", "Mock"), default), default);
                CanvasVideos.SetChoice(choice, track);
                return true;
            case "canvas-fail":
                // The next clips can't be played: a broken file.
                var broken = Path.Combine(AppServices.DataDirectory, "cache", "canvas-mock", "broken.mp4");
                await File.WriteAllTextAsync(broken, "not a video");
                CanvasVideos.Mock = new MockCanvasVideos(broken);
                return true;
            case "canvas-auto" when App.Services.Player.Current is { } track:
                CanvasVideos.SetChoice(null, track);
                return true;
            case "canvas-none" when App.Services.Player.Current is { } track:
                CanvasVideos.SetChoice(new CanvasChoice.Off(), track);
                return true;
            case "canvas-open":
                OpenMusic.App.Controls.CanvasChooser.Current?.OpenResult(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "window-state":
                // "window-state minimized|restored": as the taskbar does it.
                if (App.MainWindow?.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                {
                    if (arg == "minimized") presenter.Minimize();
                    else presenter.Restore(false);
                }
                return true;
            case "canvas-state":
                Log.Info($"selftest: canvas layer in Now Playing: {ShellPage.Current.NowPlayingCanvas.DebugState}");
                var current = App.Services.Player.Current;
                Log.Info($"selftest: canvas choice {(current is null ? "-" : System.Text.Encoding.UTF8.GetString(CanvasChoices.Encode(new Dictionary<string, CanvasChoice> { ["song"] = CanvasVideos.Choice(current) ?? new CanvasChoice.Off() })))} " +
                         $"(automatic: {(current is not null && CanvasVideos.Choice(current) is null)}), canvas setting {App.Services.Settings.Values.Canvas}");
                return true;
            default:
                return false;
        }
    }

    /// <summary>Two stills (warm, then cool) with stripes to see a sideways move, black bars above and below.</summary>
    private static async Task<string> MakeVideoAsync()
    {
        var folder = Path.Combine(AppServices.DataDirectory, "cache", "canvas-mock");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, "mock-letterboxed.mp4");
        if (File.Exists(target) && new FileInfo(target).Length > 0) return target;
        var composition = new MediaComposition();
        for (var i = 0; i < 2; i++)
        {
            var png = Path.Combine(folder, $"frame{i}.png");
            await File.WriteAllBytesAsync(png, await FrameAsync(i));
            composition.Clips.Add(await MediaClip.CreateFromImageFileAsync(await StorageFile.GetFileFromPathAsync(png), TimeSpan.FromSeconds(10)));
        }
        await File.WriteAllBytesAsync(target, []);
        var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(Windows.Media.MediaProperties.VideoEncodingQuality.HD720p);
        profile.Audio = null;
        var result = await composition.RenderToFileAsync(await StorageFile.GetFileFromPathAsync(target), MediaTrimmingPreference.Fast, profile);
        if (result != Windows.Media.Transcoding.TranscodeFailureReason.None) throw new IOException($"mock video: {result}");
        return target;
    }

    private static async Task<byte[]> FrameAsync(int index)
    {
        const int w = 1280, h = 720, bar = 90;
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                px[o + 3] = 255;
                if (y < bar || y >= h - bar) continue; // black bar
                var t = x / (double)w;
                var stripe = x / 80 % 2 == 0 ? 1.0 : 0.82;
                (double r, double g, double b) = index == 0 ? (230, 90 + 120 * t, 60) : (50, 110 + 80 * t, 220);
                if (Math.Abs(x - w / 2) < 6) (r, g, b) = (255, 255, 255); // the middle, to see a pan
                px[o + 2] = (byte)(r * stripe);
                px[o + 1] = (byte)(g * stripe);
                px[o] = (byte)(b * stripe);
            }
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, px);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, Windows.Storage.Streams.InputStreamOptions.None);
        return bytes;
    }
}

/// <summary>The test video for everything Canvas does (see <see cref="SelfTestCanvas"/>).</summary>
internal sealed class MockCanvasVideos(string video) : ICanvasVideos
{
    public static Track Video(string id, string title, bool official = false) => new()
    {
        ProviderID = id,
        Provider = ProviderId.YouTubeMusic,
        Title = title,
        Artists = [new ArtistRef { Name = "Demo Channel" }],
        Duration = 20,
        Extra = official ? new Dictionary<string, string> { ["musicVideoType"] = "MUSIC_VIDEO_TYPE_OMV" } : null!,
    };

    public async Task<CanvasClip?> ClipAsync(Track track, CancellationToken ct)
    {
        switch (CanvasVideos.Choice(track))
        {
            case CanvasChoice.Off:
                return null;
            case CanvasChoice.Video chosen:
                var file = YouTubeMusicProvider.ChosenFile(AppServices.CanvasDirectory, chosen);
                if (!File.Exists(file)) file = await CutAsync(chosen, await SourceAsync(Video(chosen.Id, ""), ct), ct);
                return new CanvasClip.File(file);
            default:
                await Task.Delay(300, ct);
                return new CanvasClip.File(video);
        }
    }

    public async Task<IReadOnlyList<Track>> SearchAsync(string query, CancellationToken ct)
    {
        await Task.Delay(200, ct);
        return [Video("mockvideo01", $"{query} (Official Video)", official: true), Video("mockvideo02", $"{query} – fan edit"), Video("mockvideo03", $"{query} live")];
    }

    public Task<CanvasEditorSource> SourceAsync(Track clip, CancellationToken ct) =>
        Task.FromResult(new CanvasEditorSource(clip.ProviderID, 20, new Uri(video), null, null, null));

    public async Task<string> CutAsync(CanvasChoice.Video choice, CanvasEditorSource source, CancellationToken ct)
    {
        var target = YouTubeMusicProvider.ChosenFile(AppServices.CanvasDirectory, choice);
        await CanvasVideos.TrimAsync(video, choice.Start, choice.Length, target + ".part.mp4", ct);
        File.Move(target + ".part.mp4", target, overwrite: true);
        return target;
    }
}
#endif
