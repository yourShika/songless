#if DEBUG
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>The self-test's covers that don't come at once, from a small server in the app itself (127.0.0.1):
/// <c>cover play &lt;kind&gt;</c> plays a song whose cover is <c>good</c>, <c>missing</c> (its large size is a 404), <c>none</c>
/// (every size is), <c>page</c> (its large size is a web page), <c>flaky&lt;n&gt;</c> (the first n requests of each address fail),
/// <c>hang</c> (the first request fails after a second and a half)
/// or <c>down</c> (dropped until <c>cover up</c>); <c>cover own &lt;kind&gt;</c> plays it as one of the listener's files whose cover is its
/// match's, <c>cover view &lt;kind&gt;</c> only shows such a cover small, as a list does; <c>cover back</c> tells the network is there again, <c>cover state</c> writes
/// what shows and what was asked for, <c>cover gc</c> collects.</summary>
internal static class SelfTestCovers
{
    private static TcpListener? _server;
    private static byte[] _picture = [];
    private static bool _isUp;
    private static int _songs;
    private static readonly Dictionary<string, int> Asked = [];

    public static async Task<bool> Run(string command, string arg)
    {
        if (command != "cover") return false;
        var (what, rest) = arg.Split(' ', 2) is { Length: 2 } two ? (two[0], two[1]) : (arg, "");
        switch (what)
        {
            case "play": await PlayAsync(rest); break;
            case "own": await PlayAsync(rest, isOwn: true); break;
            case "view": await ViewAsync(rest); break;
            case "up": _isUp = true; break;
            case "back": ArtworkLoader.Shared.NetworkIsBack(); break;
            case "gc":
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                break;
            case "state": State(rest); break;
            default: Log.Error($"selftest: cover {what}?"); break;
        }
        return true;
    }

    /// <summary>A cover's three sizes, at an address of its own each time: nothing is cached or remembered from the one before.</summary>
    private static async Task<List<ArtworkImage>> SizesAsync(string kind)
    {
        if (_server is null)
        {
            _picture = await PngAsync();
            _server = new TcpListener(IPAddress.Loopback, 0);
            _server.Start();
            _ = Task.Run(ServeAsync);
        }
        lock (Asked) Asked.Clear();
        _isUp = false;
        var port = ((IPEndPoint)_server.LocalEndpoint).Port;
        var id = ++_songs;
        Uri At(int size) => new($"http://127.0.0.1:{port}/{kind}/{id}/{size}.png");
        return [new(At(320), 320, 180), new(At(480), 480, 360), new(At(640), 640, 480)];
    }

    private static async Task PlayAsync(string kind, bool isOwn = false)
    {
        var artwork = new Artwork(await SizesAsync(kind));
        var player = App.Services.Player;
        var song = (player.Current ?? throw new InvalidOperationException("play a song first")) with { ProviderID = $"cover-{kind}-{_songs}" };
        if (isOwn)
        {
            // As a song of another device's files comes into sight: its picture is known from then on.
            artwork = OwnCover.Of(song.ProviderID, artwork.Images);
            _ = App.Services.Own.MarkOf(song with { Provider = ProviderId.Local, Artwork = artwork });
        }
        player.Play([song with { Artwork = artwork }]);
    }

    private static Controls.ArtworkView? _view;

    private static async Task ViewAsync(string kind)
    {
        var sizes = await SizesAsync(kind);
        var root = FindAll<Grid>(ShellPage.Current).First();
        if (_view is not null) root.Children.Remove(_view);
        root.Children.Add(_view = new Controls.ArtworkView { Width = 60, Height = 60, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Source = sizes[2].Url });
    }

    private static void State(string label)
    {
        var shell = ShellPage.Current;
        var large = FindAll<Grid>(shell).FirstOrDefault(g => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(g) == "NowPlayingCover") is { } host
            && host.Children.LastOrDefault() is Border { Child: Border { Background: ImageBrush brush } } ? brush.ImageSource is not null ? "there" : "EMPTY" : "none";
        var small = FindAll<Controls.ArtworkView>(shell).Where(a => a.Source is { Host: "127.0.0.1" } || OwnCover.SongOf(a.Source)?.StartsWith("cover-", StringComparison.Ordinal) == true).Select(a => a.Children.OfType<Image>().First().Source is not null ? "there" : "EMPTY").ToList();
        var palette = App.Services.PlayerViewModel.Palette;
        string asked;
        lock (Asked) asked = string.Join(", ", Asked.Select(a => $"{a.Key} x{a.Value}"));
        Log.Info($"selftest: cover {label}: large {large}, small {(small.Count == 0 ? "none" : string.Join("/", small))}, colors {(ReferenceEquals(palette, ArtworkPalette.Neutral) ? "NEUTRAL" : "there")}, asked {asked}");
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : class
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var below in FindAll<T>(child)) yield return below;
        }
    }

    private static async Task<byte[]> PngAsync()
    {
        const int size = 640;
        var pixels = await Task.Run(() => MockArtwork.RenderCover("cover-test", size));
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, size, size, 96, 96, pixels);
        await encoder.FlushAsync();
        var data = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(data.AsBuffer(), (uint)data.Length, InputStreamOptions.None);
        return data;
    }

    private static async Task ServeAsync()
    {
        while (true)
        {
            var client = await _server!.AcceptTcpClientAsync();
            _ = Task.Run(async () =>
            {
                using (client)
                try
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var path = (await reader.ReadLineAsync() ?? "").Split(' ') is { Length: >= 2 } line ? line[1] : "";
                    while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                    var parts = path.Trim('/').Split('/');
                    var (kind, size) = (parts[0], parts[^1]);
                    int turn;
                    lock (Asked) turn = Asked[size] = Asked.GetValueOrDefault(size) + 1;
                    if (kind == "down" && !_isUp) return; // the connection just ends
                    if (kind == "hang" && turn == 1) await Task.Delay(1500);
                    var status = kind switch
                    {
                        "none" => 404,
                        "hang" when turn == 1 => 503,
                        "missing" when size == "640.png" => 404,
                        _ when kind.StartsWith("flaky", StringComparison.Ordinal) && turn <= int.Parse(kind[5..], System.Globalization.CultureInfo.InvariantCulture) => 503,
                        _ => 200,
                    };
                    var body = status != 200 || kind == "page" && size == "640.png" ? Encoding.ASCII.GetBytes("<html>no picture</html>") : _picture;
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
                    await stream.WriteAsync(body);
                }
                catch (Exception e) when (e is IOException or SocketException)
                {
                }
            });
        }
    }
}
#endif
