using System.Net;
using OpenMusic.Core;

/// <summary>Sound for the demo's downloads: a file at once, or, for the songs named, one that comes slowly from this
/// computer, so a page shows how far it is.</summary>
sealed class SlowAudio : IStreamResolver
{
    private const int Size = 3_600_000;
    private readonly HashSet<string> _slow;
    private readonly string _file = Path.GetTempFileName();
    private readonly HttpListener _server = new();
    private readonly string _address = $"http://127.0.0.1:{43000 + Environment.ProcessId % 900}/";

    public SlowAudio(HashSet<string> slow)
    {
        _slow = slow;
        File.WriteAllBytes(_file, new byte[Size]);
        _server.Prefixes.Add(_address);
        _server.Start();
        _ = ServeAsync();
    }

    public Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct) =>
        Task.FromResult(new PlayableStream(new Uri(_slow.Contains(track.Id) ? _address + "song.m4a" : _file)) { Duration = track.Duration, MimeType = "audio/mp4" });

    private async Task ServeAsync()
    {
        while (true)
        {
            var call = await _server.GetContextAsync();
            _ = Task.Run(async () =>
            {
                try
                {
                    call.Response.ContentLength64 = Size;
                    for (var sent = 0; sent < Size; sent += 60_000)
                    {
                        await call.Response.OutputStream.WriteAsync(new byte[Math.Min(60_000, Size - sent)]);
                        if (sent > Size / 2) await Task.Delay(2000);
                    }
                    call.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
            });
        }
    }
}
