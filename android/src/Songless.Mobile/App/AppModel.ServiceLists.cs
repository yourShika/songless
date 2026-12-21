using OpenMusic.Core;

namespace Songless.Mobile.App;

/// <summary>Changes to the listener's own playlists on a service: the order, and songs taken out with Undo
/// (AppModel.swift).</summary>
public sealed partial class AppModel
{
    /// <summary>YouTube caps a playlist at 5,000 songs, 100 a page.</summary>
    private const int MaxOrderPages = 60;

    /// <summary>Whether the service can change the order of this playlist.</summary>
    public bool CanReorder(Playlist playlist) =>
        playlist.IsEditable && Provider(playlist.Provider) is { IsSignedIn: true } provider && provider.Capabilities.HasFlag(ProviderCapabilities.PlaylistReorder);

    /// <summary>Every entry as the service has it now, not from a cache; null where it lists one that is no song here.</summary>
    public async Task<(List<Track?> Entries, bool IsWhole)> EntriesAsync(Playlist playlist)
    {
        var provider = Provider(playlist.Provider) ?? throw ProviderException.NotFound();
        var detail = await provider.UncachedPlaylistAsync(playlist.ProviderID);
        var entries = new List<Track?>();
        Take(detail.Tracks, detail.Positions, detail.EntryCount);
        var next = detail.Continuation;
        for (var page = 0; next is not null && page < MaxOrderPages; page++)
        {
            var more = await provider.UncachedPlaylistTracksAsync(next);
            Take(more.Items, more.Positions, more.EntryCount);
            next = more.Continuation == next ? null : more.Continuation;
        }
        return (entries, next is null);

        void Take(IReadOnlyList<Track> tracks, IReadOnlyList<int>? positions, int? count)
        {
            var from = entries.Count;
            for (var i = 0; i < tracks.Count; i++)
            {
                while (positions is not null && i < positions.Count && entries.Count < positions[i]) entries.Add(null);
                entries.Add(tracks[i]);
            }
            while (entries.Count < from + (count ?? 0)) entries.Add(null);
        }
    }

    /// <summary>Moves a song; false, with a message, when it didn't.</summary>
    public async Task<bool> MoveAsync(Track track, Playlist playlist, int from, int to)
    {
        try
        {
            await (Provider(playlist.Provider) ?? throw ProviderException.NotFound()).MoveAsync(track, playlist.ProviderID, from, to);
            Forget("playlist:" + playlist.Id);
            return true;
        }
        catch (Exception e)
        {
            Report(e);
            return false;
        }
    }

    /// <summary>Takes a song out of one of the listener's playlists on its service, with Undo. Returns whether it went. The
    /// service takes out every copy of the song: the text says so, and Undo puts each back (audit 2026-12-20, BUG-12).</summary>
    /// <param name="place">Where it was in the whole playlist, for Undo; null when that isn't known.</param>
    /// <param name="restored">Runs once Undo put it back.</param>
    public async Task<bool> RemoveAsync(Track track, Playlist playlist, int? place, Action restored)
    {
        // Where its copies are, read before they go; null when the playlist can't be read to its end.
        List<int>? places = null;
        try
        {
            var (entries, isWhole) = await EntriesAsync(playlist);
            if (isWhole) places = [.. entries.Select((t, i) => (t, i)).Where(p => p.t?.Id == track.Id).Select(p => p.i)];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info($"service playlist: couldn't read it before a removal: {e.Message}");
        }
        try
        {
            await (Provider(playlist.Provider) ?? throw ProviderException.NotFound()).RemoveAsync([track], playlist.ProviderID);
        }
        catch (Exception e)
        {
            Report(e);
            return false;
        }
        Forget("playlist:" + playlist.Id);
        var back = places is { Count: > 0 } ? places : place is { } at ? [at] : new List<int>();
        var text = places switch
        {
            { Count: > 1 } => L.F("Removed %lld copies from %@", places.Count, playlist.Title),
            null => L.F("Removed every copy from %@", playlist.Title),
            _ => L.F("Removed from %@", playlist.Title),
        };
        Show(text, "minus.circle", async () => { if (await PutBackAsync(track, playlist, back)) restored(); });
        return true;
    }

    /// <summary>Undo of a removal: each copy back where it was. A service that only adds at the end (YouTube Music) adds
    /// them there and moves them. Returns whether the song is in the playlist again.</summary>
    private async Task<bool> PutBackAsync(Track track, Playlist playlist, IReadOnlyList<int> places)
    {
        if (Provider(playlist.Provider) is not { } provider) return false;
        var copies = Math.Max(1, places.Count);
        var order = places.Order().ToList();
        try
        {
            if (order.Count > 0 && provider.Capabilities.HasFlag(ProviderCapabilities.PlaylistInsert))
            {
                // In the order they stood: each lands where it was, as the ones before it are back already.
                foreach (var at in order) await provider.InsertAsync([track], playlist.ProviderID, at);
                return true;
            }
            await provider.AddAsync([.. Enumerable.Repeat(track, copies)], playlist.ProviderID);
        }
        catch (Exception e)
        {
            Report(e);
            return false;
        }
        finally { Forget("playlist:" + playlist.Id); }
        try
        {
            if (order.Count > 0 && provider.Capabilities.HasFlag(ProviderCapabilities.PlaylistReorder))
            {
                var (entries, isWhole) = await EntriesAsync(playlist);
                var ends = entries.Select((t, i) => (t, i)).Where(p => p.t?.Id == track.Id).Select(p => p.i).ToList();
                // The copies just added are the last ones; moving one forward leaves the others where they are.
                if (isWhole && ends.Count >= order.Count)
                {
                    var added = ends.TakeLast(order.Count).ToList();
                    for (var i = 0; i < order.Count; i++)
                        if (added[i] != order[i]) await provider.MoveAsync(track, playlist.ProviderID, added[i], order[i]);
                    return true;
                }
            }
        }
        catch (Exception e) { Log.Error("putting a removed song back in its place", e); }
        finally { Forget("playlist:" + playlist.Id); }
        Show(L.F("Added back at the end of %@", playlist.Title), "text.badge.plus");
        return true;
    }
}
