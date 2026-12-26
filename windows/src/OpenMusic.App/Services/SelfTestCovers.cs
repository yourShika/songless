#if DEBUG
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>The self-test's covers that don't come at once, from a small server in the app itself (127.0.0.1):
/// <c>cover play &lt;kind&gt;</c> plays a song whose cover is <c>good</c>, <c>missing</c> (its large size is a 404), <c>none</c>
/// (every size is), <c>page</c> (its large size is a web page), <c>flaky&lt;n&gt;</c> (the first n requests of each address fail)
/// or <c>down</c> (dropped until <c>cover up</c>); <c>cover back</c> tells the network is there again, <c>cover state</c> writes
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

    private static async Task PlayAsync(string kind)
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
        // An address of its own each time: nothing is cached or remembered from the one before.
        Uri At(int size) => new($"http://127.0.0.1:{port}/{kind}/{_songs}/{size}.png");
        _songs++;
        var player = App.Services.Player;
        var song = player.Current ?? throw new InvalidOperationException("play a song first");
        player.Play([song with { ProviderID = $"cover-{kind}-{_songs}", Artwork = new Artwork([new(At(320), 320, 180), new(At(480), 480, 360), new(At(640), 640, 480)]) }]);
    }

    private static void State(string label)
    {
        var shell = ShellPage.Current;
        var large = FindAll<Grid>(shell).FirstOrDefault(g => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(g) == "NowPlayingCover") is { } host
            && host.Children.LastOrDefault() is Border { Child: Border { Background: ImageBrush brush } } ? brush.ImageSource is not null ? "there" : "EMPTY" : "none";
        var small = FindAll<Controls.ArtworkView>(shell).Where(a => a.Source is { Host: "127.0.0.1" }).Select(a => a.Children.OfType<Image>().First().Source is not null ? "there" : "EMPTY").ToList();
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
                    var status = kind switch
                    {
                        "none" => 404,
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
