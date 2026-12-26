using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using SkiaSharp;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.PlayerViews;

/// <summary>Covers that don't come at once, from a small server in this process (127.0.0.1): one that says 404 for a size,
/// fails first, or drops every connection until it's told not to.</summary>
internal static class CoverChecks
{
    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Action<double> pump) =>
    [
        ("covers-missing-size", () => MissingSize(pump)),
        ("covers-retry", () => Retry(pump)),
        ("covers-network-back", () => NetworkBack(pump)),
        ("covers-network-during", () => NetworkDuring(pump)),
        ("covers-kept-page", () => KeptPage(pump)),
        ("covers-other-song", () => OtherSong(pump)),
        ("covers-near", () => Near(pump)),
        ("covers-busy", () => Busy(pump)),
        ("covers-cards", () => Cards(pump)),
        ("covers-download", () => Download(pump)),
        ("covers-playing", () => Playing(model, pump)),
    ];

    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly byte[] _picture;
        private readonly string? _cacheBefore = ArtworkLoader.Shared.CacheDirectory;
        private readonly string _cache = Path.Combine(Path.GetTempPath(), "songless-cover-check-" + Guid.NewGuid().ToString("N"));
        /// <summary>What a size answers on its n-th request: a status, or 0 for a dropped connection.</summary>
        public Func<int, int, int> Says { get; set; } = (_, _) => 200;
        public Dictionary<int, int> Asked { get; } = [];
        public Artwork Artwork { get; }

        public Server()
        {
            using var drawn = SKImage.FromPixelCopy(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul), MockArtwork.RenderCover("cover-check", 64));
            using var data = drawn.Encode(SKEncodedImageFormat.Png, 100);
            _picture = data.ToArray();
            ArtworkLoader.Shared.CacheDirectory = _cache;
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            var id = Guid.NewGuid().ToString("N");
            Artwork = new Artwork([.. new[] { 320, 480, 640 }.Select(w => new ArtworkImage(new Uri($"http://127.0.0.1:{port}/{id}/{w}"), w, w))]);
            _ = Task.Run(Serve);
        }

        public int Count(int size) { lock (Asked) return Asked.GetValueOrDefault(size); }

        private async Task Serve()
        {
            while (true)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(); }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { return; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    try
                    {
                        using var reader = new StreamReader(client.GetStream(), Encoding.ASCII, leaveOpen: true);
                        var size = int.Parse((await reader.ReadLineAsync())!.Split(' ')[1].Split('/')[^1], System.Globalization.CultureInfo.InvariantCulture);
                        while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                        int turn;
                        lock (Asked) turn = Asked[size] = Asked.GetValueOrDefault(size) + 1;
                        var status = Says(size, turn);
                        if (status == 0) return;
                        var body = status == 200 ? _picture : [];
                        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
                        await client.GetStream().WriteAsync(body);
                    }
                    catch (Exception e) when (e is IOException or SocketException) { }
                });
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            ArtworkLoader.Shared.CacheDirectory = _cacheBefore;
            try { Directory.Delete(_cache, true); } catch (IOException) { }
        }
    }

    private static (Window Window, ArtworkView View) Show(Artwork artwork)
    {
        var view = new ArtworkView(artwork) { Width = 600, Height = 600 };
        var window = new Window { Width = 700, Height = 700, Content = view };
        window.Show();
        return (window, view);
    }

    private static bool Until(Action<double> pump, double seconds, Func<bool> done)
    {
        for (var at = 0.0; at < seconds && !done(); at += 0.1) pump(0.1);
        return done();
    }

    private static string? MissingSize(Action<double> pump)
    {
        using var server = new Server { Says = (size, _) => size == 640 ? 404 : 200 };
        var (window, view) = Show(server.Artwork);
        var came = Until(pump, 3, () => view.Shown is not null);
        window.Close();
        if (!came) return "a cover whose large size doesn't exist stays empty";
        (window, view) = Show(server.Artwork);
        Until(pump, 3, () => view.Shown is not null);
        window.Close();
        return server.Count(640) != 1 ? $"the size that doesn't exist was asked for {server.Count(640)} times" : null;
    }

    private static string? Retry(Action<double> pump)
    {
        using var server = new Server { Says = (_, turn) => turn <= 2 ? 503 : 200 };
        var (window, view) = Show(server.Artwork);
        var (second, other) = Show(server.Artwork);
        pump(0.5);
        if (view.Shown is not null) return "the server's error was a picture";
        var came = Until(pump, 8, () => view.Shown is not null && other.Shown is not null);
        window.Close();
        second.Close();
        return !came ? "a cover that failed twice stays empty" : server.Count(640) != 3 ? $"two views asked {server.Count(640)} times instead of 3" : null;
    }

    private static string? NetworkBack(Action<double> pump)
    {
        var isUp = false;
        using var server = new Server { Says = (_, _) => isUp ? 200 : 503 };
        var (window, view) = Show(server.Artwork);
        pump(5.5); // asked at 0, 1 and 4; the next one would be at 14
        isUp = true;
        ArtworkLoader.Shared.NetworkIsBack();
        var came = Until(pump, 2, () => view.Shown is not null);
        window.Close();
        return came ? null : "the network came back and the cover didn't";
    }

    /// <summary>The phone changes networks while a view's first request is under way, and that request fails.</summary>
    private static string? NetworkDuring(Action<double> pump)
    {
        foreach (var bad in new[] { 1, 2 })
        {
            using var server = new Server
            {
                Says = (_, turn) =>
                {
                    if (turn == 1) Thread.Sleep(600);
                    return turn <= bad ? 503 : 200; // a dropped one HttpClient repeats by itself
                },
            };
            var (window, view) = Show(server.Artwork);
            pump(0.3);
            ArtworkLoader.Shared.NetworkIsBack();
            var came = Until(pump, 5, () => view.Shown is not null);
            window.Close();
            if (!came) return $"the network came back during the request and the cover never did (asked {server.Count(640)} times)";
        }
        return null;
    }

    /// <summary>Earlier versions kept a server's web page as if it were the cover.</summary>
    private static string? KeptPage(Action<double> pump)
    {
        using var server = new Server();
        Directory.CreateDirectory(ArtworkLoader.Shared.CacheDirectory!);
        var kept = ArtworkLoader.Shared.FileOf(server.Artwork.Images[2].Url)!;
        File.WriteAllText(kept, "<html>sign in</html>");
        var (window, view) = Show(server.Artwork);
        var came = Until(pump, 3, () => view.Shown is not null);
        window.Close();
        return !came ? "a web page in the cache keeps the cover away" : new FileInfo(kept).Length < 100 ? "the web page is still in the cache" : null;
    }

    private static string? OtherSong(Action<double> pump)
    {
        using var server = new Server();
        var (window, view) = Show(server.Artwork);
        if (!Until(pump, 3, () => view.Shown is not null)) return "a good cover didn't come";
        using var gone = new Server { Says = (_, _) => 404 };
        view.Artwork = gone.Artwork;
        pump(1);
        var stays = view.Shown is not null;
        window.Close();
        return stays ? "a song without a picture shows the last one's" : gone.Asked.Values.Any(n => n != 1) ? "a 404 was asked for again" : null;
    }

    /// <summary>The small size is on the phone, the large one fails: the small one shows, and gives way once the large one is there.</summary>
    private static string? Near(Action<double> pump)
    {
        using var server = new Server { Says = (size, turn) => size == 640 && turn <= 2 ? 503 : 200 };
        var small = ArtworkLoader.Shared.LoadAsync(server.Artwork.Images[0].Url, 64);
        Until(pump, 3, () => small.IsCompleted);
        var (window, view) = Show(server.Artwork);
        pump(0.6);
        var near = view.Shown is not null;
        var waits = ArtworkView.Waiting.ContainsKey(view);
        var came = Until(pump, 8, () => !ArtworkView.Waiting.ContainsKey(view));
        var right = view.Shown is not null && server.Count(640) == 3;
        pump(2);
        window.Close();
        return !near ? "the size the phone has isn't shown" : !waits ? "the view is content with it" : !came || !right ? "the right size didn't follow" : server.Count(640) != 3 ? "it is asked for on and on" : null;
    }

    /// <summary>The app is so busy that the first new try is due before the view hears that its cover didn't come.</summary>
    private static string? Busy(Action<double> pump)
    {
        using var server = new Server
        {
            Says = (_, turn) =>
            {
                if (turn == 1) Thread.Sleep(300);
                return turn == 1 ? 503 : 200;
            },
        };
        var (window, view) = Show(server.Artwork);
        Until(pump, 2, () => server.Count(640) == 1);
        Thread.Sleep(2000);
        var came = Until(pump, 3, () => view.Shown is not null);
        window.Close();
        return came ? null : $"a cover whose first new try fell into a busy moment never came (asked {server.Count(640)} times)";
    }

    /// <summary>The cards to share draw their cover themselves.</summary>
    private static string? Cards(Action<double> pump)
    {
        foreach (var card in new Func<Track, Control>[] { t => new NowPlayingCardSheet(t), t => new LyricsCardSheet(t, new Lyrics([new LyricLine(0, "One line")]), Avalonia.Media.Colors.White) })
        {
            using var server = new Server { Says = (_, turn) => turn <= 2 ? 503 : 200 };
            var sheet = card(new Track { ProviderID = "cover-card", Provider = ProviderId.YouTubeMusic, Title = "Cover Card", Duration = 200, Artwork = server.Artwork });
            var window = new Window { Width = 412, Height = 915, Content = sheet };
            window.Show();
            bool Drawn() => sheet.GetVisualDescendants().OfType<Image>().Any(i => i.Source is not null);
            pump(0.5);
            var early = Drawn();
            var came = Until(pump, 8, Drawn);
            window.Close();
            if (early) return "the server's error was a picture";
            if (!came) return $"{sheet.GetType().Name} stays without its cover";
            if (ArtworkView.Waiting.ContainsKey(sheet)) return $"{sheet.GetType().Name} still waits after it closed";
        }
        return null;
    }

    /// <summary>What a download keeps for good isn't the thumbnail that happens to be on the phone, but may be the next best size
    /// when the large one doesn't exist.</summary>
    private static string? Download(Action<double> pump)
    {
        using var server = new Server { Says = (size, _) => size == 320 ? 200 : 503 };
        var small = ArtworkLoader.Shared.LoadAsync(server.Artwork.Images[0].Url, 64);
        Until(pump, 3, () => small.IsCompleted);
        var file = ArtworkLoader.Shared.FileAsync(server.Artwork.Images[2].Url, server.Artwork);
        if (!Until(pump, 3, () => file.IsCompleted)) return "the cover to keep is waited for";
        if (file.Result is not null) return "a small size is kept as the download's cover";
        using var without = new Server { Says = (size, _) => size == 640 ? 404 : 200 };
        var next = ArtworkLoader.Shared.FileAsync(without.Artwork.Images[2].Url, without.Artwork);
        Until(pump, 3, () => next.IsCompleted);
        return next is { IsCompleted: true, Result: not null } && without.Count(480) == 1 ? null : "a cover without its large size isn't kept";
    }

    /// <summary>No view shows the playing song's cover: it comes all the same, and its colors with it.</summary>
    private static string? Playing(AppModel model, Action<double> pump)
    {
        using var server = new Server { Says = (_, turn) => turn <= 1 ? 503 : 200 };
        var before = model.Player.Current;
        model.Player.Play([new Track { ProviderID = "cover-check", Provider = ProviderId.YouTubeMusic, Title = "Cover Check", Duration = 200, Artwork = server.Artwork }]);
        var came = Until(pump, 6, () => ArtworkPalette.Cached(server.Artwork) is not null);
        if (before is not null) model.Player.Play([before]);
        else model.Player.Pause();
        pump(0.5);
        return came ? null : "the playing song's colors never came";
    }
}
