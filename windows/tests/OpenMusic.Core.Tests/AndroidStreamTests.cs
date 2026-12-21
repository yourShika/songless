using System.Net;
using System.Net.Sockets;
using System.Text;
using Songless.Droid.Playback;

namespace OpenMusic.Core.Tests;

/// <summary>Android's own HttpRangeStream (android/src/Songless.Android/Playback) against a loopback server that first
/// points to a server nobody answers for, and then serves the file itself: the way YouTube's file servers behave when a
/// group of the second ones is out of reach (StreamServers). Windows has had this since 1.174.02.</summary>
public class AndroidStreamTests
{
    /// <summary>A file of 100 bytes behind <paramref name="redirects"/> pointers to a dead port; or a refusal.</summary>
    private static async Task<(string Result, int Asked)> OpenAsync(int redirects, int refuse = 0)
    {
        var dead = new TcpListener(IPAddress.Loopback, 0);
        dead.Start();
        var deadPort = ((IPEndPoint)dead.LocalEndpoint).Port;
        dead.Stop();
        var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var asked = 0;
        using var stop = new CancellationTokenSource();
        var serving = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(stop.Token);
                using var s = client.GetStream();
                await s.ReadAsync(new byte[4096], stop.Token);
                var n = Interlocked.Increment(ref asked);
                var head = refuse != 0 ? $"HTTP/1.1 {refuse} Refused\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                    : n <= redirects ? $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{deadPort}/videoplayback\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                    : "HTTP/1.1 206 Partial Content\r\nContent-Type: audio/mp4\r\nContent-Range: bytes 0-99/100\r\nContent-Length: 100\r\nConnection: close\r\n\r\n";
                await s.WriteAsync(Encoding.ASCII.GetBytes(head), stop.Token);
                if (refuse == 0 && n > redirects) await s.WriteAsync(new byte[100], stop.Token);
                await s.FlushAsync(stop.Token);
            }
        });
        string result;
        try
        {
            using var stream = await HttpRangeStream.OpenAsync(new Uri($"http://127.0.0.1:{port}/videoplayback"), new Dictionary<string, string>(), CancellationToken.None);
            result = "read " + await stream.ReadAsync(new byte[100]);
        }
        catch (HttpRequestException e) when (e.StatusCode is { } status)
        {
            result = "refused " + (int)status;
        }
        catch (Exception e)
        {
            result = e.GetType().Name;
        }
        stop.Cancel();
        server.Stop();
        try { await serving; } catch (Exception) { }
        return (result, asked);
    }

    [Fact]
    public async Task AFileThatIsThereOpensAtOnce()
    {
        var (result, asked) = await OpenAsync(redirects: 0);
        Assert.Equal("read 100", result);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task ASecondServerOutOfReachMeansAskingAgain()
    {
        // Before: one try, then a network error, and the song didn't play.
        var (result, asked) = await OpenAsync(redirects: 2);
        Assert.Equal("read 100", result);
        Assert.Equal(3, asked);
    }

    [Fact]
    public async Task ARefusalIsNotAskedAgain()
    {
        // A link that expired is the engine's to replace (ExoEngine asks for a new one), not this reader's to repeat.
        var (result, asked) = await OpenAsync(redirects: 0, refuse: 403);
        Assert.Equal("refused 403", result);
        Assert.Equal(1, asked);
    }
}
