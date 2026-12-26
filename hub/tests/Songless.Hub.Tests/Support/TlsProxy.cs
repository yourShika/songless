using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Songless.Hub.Client;

namespace Songless.Hub.Tests.Support;

/// <summary>What stands in front of the internet port in real life (Caddy): ends TLS on loopback, says so in a header, and
/// passes everything else on as it is.</summary>
internal sealed class TlsProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 _certificate = FakeHub.NewCertificate();
    private readonly CancellationTokenSource _stop = new();

    public TlsProxy()
    {
        _listener.Start();
        _ = AcceptAsync();
    }

    /// <summary>The hub's internet port; asked for with every connection.</summary>
    public Func<int> Target { get; set; } = () => 0;
    public Uri Url => new($"https://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");
    /// <summary>Stands in for the system's check, which trusts no certificate a test can make.</summary>
    public RemoteCertificateValidationCallback Trusted => (_, certificate, _, _) => certificate is not null && HubPairing.Pin(certificate) == HubPairing.Pin(_certificate);

    private async Task AcceptAsync()
    {
        try
        {
            while (true) _ = PassAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task PassAsync(TcpClient from)
    {
        using var client = from;
        using var hub = new TcpClient();
        try
        {
            await using var outside = new SslStream(client.GetStream());
            await outside.AuthenticateAsServerAsync(_certificate);
            var head = new List<byte>();
            var one = new byte[1];
            while (head.Count < 4 || !(head[^1] == '\n' && head[^2] == '\r' && head[^3] == '\n'))
            {
                if (await outside.ReadAsync(one, _stop.Token) == 0) return;
                head.Add(one[0]);
            }
            var text = Encoding.ASCII.GetString([.. head])[..^2] + "X-Forwarded-Proto: https\r\n";
            // One request per connection, or the next one would come without the header.
            if (!text.Contains("Upgrade:", StringComparison.OrdinalIgnoreCase)) text += "Connection: close\r\n";
            await hub.ConnectAsync(IPAddress.Loopback, Target(), _stop.Token);
            await using var inside = hub.GetStream();
            await inside.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"), _stop.Token);
            await Task.WhenAny(outside.CopyToAsync(inside, _stop.Token), inside.CopyToAsync(outside, _stop.Token));
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Dispose();
    }
}
