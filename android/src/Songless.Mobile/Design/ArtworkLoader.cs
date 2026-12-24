using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using SkiaSharp;

namespace Songless.Mobile.Design;

/// <summary>Covers: memory, then disk, then network, decoded off the UI thread to the size shown (Artwork.swift's
/// ArtworkPipeline).</summary>
public sealed partial class ArtworkLoader
{
    /// <summary>Where the picture of one of the listener's own songs is now (<see cref="App.OwnFiles.CoverOf"/>). UI thread.</summary>
    public static Func<Artwork, int, Uri?>? Own { get; set; }

    /// <summary>Those pictures may be others now.</summary>
    public static event Action? OwnChanged;
    public static void TellOwn() => OwnChanged?.Invoke();

    /// <summary>The address to load a cover from. Everything that shows one asks here: an own song's (<c>songless-own://</c>) says
    /// only whose it is.</summary>
    public static Uri? AddressOf(Artwork? artwork, int pixels) => artwork?.Url(pixels) is { } url ? OwnCover.IsOwn(url) ? Own?.Invoke(artwork, pixels) ?? artwork.WebUrl(pixels) : url : null;

    public static ArtworkLoader Shared { get; } = new();

    private const long MemoryLimit = 72L * 1024 * 1024;
    private const long DiskLimit = 200L * 1024 * 1024;
    private static readonly int[] Buckets = [64, 128, 192, 256, 384, 512, 768, 1024, 1600];

    private readonly record struct Key(Uri Url, int Pixels);

    private readonly Dictionary<Key, LinkedListNode<(Key Key, Bitmap Image, long Cost)>> _memory = [];
    private readonly LinkedList<(Key Key, Bitmap Image, long Cost)> _recent = new();
    private long _held;
    private readonly Dictionary<Key, Task<Bitmap?>> _running = [];
    private readonly SemaphoreSlim _slots = new(6);
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Where fetched covers are kept; null keeps nothing (demo, screenshots).</summary>
    public string? CacheDirectory { get; set; }

    public static int Bucket(double pixels) => Buckets.FirstOrDefault(b => b >= pixels, 2048);

    /// <summary>UI thread.</summary>
    public Bitmap? Cached(Uri url, double pixels)
    {
        if (!_memory.TryGetValue(new Key(url, Bucket(pixels)), out var node)) return null;
        _recent.Remove(node);
        _recent.AddFirst(node);
        return node.Value.Image;
    }

    /// <summary>The cover at least this many pixels wide, or null when it can't be had. UI thread.</summary>
    public async Task<Bitmap?> LoadAsync(Uri url, double pixels)
    {
        if (Cached(url, pixels) is { } hit) return hit;
        var key = new Key(url, Bucket(pixels));
        if (_running.TryGetValue(key, out var running)) return await running;
        var task = Run(key);
        _running[key] = task;
        try
        {
            return await task;
        }
        finally
        {
            _running.Remove(key);
        }
    }

    private async Task<Bitmap?> Run(Key key)
    {
        foreach (var delay in (int[])[0, 1000, 3000])
        {
            if (delay > 0) await Task.Delay(delay);
            var image = await Task.Run(async () =>
            {
                using var decoded = await DecodeAsync(key.Url, key.Pixels).ConfigureAwait(false);
                return decoded is null ? null : ToBitmap(decoded);
            });
            if (image is null) continue;
            Keep(key, image);
            return image;
        }
        return null;
    }

    private void Keep(Key key, Bitmap image)
    {
        if (_memory.ContainsKey(key)) return;
        var cost = (long)image.PixelSize.Width * image.PixelSize.Height * 4;
        _memory[key] = _recent.AddFirst((key, image, cost));
        _held += cost;
        // Not disposed: a view may still show it. It goes with its last reference.
        while (_held > MemoryLimit && _recent.Last is { } last && _recent.Count > 1)
        {
            _recent.RemoveLast();
            _memory.Remove(last.Value.Key);
            _held -= last.Value.Cost;
        }
    }

    public Task<ArtworkPalette?> SampleAsync(Uri url) => Task.Run(async () =>
    {
        using var image = await DecodeAsync(url, 64).ConfigureAwait(false);
        return image is null ? null : ArtworkPalette.Sample(image);
    });

    private async Task<SKBitmap?> DecodeAsync(Uri url, int pixels)
    {
        if (MockArtwork.IsMock(url))
        {
            var size = Math.Clamp(pixels, 16, 2048);
            var bgra = MockArtwork.Render(url, size);
            var drawn = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            System.Runtime.InteropServices.Marshal.Copy(bgra, 0, drawn.GetPixels(), bgra.Length);
            return drawn;
        }
        var data = await BytesAsync(url).ConfigureAwait(false);
        return data is null ? null : Decode(data, pixels, url.Host.EndsWith("ytimg.com", StringComparison.Ordinal));
    }

