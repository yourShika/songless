using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>Other Versions' searches: one per service, kept for an hour. Use it on the UI thread.</summary>
internal static class VersionSearch
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private static readonly Dictionary<string, (DateTimeOffset At, IReadOnlyList<Track> Tracks)> Kept = new(StringComparer.Ordinal);

    /// <summary>The services to ask, the song's own first: its recordings win where two services have the same one.</summary>
    public static IReadOnlyList<IMusicProvider> Services(Track song) =>
        [.. ServiceSets.Browse(ProviderCapabilities.Search).OrderBy(p => p.Id == song.Provider ? 0 : 1)];

    public static async Task<IReadOnlyList<Track>> HitsAsync(IMusicProvider service, Track song, SongVersions.Group? more)
    {
        var query = SongVersions.Query(song, more);
        if (query.Length == 0) return [];
        var now = DateTimeOffset.Now;
        foreach (var old in Kept.Where(k => now - k.Value.At > Lifetime || k.Value.At > now).Select(k => k.Key).ToList()) Kept.Remove(old);
        // Another account sees other songs.
        var key = $"{service.Id.RawValue()}:{service.Session.Identity}:{query}";
        if (Kept.TryGetValue(key, out var kept)) return kept.Tracks;
        var tracks = (await service.SearchAsync(query, SearchScope.Songs)).Tracks;
        Kept[key] = (now, tracks);
        return tracks;
    }
}
