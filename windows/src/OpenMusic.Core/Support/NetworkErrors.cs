using System.Net.Sockets;

namespace OpenMusic.Core.Support;

/// <summary>Tells a failure of the connection from an answer. Any answer of a service, also a refusal, shows that there is
/// a connection, whatever Windows says.</summary>
public static class NetworkErrors
{
    public static bool Is(Exception? e) => e switch
    {
        null => false,
        ProviderException p => p.Kind == ProviderErrorKind.Network,
        HttpRequestException { StatusCode: not null } => false,
        FileNotFoundException or DirectoryNotFoundException => false,
        HttpRequestException or IOException or SocketException => true,
        _ => Is(e.InnerException),
    };
}
