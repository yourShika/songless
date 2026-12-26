using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics.Imaging;
using Windows.Networking.Connectivity;
using Windows.Storage;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>
/// Loads artwork for <see cref="Image"/>s and brushes. http(s) art is downloaded, measured from its header, then decoded
/// by XAML (off the UI thread) to the size it's shown at: its short side at the requested physical pixels, never larger
/// than the file, so a 544 px cover shown at 172 px costs 172² × 4 bytes, not 544² × 4. The mock's <c>openmusic-mock://</c> URLs come from the
/// downloaded demo covers or the core's procedural renderer the same way. Two caches, both bounded by bytes: the
/// decoded images (<see cref="DecodedBudget"/>), so revisiting a page draws its art at once, and the downloaded files
/// (<see cref="EncodedBudget"/>, a few dozen KB each), so art scrolled away and evicted decodes again without the
/// network. A cover that doesn't come is asked for again, or in another size (<see cref="ArtworkFiles"/>), and announced
/// when it's there (<see cref="Arrived"/>). Use from the UI thread.
/// <para>XAML: <c>&lt;Image svc:Art.Source="{x:Bind Artwork}" svc:Art.Pixels="300"/&gt;</c>.</para>
/// </summary>
public sealed class ArtworkLoader
{
    /// <summary>Decoded pixels kept after their image leaves the screen (on screen, an image stays alive anyway).</summary>
    public const long DecodedBudget = 12L << 20;
    public const long EncodedBudget = 8L << 20;
    private const int MaxFileBytes = 4 << 20;

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        MaxConnectionsPerServer = 6,
    })
    { Timeout = TimeSpan.FromSeconds(20) };

    private readonly ByteLru<ImageSource> _decoded = new(DecodedBudget);
    private readonly ByteLru<byte[]> _files = new(EncodedBudget);
    private readonly Dictionary<string, Task<ImageSource?>> _pending = [];
    private readonly Dictionary<Uri, Task<byte[]?>> _downloads = [];
    private readonly ArtworkFiles _web;
    private readonly List<Func<Uri, bool>> _wants = [];
    private readonly Dictionary<Uri, IReadOnlyList<OpenMusic.Core.ArtworkImage>> _sizes = [];

    private ArtworkLoader()
    {
        _web = new ArtworkFiles(Fetch, Log.Info) { Wanted = url => Art.Wants(url) || _wants.Any(w => w(url)) };
        _web.Arrived += (url, file) =>
        {
            _files.Put(url.AbsoluteUri, file, file.Length);
            Art.Came(url);
            Arrived?.Invoke(url);
        };
    }

    /// <summary>A cover that couldn't be had at first is there now. Views that show it have it already.</summary>
    public event Action<Uri>? Arrived;

    /// <summary>Who else waits for covers than the views: asked before one is tried again.</summary>
    public void Want(Func<Uri, bool> isWanted) => _wants.Add(isWanted);

    /// <summary>The sizes a cover comes in, for when the one asked for can't be had. Most addresses say it themselves
    /// (<see cref="ArtworkSizes"/>); Spotify's don't.</summary>
    public void Know(OpenMusic.Core.Artwork? artwork)
    {
        if (artwork is not { Images: { Count: > 1 } images }) return;
        if (_sizes.Count >= 200) _sizes.Clear();
        foreach (var image in images) _sizes[image.Url] = images;
    }

    /// <summary>Asks again for what is missing on screen as soon as the network is back (or is another one).</summary>
    public void WatchNetwork(Microsoft.UI.Dispatching.DispatcherQueue dispatcher)
    {
        var last = Connection();
        try
        {
            NetworkInformation.NetworkStatusChanged += _ => dispatcher.TryEnqueue(() =>
            {
                var now = Connection();
                if (now == last) return;
                last = now;
                if (now is not null) NetworkIsBack();
            });
        }
        catch (Exception e)
        {
            Log.Info($"covers: can't watch the network ({e.GetType().Name})");
        }
    }

    internal void NetworkIsBack() => _web.NetworkIsBack();

    /// <summary>Which connection reaches the internet, and how far (a hotel's before and after its sign-in page); null: none does.</summary>
    private static string? Connection()
    {
        try
        {
            return NetworkInformation.GetInternetConnectionProfile() is { } profile
                && profile.GetNetworkConnectivityLevel() is var level and (NetworkConnectivityLevel.InternetAccess or NetworkConnectivityLevel.ConstrainedInternetAccess)
                    ? $"{profile.NetworkAdapter?.NetworkAdapterId} {level}" : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static ArtworkLoader Shared { get; } = new();

    /// <summary>Bytes of decoded art in the cache and how many images (Debug self-test <c>memory</c>).</summary>
    public (long Bytes, int Count, long FileBytes) Usage => (_decoded.Bytes, _decoded.Count, _files.Bytes);

    /// <summary>The picture of one of the listener's files (<see cref="OwnFiles.PictureOf"/>): a file, or an address on the web.</summary>
    public static Func<Uri, (string? File, Uri? Web)?>? Own { get; set; }

    /// <summary>Whether <paramref name="shown"/> gets its picture from <paramref name="web"/>: it is that address, or a file of
    /// the listener's with its match's cover. What came late (<see cref="Arrived"/>) is always the address on the web.</summary>
    public static bool IsFrom(Uri? shown, Uri web) =>
        shown == web || OpenMusic.Core.Library.OwnCover.IsOwn(shown) && Own?.Invoke(shown!)?.Web == web;

    /// <summary>One of the listener's files has another cover now: it is loaded again wherever it is on screen.</summary>
    /// <param name="song">The song's <see cref="OpenMusic.Core.Track.ProviderID"/>.</param>
    public void ForgetOwn(string song)
    {
        var url = OpenMusic.Core.Library.OwnCover.Address(song);
        _files.Remove(k => k == url.AbsoluteUri);
        _decoded.Remove(k => k.StartsWith(url + "#", StringComparison.Ordinal));
        Art.Reload(url);
    }

    private static string Key(Uri url, int pixels) => $"{url}#{pixels}";

    /// <summary>The image for <paramref name="url"/> at about <paramref name="pixels"/> physical pixels, from cache when it's there.</summary>
    public ImageSource? Cached(Uri url, int pixels) => _decoded.Get(Key(url, pixels));

#if DEBUG
    private static readonly bool NoArt = OpenMusic.Core.LaunchEnvironment.Get("OPENMUSIC_NO_ART") == "1";
#endif

    public Task<ImageSource?> LoadAsync(Uri url, int pixels)
    {
#if DEBUG
        if (NoArt) return Task.FromResult<ImageSource?>(null); // memory experiments: everything but the art
#endif
        var key = Key(url, pixels);
        if (_decoded.Get(key) is { } hit) return Task.FromResult<ImageSource?>(hit);
        if (_pending.TryGetValue(key, out var running)) return running;
        var task = Load(url, pixels, key);
        // A load that finished synchronously has already run its finally; registering it now would keep it in _pending.
        if (!task.IsCompleted) _pending[key] = task;
        return task;
    }

    private async Task<ImageSource?> Load(Uri url, int pixels, string key)
    {
        try
        {
            var size = Math.Clamp(pixels, 16, 1280);
            if (MockArtwork.IsMock(url))
            {
                var bgra = await RenderBgraAsync(url, size);
                var bitmap = SoftwareBitmap.CreateCopyFromBuffer(bgra.AsBuffer(), BitmapPixelFormat.Bgra8, size, size, BitmapAlphaMode.Premultiplied);
                // SoftwareBitmapSource reads the bitmap later, when it draws: it must stay alive (disposing it crashed XAML).
                var mock = new SoftwareBitmapSource();
                await mock.SetBitmapAsync(bitmap);
                _decoded.Put(key, mock, (long)size * size * 4);
                return mock;
            }
            if (await DownloadAsync(url) is not { } file) return null;
            // The file's size comes from its header, off the UI thread; XAML then decodes it, also off the UI thread,
            // straight to that size (short side at `size`), keeping one decoded copy.
            if (await Task.Run(() => MeasureAsync(file)) is not { } dims) return null;
            var (w, h) = Fit(dims.Width, dims.Height, size);
            var image = await DecodeAsync(file, w, h, isWide: dims.Width >= dims.Height);
            if (image is null) return null;
            _decoded.Put(key, image, (long)w * h * 4);
            return image;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            _pending.Remove(key);
        }
    }

    /// <summary>XAML refuses a good file now and then (the graphics card was just lost, memory is short): once more after a
    /// second, and after three.</summary>
    private static async Task<BitmapImage?> DecodeAsync(byte[] file, uint width, uint height, bool isWide)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                var image = new BitmapImage { DecodePixelType = DecodePixelType.Physical };
                if (isWide) image.DecodePixelHeight = (int)height;
                else image.DecodePixelWidth = (int)width;
                var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(file.AsBuffer());
                stream.Seek(0);
                await image.SetSourceAsync(stream);
                return image;
            }
            catch (Exception e)
            {
                if (tries == 0) Log.Info($"cover: couldn't be drawn ({e.GetType().Name} 0x{e.HResult:X8})");
                if (tries == 2) return null;
            }
            await Task.Delay(TimeSpan.FromSeconds(ArtworkPlan.Waits[tries]));
        }
    }

    /// <summary>The file at <paramref name="url"/>, from the cache of downloads or the network (one request per URL at a time).</summary>
    private Task<byte[]?> DownloadAsync(Uri url)
    {
        if (_files.Get(url.AbsoluteUri) is { } cached) return Task.FromResult<byte[]?>(cached);
        if (_downloads.TryGetValue(url, out var running)) return running;
        var task = OpenMusic.Core.Library.OwnCover.IsOwn(url) ? ReadOwn(url) : FromWeb(url);
        if (!task.IsCompleted) _downloads[url] = task;
        return task;

        async Task<byte[]?> ReadOwn(Uri u)
        {
            try
            {
                if (Own?.Invoke(u) is not { } picture) return null;
                var there = picture.File is { } file && await Task.Run(() => File.Exists(file) ? File.ReadAllBytes(file) : null) is { } bytes ? bytes
                    : picture.Web is { } web ? await DownloadAsync(web) : null;
                if (there is not null) _files.Put(u.AbsoluteUri, there, there.Length);
                return there;
            }
            catch (IOException)
            {
                return null;
            }
            finally
            {
                _downloads.Remove(u);
            }
        }

        async Task<byte[]?> FromWeb(Uri u)
        {
            try
            {
                var file = await _web.GetAsync(u, _sizes.GetValueOrDefault(u));
                if (file is not null) _files.Put(u.AbsoluteUri, file, file.Length);
                return file;
            }
            finally
            {
                _downloads.Remove(u);
            }
        }
    }

    /// <summary>Asks a server for one picture.</summary>
    private static async Task<ArtworkAnswer> Fetch(Uri url)
    {
        try
        {
            // One deadline for the headers and the body, and a body read that stops at the size limit (a chunked
            // response has no Content-Length to check first).
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode) return ArtworkAnswer.Status((int)response.StatusCode);
            if (response.Content.Headers.ContentLength > MaxFileBytes) return new(null, ArtworkFailure.Broken, "too large");
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(chunk, deadline.Token)) > 0)
            {
                if (buffer.Length + read > MaxFileBytes) return new(null, ArtworkFailure.Broken, "too large");
                buffer.Write(chunk, 0, read);
            }
            var raw = buffer.ToArray();
            return await Task.Run(async () =>
            {
                if (await MeasureAsync(raw) is null) return new ArtworkAnswer(null, ArtworkFailure.Broken, $"no picture, {raw.Length} bytes");
                // A cover cut from a video: without its black bars (once, here, for every view).
                var cut = await VideoBars.CropAsync(raw);
                return new ArtworkAnswer(ReferenceEquals(cut, raw) || await MeasureAsync(cut) is not null ? cut : raw);
            });
        }
        catch (Exception e)
        {
            return new(null, ArtworkFailure.Passing, e is HttpRequestException web ? web.HttpRequestError.ToString() : e is OperationCanceledException ? "timeout" : e.GetType().Name);
        }
    }

    /// <summary>The oriented pixel size of an image file, from its header (null when it isn't an image). Thread pool.</summary>
    private static async Task<(uint Width, uint Height)?> MeasureAsync(byte[] file)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(file.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            return (decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The decoded size of a <paramref name="width"/> × <paramref name="height"/> image whose short side should be
    /// <paramref name="size"/>: what a cover fill needs, and never more than the file has.</summary>
    public static (uint Width, uint Height) Fit(uint width, uint height, int size)
    {
        var scale = Math.Min(1.0, size / (double)Math.Max(1, Math.Min(width, height)));
        return ((uint)Math.Max(1, Math.Round(width * scale)), (uint)Math.Max(1, Math.Round(height * scale)));
    }

    /// <summary>Premultiplied BGRA pixels of a mock URL, mosaics and demo covers included (decoded off the UI thread).</summary>
    public static async Task<byte[]> RenderBgraAsync(Uri url, int size)
    {
        var (kind, seed) = MockArtwork.Parse(url);
        switch (kind)
        {
            case "demo" or "art" or "portrait" when MockArtwork.DemoFile(seed) is { } file:
                return await DecodeFileAsync(file, size) ?? await Task.Run(() => MockArtwork.RenderCover(seed, size));
            case "demo":
                return await Task.Run(() => MockArtwork.RenderCover(seed, size));
            case "mosaic":
                var keys = seed.Split('+').Take(4).ToArray();
                var half = size / 2;
                var tiles = await Task.WhenAll(keys.Select(async k =>
                    MockArtwork.DemoFile(k) is { } f && await DecodeFileAsync(f, half) is { } px ? px : await Task.Run(() => MockArtwork.RenderCover(k, half))));
                return await Task.Run(() => Compose(tiles, half, size));
            default:
                return await Task.Run(() => MockArtwork.Render(url, size));
        }
    }

    private static byte[] Compose(byte[][] tiles, int half, int size)
    {
        var output = new byte[size * size * 4];
        for (var t = 0; t < tiles.Length; t++)
        {
            int ox = t % 2 * half, oy = t / 2 * half;
            for (var y = 0; y < half; y++)
                System.Buffer.BlockCopy(tiles[t], y * half * 4, output, ((oy + y) * size + ox) * 4, half * 4);
        }
        return output;
    }

    /// <summary>Decodes a JPEG or PNG to square premultiplied BGRA (center crop), or null when it can't be read.</summary>
    public static async Task<byte[]?> DecodeFileAsync(string path, int size)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var scale = (double)size / Math.Min(decoder.PixelWidth, decoder.PixelHeight);
            var w = (uint)Math.Ceiling(decoder.PixelWidth * scale);
            var h = (uint)Math.Ceiling(decoder.PixelHeight * scale);
            var transform = new BitmapTransform
            {
                ScaledWidth = w, ScaledHeight = h, InterpolationMode = BitmapInterpolationMode.Fant,
                Bounds = new BitmapBounds { X = (w - (uint)size) / 2, Y = (h - (uint)size) / 2, Width = (uint)size, Height = (uint)size },
            };
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            return data.DetachPixelData();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Square premultiplied BGRA pixels of any artwork URL (mock or http), <paramref name="size"/> on a side,
    /// center-cropped and averaged down (Fant), for color sampling. Null when it can't be loaded.</summary>
    public async Task<byte[]?> PixelsAsync(Uri url, int size)
    {
        try
        {
            if (MockArtwork.IsMock(url))
            {
                // The mock renders at a size; average it down to the requested one so the sample matches a real cover's.
                var big = await RenderBgraAsync(url, 48);
                return await Task.Run(() => Downsample(big, 48, size));
            }
            if (await DownloadAsync(url) is not { } file) return null;
            return await Task.Run(async () =>
            {
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(file.AsBuffer());
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var scale = (double)size / Math.Min(decoder.PixelWidth, decoder.PixelHeight);
                var w = (uint)Math.Max(size, Math.Ceiling(decoder.PixelWidth * scale));
                var h = (uint)Math.Max(size, Math.Ceiling(decoder.PixelHeight * scale));
                var transform = new BitmapTransform
                {
                    ScaledWidth = w, ScaledHeight = h, InterpolationMode = BitmapInterpolationMode.Fant,
                    Bounds = new BitmapBounds { X = (w - (uint)size) / 2, Y = (h - (uint)size) / 2, Width = (uint)size, Height = (uint)size },
                };
                var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
                return data.DetachPixelData();
            });
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Box-averages a square BGRA image of <paramref name="from"/> pixels to <paramref name="to"/>.</summary>
    private static byte[] Downsample(byte[] bgra, int from, int to)
    {
        var output = new byte[to * to * 4];
        for (var ty = 0; ty < to; ty++)
            for (var tx = 0; tx < to; tx++)
            {
                int x0 = tx * from / to, x1 = Math.Max(x0 + 1, (tx + 1) * from / to);
                int y0 = ty * from / to, y1 = Math.Max(y0 + 1, (ty + 1) * from / to);
                long b = 0, g = 0, r = 0, a = 0, n = 0;
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++)
                    {
                        var i = (y * from + x) * 4;
                        b += bgra[i]; g += bgra[i + 1]; r += bgra[i + 2]; a += bgra[i + 3]; n++;
                    }
                var o = (ty * to + tx) * 4;
                output[o] = (byte)(b / n); output[o + 1] = (byte)(g / n); output[o + 2] = (byte)(r / n); output[o + 3] = (byte)(a / n);
            }
        return output;
    }

    /// <summary>A PNG stream of the artwork, for the Windows media flyout (SMTC) thumbnail.</summary>
    public static async Task<RandomAccessStreamReference?> ThumbnailAsync(Uri? url)
    {
        if (url is null) return null;
        if (!MockArtwork.IsMock(url))
        {
            // Not by its address: Windows would ask for it once, by itself, and show nothing if that failed.
            if (await Shared.DownloadAsync(url) is not { } bytes) return null;
            var picture = new InMemoryRandomAccessStream();
            await picture.WriteAsync(bytes.AsBuffer());
            picture.Seek(0);
            return RandomAccessStreamReference.CreateFromStream(picture);
        }
        var (kind, seed) = MockArtwork.Parse(url);
        if (kind is "demo" or "art" or "portrait" && MockArtwork.DemoFile(seed) is { } file)
            return RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(file));
        const int size = 300;
        var pixels = await RenderBgraAsync(url, size);
        var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, size, size, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        return RandomAccessStreamReference.CreateFromStream(stream);
    }
}

/// <summary>A least-recently-used cache whose limit is a byte budget (the newest entry always stays). UI thread only.</summary>
public sealed class ByteLru<T>(long budget) where T : class
{
    private readonly Dictionary<string, LinkedListNode<(string Key, T Value, long Bytes)>> _map = [];
    private readonly LinkedList<(string Key, T Value, long Bytes)> _order = [];

    public long Bytes { get; private set; }
    public int Count => _map.Count;

    public T? Get(string key)
    {
        if (!_map.TryGetValue(key, out var node)) return null;
        _order.Remove(node);
        _order.AddFirst(node);
        return node.Value.Value;
    }

    public void Remove(Func<string, bool> matches)
    {
        foreach (var node in _map.Where(m => matches(m.Key)).Select(m => m.Value).ToList())
        {
            _order.Remove(node);
            _map.Remove(node.Value.Key);
            Bytes -= node.Value.Bytes;
        }
    }

    public void Put(string key, T value, long bytes)
    {
        if (_map.Remove(key, out var old))
        {
            _order.Remove(old);
            Bytes -= old.Value.Bytes;
        }
        _map[key] = _order.AddFirst((key, value, bytes));
        Bytes += bytes;
        while (Bytes > budget && _order.Count > 1)
        {
            var last = _order.Last!;
            _order.RemoveLast();
            _map.Remove(last.Value.Key);
            Bytes -= last.Value.Bytes;
        }
    }
}

/// <summary>
/// Artwork for a song that came without any (a song another device handed over sends only its title, artists and id):
/// the provider's own listing of it, asked once per song. Use from the UI thread.
/// </summary>
public static class TrackArtwork
{
    private const int Limit = 64;
    private static readonly Dictionary<string, Task<OpenMusic.Core.Artwork?>> Known = [];
    private static readonly Queue<string> Order = new();

    /// <summary>The track's artwork, or its listing's when it has none (null when neither is known).</summary>
    public static Task<OpenMusic.Core.Artwork?> FindAsync(OpenMusic.Core.Track track)
    {
        if (track.Artwork is { } own) return Task.FromResult<OpenMusic.Core.Artwork?>(own);
        if (App.Services.Player.Provider(track.Provider) is not { } provider || provider is OpenMusic.Core.Mock.MockProvider) return Task.FromResult<OpenMusic.Core.Artwork?>(null);
        var key = $"{track.Provider}:{track.ProviderID}";
        if (Known.TryGetValue(key, out var known)) return known;
        var task = Lookup(provider, track);
        Known[key] = task;
        Order.Enqueue(key);
        while (Order.Count > Limit) Known.Remove(Order.Dequeue());
        return task;
    }

    private static async Task<OpenMusic.Core.Artwork?> Lookup(OpenMusic.Core.IMusicProvider provider, OpenMusic.Core.Track track)
    {
        try
        {
            return (await provider.LinkedTrackAsync(track)).Artwork;
        }
        catch (Exception)
        {
            // Offline or not found: the placeholder stays, and the song is looked up again when it plays the next time.
            Known.Remove($"{track.Provider}:{track.ProviderID}");
            return null;
        }
    }
}

/// <summary>Attached properties that load artwork into an <see cref="Image"/> or an <see cref="ImageBrush"/>.</summary>
public static class Art
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(Uri), typeof(Art), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty PixelsProperty = DependencyProperty.RegisterAttached(
        "Pixels", typeof(int), typeof(Art), new PropertyMetadata(300, OnChanged));

    public static Uri? GetSource(DependencyObject d) => (Uri?)d.GetValue(SourceProperty);
    public static void SetSource(DependencyObject d, Uri? value) => d.SetValue(SourceProperty, value);
    public static int GetPixels(DependencyObject d) => (int)d.GetValue(PixelsProperty);
    public static void SetPixels(DependencyObject d, int value) => d.SetValue(PixelsProperty, value);

    /// <summary>The scale <see cref="Pixels"/> is multiplied by for a brush, which has no XamlRoot of its own
    /// (<see cref="Controls.ArtworkView"/> sets it from its own). Images use their XamlRoot's.</summary>
    public static readonly DependencyProperty ScaleProperty = DependencyProperty.RegisterAttached(
        "Scale", typeof(double), typeof(Art), new PropertyMetadata(0.0, OnChanged));

    public static double GetScale(DependencyObject d) => (double)d.GetValue(ScaleProperty);
    public static void SetScale(DependencyObject d, double value) => d.SetValue(ScaleProperty, value);

    private static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(Uri), typeof(Art), new PropertyMetadata(null));

    private static bool _batching;

    /// <summary>Sets the three at once: one load, at the final size.</summary>
    public static void Set(DependencyObject d, Uri? url, int pixels, double scale)
    {
        _batching = true;
        try
        {
            SetScale(d, scale);
            SetPixels(d, pixels);
            SetSource(d, url);
        }
        finally
        {
            _batching = false;
        }
        Refresh(d);
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (!_batching) Refresh(d);
    }

    /// <summary>The physical size <paramref name="d"/> asks for.</summary>
    public static int RequestedPixels(DependencyObject d) =>
        Bucket(GetPixels(d) * (GetScale(d) is > 0 and var s ? s : (d as UIElement)?.XamlRoot?.RasterizationScale ?? 1.0));

    /// <summary>What shows a cover of one of the listener's files: those can change while they are on screen.</summary>
    private static readonly List<WeakReference<DependencyObject>> Own = [];

    internal static void Reload(Uri url)
    {
        Own.RemoveAll(w => !w.TryGetTarget(out var d) || !OpenMusic.Core.Library.OwnCover.IsOwn(GetSource(d)));
        foreach (var shown in Own.ToList())
            if (shown.TryGetTarget(out var d) && GetSource(d) == url) Refresh(d);
    }

    private static void Watch(DependencyObject d)
    {
        foreach (var known in Own)
            if (known.TryGetTarget(out var other) && other.Equals(d)) return;
        if (Own.Count > 200) Own.RemoveAll(w => !w.TryGetTarget(out var other) || !OpenMusic.Core.Library.OwnCover.IsOwn(GetSource(other)));
        Own.Add(new WeakReference<DependencyObject>(d));
    }

    /// <summary>What shows the placeholder although it has an address: its cover couldn't be had.</summary>
    private static readonly List<WeakReference<DependencyObject>> Waiting = [];

    /// <summary>Its cover isn't there: it is on its way or couldn't be had.</summary>
    internal static bool IsMissing(DependencyObject d) => GetSource(d) is { } url && !Equals(d.GetValue(ShownProperty), url);

    /// <summary>Whether something on screen waits for the cover at <paramref name="url"/>.</summary>
    internal static bool Wants(Uri url) => For(url).Any(d => d is not FrameworkElement { IsLoaded: false });

    internal static void Came(Uri url)
    {
        foreach (var d in For(url)) Refresh(d, isLate: true);
    }

    private static List<DependencyObject> For(Uri url)
    {
        Waiting.RemoveAll(w => !w.TryGetTarget(out var d) || !IsMissing(d));
        var found = new List<DependencyObject>();
        foreach (var waiting in Waiting)
            if (waiting.TryGetTarget(out var d) && ArtworkLoader.IsFrom(GetSource(d), url)) found.Add(d);
        return found;
    }

    private static void WaitFor(DependencyObject d)
    {
        foreach (var known in Waiting)
            if (known.TryGetTarget(out var other) && other.Equals(d)) return;
        if (Waiting.Count > 200) Waiting.RemoveAll(w => !w.TryGetTarget(out var other) || !IsMissing(other));
        Waiting.Add(new WeakReference<DependencyObject>(d));
    }

    private static async void Refresh(DependencyObject d, bool isLate = false)
    {
        var url = GetSource(d);
        if (OpenMusic.Core.Library.OwnCover.IsOwn(url)) Watch(d);
        if (url is null)
        {
            d.SetValue(ShownProperty, null);
            Apply(d, null);
            return;
        }
        var pixels = RequestedPixels(d);
        // Cached art goes in synchronously: no flash of the placeholder when a page or row comes back.
        if (ArtworkLoader.Shared.Cached(url, pixels) is { } hit)
        {
            d.SetValue(ShownProperty, url);
            Apply(d, hit);
            return;
        }
        // The same art at another size keeps showing until the new size is ready.
        if (IsMissing(d))
        {
            d.SetValue(ShownProperty, null);
            Apply(d, null);
        }
        var asked = Environment.TickCount64;
        var source = await ArtworkLoader.Shared.LoadAsync(url, pixels);
        if (GetSource(d) != url) return;
        if (source is null)
        {
            if (IsMissing(d)) WaitFor(d);
            return;
        }
        // Another size is wanted by now: until that one is there, this one is better than none.
        var isFirst = IsMissing(d);
        if (!isFirst && RequestedPixels(d) != pixels) return;
        d.SetValue(ShownProperty, url);
        Apply(d, source);
        // From the disk or the memory it is there at once; what one waited for comes up softly.
        if (isFirst && (isLate || Environment.TickCount64 - asked > 100)) FadeIn(d);
    }

    private static readonly DependencyProperty FadeProperty = DependencyProperty.RegisterAttached(
        "Fade", typeof(Storyboard), typeof(Art), new PropertyMetadata(null));

    private static void FadeIn(DependencyObject d)
    {
        if (!Controls.Motion.Enabled) return;
        // A brush's opacity isn't animated by the compositor; for a fifth of a second that's fine.
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(200), EnableDependentAnimation = d is Brush };
        Storyboard.SetTarget(fade, d);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard { FillBehavior = FillBehavior.Stop, Children = { fade } };
        d.SetValue(FadeProperty, story);
        story.Begin();
    }

    /// <summary>Physical pixels rounded up to a few sizes, so rows and cards of nearly the same size share cache entries.</summary>
    public static int Bucket(double physical)
    {
        var px = (int)Math.Ceiling(physical);
        var step = px <= 256 ? 32 : px <= 512 ? 64 : 128;
        return Math.Clamp((px + step - 1) / step * step, 32, 1280);
    }

    private static void Apply(DependencyObject d, ImageSource? source)
    {
        // Two asked for the same: the second doesn't cut the first one's fade short.
        if (source is not null && source.Equals((d as Image)?.Source ?? (d as ImageBrush)?.ImageSource)) return;
        if (d.GetValue(FadeProperty) is Storyboard fade)
        {
            fade.Stop();
            d.SetValue(FadeProperty, null);
        }
        switch (d)
        {
            case Image image: image.Source = source; break;
            case ImageBrush brush: brush.ImageSource = source; break;
        }
    }
}
