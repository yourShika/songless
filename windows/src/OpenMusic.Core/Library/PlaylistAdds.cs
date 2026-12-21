using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>Songs added to one of the listener's playlists on a service broke off after some of them were in.</summary>
public sealed class PlaylistAddException(int added, int total, Exception inner) : Exception(inner.Message, inner)
{
    /// <summary>How many of the songs are in the playlist (at least).</summary>
    public int Added { get; } = added;
    public int Total { get; } = total;
}

/// <summary>
/// Adding songs to one of the listener's playlists on a service, a batch at a time, so that nothing goes in twice (audit
/// 2026-12-20, BUG-11). After a write that may have landed anyway (a timeout, a lost answer, a 5xx), the playlist is read
/// again: when it ends with the batch, the batch is in and the rest goes on. When it can't be told, or the batch isn't
/// there, the add stops with <see cref="PlaylistAddException"/> saying how many are in, and the next add of the same songs
/// to the same playlist starts where this one stopped. Swift: <c>PlaylistAdding</c> in SonglessLogic.
/// </summary>
public sealed class PlaylistAdds
{
    public static PlaylistAdds Shared { get; } = new();

    /// <summary>Songs per request (Spotify takes at most 100).</summary>
    public const int BatchSize = 100;

    private sealed record Unfinished(string[] Songs, int Done, int Sending);

    private readonly Dictionary<string, Unfinished> _unfinished = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public Action<string>? Log { get; set; }

    /// <summary>Adds <paramref name="tracks"/> at the end of the playlist. An earlier add of the very same songs that broke
    /// off goes on where it stopped. Throws <see cref="PlaylistAddException"/> when it breaks off after some are in, else
    /// what the service threw. <paramref name="account"/>: only as that account (null: as whoever is signed in).</summary>
    public async Task AddAsync(IMusicProvider service, IReadOnlyList<Track> tracks, string playlistId, PlaylistWriteAccount? account, CancellationToken ct = default)
    {
        var key = $"{service.Id.RawValue()}:{playlistId}";
        var songs = tracks.Select(t => t.Id).ToArray();
        var done = 0;
        Unfinished? before;
        lock (_lock)
        {
            if (_unfinished.Remove(key, out before) && !before.Songs.SequenceEqual(songs)) before = null;
        }
        if (before is not null)
        {
            done = before.Done;
            if (before.Sending > 0 && await EndsWithAsync(service, playlistId, songs.Skip(done).Take(before.Sending).ToArray(), ct).ConfigureAwait(false) is true)
                done += before.Sending;
            Log?.Invoke($"playlist add: {done} of {songs.Length} were in from the last try");
        }
        while (done < tracks.Count)
        {
            var batch = tracks.Skip(done).Take(BatchSize).ToList();
            try
            {
                await (account is null ? service.AddAsync(batch, playlistId, ct) : service.AddAsync(batch, playlistId, account, ct)).ConfigureAwait(false);
                done += batch.Count;
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var sending = 0;
                if (MayHaveLanded(e))
                {
                    var arrived = await EndsWithAsync(service, playlistId, [.. batch.Select(t => t.Id)], ct).ConfigureAwait(false);
                    if (arrived is true)
                    {
                        Log?.Invoke($"playlist add: the batch had arrived ({e.Message})");
                        done += batch.Count;
                        continue;
                    }
                    if (arrived is null) sending = batch.Count;
                }
                if (done > 0 || sending > 0)
                    lock (_lock) _unfinished[key] = new Unfinished(songs, done, sending);
                if (done == 0) throw;
                throw new PlaylistAddException(done, tracks.Count, e);
            }
        }
    }

    /// <summary>The service may have taken the request though its answer didn't come.</summary>
    private static bool MayHaveLanded(Exception e) =>
        NetworkErrors.Is(e) || e is ProviderException { Kind: ProviderErrorKind.Server or ProviderErrorKind.Network } || e is TaskCanceledException or TimeoutException;

    /// <summary>Whether the playlist as the service has it now ends with <paramref name="songs"/>; null when it can't be read
    /// to its end.</summary>
    private static async Task<bool?> EndsWithAsync(IMusicProvider service, string playlistId, string[] songs, CancellationToken ct)
    {
        try
        {
            var detail = await service.UncachedPlaylistAsync(playlistId, ct).ConfigureAwait(false);
            var all = detail.Tracks.Select(t => t.Id).ToList();
            var next = detail.Continuation;
            for (var page = 0; next is not null; page++)
            {
                if (page >= 200) return null;
                var more = await service.UncachedPlaylistTracksAsync(next, ct).ConfigureAwait(false);
                all.AddRange(more.Items.Select(t => t.Id));
                next = more.Continuation;
            }
            return all.Count >= songs.Length && all.Skip(all.Count - songs.Length).SequenceEqual(songs);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
