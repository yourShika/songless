using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Providers.YouTube;

/// <summary>
/// Finding a playlist's songs on another service, for Convert and for importing a playlist file (the app's
/// <c>PlaylistTransfer</c> adds the dialogs): each song is searched for by "Artist Title" and the best playable result
/// that <see cref="SongMatcher"/> accepts is taken, a few songs at a time. Next to <see cref="SongMatcher"/> because
/// Core can't reach it; works with any <see cref="IMusicProvider"/>.
/// </summary>
public static class PlaylistMatch
{
    /// <summary>Songs looked up at the same time.</summary>
    public const int Parallel = 3;

    /// <summary>How much a result must score: without an artist the best a title can score is an exact match (4) plus a
    /// close length (2), so an exact title is enough.</summary>
    public static int Minimum(Track target) => target.Artists.Count == 0 ? 4 : 6;

    /// <summary>The service's best match for a song, or null (a failed search counts as not found and is logged).</summary>
    public static async Task<Track?> FindAsync(IMusicProvider service, PlaylistFileEntry entry, Action<string>? log, CancellationToken ct)
    {
        if (entry.Query.Length == 0) return null;
        try
        {
            var results = await service.SearchAsync(entry.Query, SearchScope.Songs, ct).ConfigureAwait(false);
            var target = entry.Target(service.Id);
            return SongMatcher.Best(results.Tracks.Where(t => t.IsPlayable), target, 10, Minimum(target));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            log?.Invoke($"a {service.Id.RawValue()} search failed: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Each entry's match, in the entries' order (null: not found). <paramref name="servicesFor"/> names the services to
    /// try for an entry, in order; the first that finds it wins. <paramref name="originals"/>: the songs the entries were
    /// made from, when converting; one already on the only service searched is kept as it is. <paramref name="done"/> is
    /// called after each song with how many are done, on the caller's context (the UI thread updates a progress bar),
    /// which is why nothing here leaves it. Throws <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static async Task<Track?[]> MatchAsync(IReadOnlyList<PlaylistFileEntry> entries,
        Func<PlaylistFileEntry, IReadOnlyList<IMusicProvider>> servicesFor, IReadOnlyList<Track>? originals,
        Action<int>? done, Action<string>? log, CancellationToken ct)
    {
        var results = new Track?[entries.Count];
        var finished = 0;
        using var gate = new SemaphoreSlim(Parallel);
        await Task.WhenAll(entries.Select(async (entry, i) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(true);
            try
            {
                var services = servicesFor(entry);
                Track? found = null;
                if (originals is not null && services.Count == 1 && originals[i].Provider == services[0].Id) found = originals[i];
                foreach (var service in services)
                {
                    if (found is not null) break;
                    found = await FindAsync(service, entry, log, ct).ConfigureAwait(true);
                }
                results[i] = found;
            }
            finally
            {
                gate.Release();
                done?.Invoke(Interlocked.Increment(ref finished));
            }
        })).ConfigureAwait(true);
        return results;
    }
}