    private static SKBitmap? Decode(byte[] data, int pixels, bool videoBars)
    {
        using var codec = SKCodec.Create(new MemoryStream(data));
        if (codec is null) return null;
        var info = codec.Info;
        // JPEGs decode straight to a half, a quarter, an eighth.
        var scaled = codec.GetScaledDimensions(Math.Min(1f, pixels / (float)Math.Max(1, Math.Min(info.Width, info.Height))));
        var bitmap = new SKBitmap(new SKImageInfo(Math.Max(1, scaled.Width), Math.Max(1, scaled.Height), SKColorType.Bgra8888, SKAlphaType.Premul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            return null;
        }
        var shorter = Math.Min(bitmap.Width, bitmap.Height);
        if (shorter > pixels * 1.5)
        {
            var k = pixels / (double)shorter;
            var small = bitmap.Resize(new SKImageInfo((int)Math.Round(bitmap.Width * k), (int)Math.Round(bitmap.Height * k), SKColorType.Bgra8888, SKAlphaType.Premul),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            if (small is not null)
            {
                bitmap.Dispose();
                bitmap = small;
            }
        }
        if (videoBars && WithoutVideoBars(bitmap) is { } trimmed)
        {
            bitmap.Dispose();
            bitmap = trimmed;
        }
        return bitmap;
    }

    /// <summary>A YouTube thumbnail (4:3, a 16:9 picture with black bars burnt in) cut to its picture.</summary>
    private static SKBitmap? WithoutVideoBars(SKBitmap image)
    {
        if (Math.Abs(image.Width / (double)image.Height - 4.0 / 3) > 0.05) return null;
        bool Dark(double at)
        {
            var y = Math.Clamp((int)(at * image.Height), 0, image.Height - 1);
            for (var i = 0; i < 32; i++)
            {
                var p = image.GetPixel(i * image.Width / 32, y);
                if (p.Red >= 24 || p.Green >= 24 || p.Blue >= 24) return false;
            }
            return true;
        }
        if (!Dark(0.02) || !Dark(0.07) || !Dark(0.93) || !Dark(0.98)) return null;
        var bar = image.Height / 8;
        var cut = new SKBitmap();
        using var part = new SKBitmap();
        if (!image.ExtractSubset(part, new SKRectI(0, bar, image.Width, image.Height - bar))) return null;
        return part.CopyTo(cut, SKColorType.Bgra8888) ? cut : null;
    }

    private async Task<byte[]?> BytesAsync(Uri url)
    {
        try
        {
            if (url.IsFile) return File.Exists(url.LocalPath) ? await File.ReadAllBytesAsync(url.LocalPath).ConfigureAwait(false) : null;
            var file = CacheDirectory is { } dir
                ? Path.Combine(dir, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)))[..32]) : null;
            if (file is not null && File.Exists(file))
            {
                var kept = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
                if (kept.Length > 0)
                {
                    File.SetLastAccessTimeUtc(file, DateTime.UtcNow);
                    return kept;
                }
            }
            await _slots.WaitAsync().ConfigureAwait(false);
            try
            {
                var data = await _http.GetByteArrayAsync(url).ConfigureAwait(false);
                if (file is not null && data.Length > 0)
                {
                    Directory.CreateDirectory(CacheDirectory!);
                    var part = file + "." + Environment.CurrentManagedThreadId + ".part";
                    await File.WriteAllBytesAsync(part, data).ConfigureAwait(false);
                    File.Move(part, file, true);
                }
                return data;
            }
            finally
            {
                _slots.Release();
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return SavedCover(url);
        }
    }

    /// <summary>Takes the covers looked at longest ago off the disk once there are more than 200 MB. Off the UI thread.</summary>
    public void Trim()
    {
        if (CacheDirectory is not { } dir || !Directory.Exists(dir)) return;
        var files = new DirectoryInfo(dir).GetFiles().OrderByDescending(f => f.LastAccessTimeUtc).ToList();
        long sum = 0;
        foreach (var file in files)
        {
            sum += file.Length;
            if (sum <= DiskLimit) continue;
            try { file.Delete(); } catch (IOException) { }
        }
    }

    private static Bitmap ToBitmap(SKBitmap image) =>
        new(PixelFormat.Bgra8888, AlphaFormat.Premul, image.GetPixels(), new PixelSize(image.Width, image.Height), new Vector(96, 96), image.RowBytes);
}
