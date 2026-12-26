using System.Net.WebSockets;
using Songless.Hub.Hosting;
using Songless.Hub.Protocol;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>What waits for a connection whose other side doesn't read.</summary>
public sealed class WebSocketPeerTests
{
    /// <summary>The other side never reads and never says anything.</summary>
    private sealed class StuckSocket : WebSocket
    {
        private readonly CancellationTokenSource _gone = new();
        public TaskCompletionSource Sending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _gone.IsCancellationRequested ? WebSocketState.Aborted : WebSocketState.Open;
        public override string? SubProtocol => null;
        public override void Abort() => _gone.Cancel();
        public override void Dispose() => Abort();
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => throw new NotSupportedException();
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => ForeverAsync(cancellationToken);
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            await ForeverAsync(cancellationToken);
            throw new InvalidOperationException();
        }
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            Sending.TrySetResult();
            return ForeverAsync(cancellationToken);
        }
        private async Task ForeverAsync(CancellationToken cancellation)
        {
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _gone.Token);
            await Task.Delay(Timeout.Infinite, both.Token);
        }
    }

    [Fact]
    public async Task What_waits_is_limited_by_its_size()
    {
        using var hub = new EngineHarness();
        var peer = new WebSocketPeer(new StuckSocket());
        var run = peer.RunAsync(hub.Engine, hub.Engine.Open(peer, "x"), CancellationToken.None);
        var page = new string('x', HubProtocol.MaxMessageBytes);
        for (var i = 0; i < WebSocketPeer.MaxQueued / page.Length; i++) Assert.True(peer.TrySend(page));
        Assert.False(peer.TrySend("x"));
        // What was refused counts for nothing, and nothing waits for the rest.
        Assert.False(peer.TrySend("x"));
        peer.Close(CloseCodes.RateLimited, "send queue full");
        await run.WaitAsync(WebSocketPeer.CloseWithin / 2);
        Assert.False(peer.TrySend("x"));
    }

    [Fact]
    public async Task A_close_doesnt_wait_for_ever()
    {
        using var hub = new EngineHarness();
        var socket = new StuckSocket();
        var peer = new WebSocketPeer(socket);
        var run = peer.RunAsync(hub.Engine, hub.Engine.Open(peer, "x"), CancellationToken.None);
        Assert.True(peer.TrySend("a little"));
        await socket.Sending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        peer.Close(CloseCodes.Replaced, "replaced");
        Assert.False(run.IsCompleted);
        await run.WaitAsync(WebSocketPeer.CloseWithin + TimeSpan.FromSeconds(10));
    }
}
