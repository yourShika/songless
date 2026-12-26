using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Songless.Hub.Engine;
using Songless.Hub.Protocol;

namespace Songless.Hub.Hosting;

/// <summary>Adapts a server-side <see cref="WebSocket"/> to <see cref="IHubPeer"/>: a bounded send queue drained by one writer.</summary>
internal sealed class WebSocketPeer(WebSocket socket) : IHubPeer
{
    private const int QueueLimit = 1024;
    /// <summary>What may wait to be sent, in characters (two bytes each in memory). Far more than a device that waits for its answers
    /// ever has; one that asks for the library again and again and doesn't read would fill the hub's memory.</summary>
    internal const int MaxQueued = 8 * 1024 * 1024;
    /// <summary>With more than this still waiting, a close doesn't wait for it: a device could leave one such connection after the other.</summary>
    internal const int MaxQueuedAtClose = 256 * 1024;
    /// <summary>The largest message from the internet before its hello.</summary>
    internal const int MaxHelloBytes = 16 * 1024;
    /// <summary>So much more of a message is a sign of life (<see cref="HubEngine.StillSending"/>). Single bytes aren't, so one
    /// message can't be drawn out for ever: at the slowest it takes 32 times the presence timeout.</summary>
    internal const int SignOfLifeBytes = 32 * 1024;
    private static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(3);
    /// <summary>How long a close may take in all when the other side doesn't read.</summary>
    internal static readonly TimeSpan CloseWithin = TimeSpan.FromSeconds(6);

    private sealed record CloseRequest(int Code, string Reason);

    private readonly Channel<object> _outbox = Channel.CreateBounded<object>(new BoundedChannelOptions(QueueLimit)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private int _closeRequested;
    private int _queued;
    private CancellationTokenSource? _stop;

    public bool TrySend(string json)
    {
        if (Volatile.Read(ref _closeRequested) != 0) return false;
        if (Interlocked.Add(ref _queued, json.Length) <= MaxQueued && _outbox.Writer.TryWrite(json)) return true;
        Interlocked.Add(ref _queued, -json.Length);
        return false;
    }

    public void Close(int code, string reason)
    {
        if (Interlocked.Exchange(ref _closeRequested, 1) != 0) return;
        if (Volatile.Read(ref _queued) > MaxQueuedAtClose || !_outbox.Writer.TryWrite(new CloseRequest(code, reason)))
        {
            Abort();
            return;
        }
        try
        {
            _stop?.CancelAfter(CloseWithin);
        }
        catch (ObjectDisposedException)
        {
            // Gone already.
        }
    }

    public void Abort()
    {
        Interlocked.Exchange(ref _closeRequested, 1);
        _outbox.Writer.TryComplete();
        socket.Abort();
        try
        {
            _ = _stop?.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // Gone already.
        }
    }

    public async Task RunAsync(HubEngine engine, HubSession session, CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        _stop = stop;
        var writer = WriteLoopAsync(stop);
        try
        {
            await ReadLoopAsync(engine, session, stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException)
        {
            // The connection dropped; the engine hears about it below.
        }
        finally
        {
            engine.Closed(session);
            _outbox.Writer.TryComplete();
            await stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await writer.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Writer failures only mean the socket is gone.
            }
        }
    }

    private async Task ReadLoopAsync(HubEngine engine, HubSession session, CancellationToken cancellation)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            using var message = new MemoryStream();
            var unheard = 0;
            while (socket.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return;
                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    Close(CloseCodes.ProtocolError, "binary messages aren't supported");
                    continue;
                }
                if (Volatile.Read(ref _closeRequested) != 0) continue; // drain until the client answers the close
                // Nobody knows who it is yet: hello is short.
                var limit = session is { Door: HubDoor.Internet, DeviceId: null } ? MaxHelloBytes : HubProtocol.MaxMessageBytes;
                if (message.Length + result.Count > limit)
                {
                    Close((int)WebSocketCloseStatus.MessageTooBig, "message too large");
                    continue;
                }
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    unheard += result.Count;
                    if (unheard < SignOfLifeBytes) continue;
                    unheard = 0;
                    engine.StillSending(session);
                    continue;
                }
                unheard = 0;
                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                message.SetLength(0);
                engine.Handle(session, text);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task WriteLoopAsync(CancellationTokenSource stop)
    {
        await foreach (var item in _outbox.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
        {
            switch (item)
            {
                case string json:
                    var bytes = Encoding.UTF8.GetBytes(json);
                    await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, stop.Token).ConfigureAwait(false);
                    Interlocked.Add(ref _queued, -json.Length);
                    break;
                case CloseRequest close:
                    if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        await socket.CloseOutputAsync((WebSocketCloseStatus)close.Code, close.Reason, stop.Token).ConfigureAwait(false);
                    }
                    // Give the client a moment to answer the close, then drop the connection.
                    _ = Task.Delay(CloseGrace).ContinueWith(_ =>
                    {
                        try { stop.Cancel(); } catch (ObjectDisposedException) { }
                    }, TaskScheduler.Default);
                    return;
            }
        }
    }
}
