namespace OpenMusic.Core.Support;

/// <summary>A time limit for each step of reading from a server. A connection that died silently (sleep, another Wi-Fi, a
/// VPN) never reports an error: the read would wait forever.</summary>
public static class StallLimit
{
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(15);

    /// <summary>Runs one step (waiting for an answer, one read). Past <paramref name="limit"/> it is cancelled and fails
    /// with an <see cref="IOException"/>, as a connection that broke does.</summary>
    public static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> step, CancellationToken ct, TimeSpan? limit = null)
    {
        var allowed = limit ?? Default;
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(allowed);
        try
        {
            return await step(timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new HttpIOException(HttpRequestError.ResponseEnded, 
                // Not this limit: the client's own for connecting.
                timer.IsCancellationRequested ? $"The server sent nothing for {allowed.TotalSeconds:0} seconds." : "The server couldn't be reached in time.", e);
        }
    }

    /// <summary>Reads <paramref name="stream"/> to its end, each read within the limit.</summary>
    public static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken ct, TimeSpan? limit = null)
    {
        using var all = new MemoryStream();
        var buffer = new byte[1 << 16];
        int read;
        while ((read = await RunAsync(t => stream.ReadAsync(buffer, t).AsTask(), ct, limit).ConfigureAwait(false)) > 0) all.Write(buffer, 0, read);
        return all.ToArray();
    }
}
