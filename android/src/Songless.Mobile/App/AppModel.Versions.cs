using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>Other Versions: the searches behind the page, and a version in a song's place in a Songless playlist
/// (VersionsPage.swift).</summary>
public sealed partial class AppModel
{
    private static readonly TimeSpan VersionsLifetime = TimeSpan.FromHours(1);
    private readonly Dictionary<string, (DateTimeOffset At, IReadOnlyList<Track> Tracks)> _versionHits = new(StringComparer.Ordinal);

    /// <summary>The services to ask, the song's own first: its recordings win where two services have the same one.</summary>
    public IReadOnlyList<IMusicProvider> VersionServices(Track song) => [.. BrowseProviders(ProviderCapabilities.Search).OrderBy(p => p.Id == song.Provider ? 0 : 1)];

    /// <summary>One search on one service, kept for an hour.</summary>
    public async Task<IReadOnlyList<Track>> VersionHitsAsync(IMusicProvider service, Track song, SongVersions.Group? more)
    {
        var query = SongVersions.Query(song, more);
        if (query.Length == 0) return [];
        var now = DateTimeOffset.Now;
        foreach (var old in _versionHits.Where(k => now - k.Value.At > VersionsLifetime || k.Value.At > now).Select(k => k.Key).ToList()) _versionHits.Remove(old);
        // Another account sees other songs.
        var key = $"{service.Id.RawValue()}:{service.Session.Identity}:{query}";
        if (_versionHits.TryGetValue(key, out var kept)) return kept.Tracks;
        var tracks = IsDemo ? DemoVersions(service.Id, song, more) : (await service.SearchAsync(query, SearchScope.Songs)).Tracks;
        _versionHits[key] = (now, tracks);
        return tracks;
    }

    /// <summary>The demo catalog has no versions: made-up ones.</summary>
    private static IReadOnlyList<Track> DemoVersions(ProviderId service, Track song, SongVersions.Group? more)
    {
        string[] names = more is { } group ? [$"Sample {SongVersions.SearchWord(group)}"] : service == ProviderId.YouTubeMusic ? ["Sample Remix", "Live", "Sped Up"] : ["Acoustic", "Another Remix", "Instrumental"];
        return [.. names.Select((name, i) => song with { Provider = service, ProviderID = $"{song.ProviderID}-{name}", Title = $"{song.Title} ({name})", Duration = 180 + 17 * i, Extra = new Dictionary<string, string>() })];
    }

    /// <summary>Puts <paramref name="version"/> where <paramref name="song"/> is in a Songless playlist, with Undo.</summary>
    public void ReplaceInMix(Track song, Track version, Guid id)
    {
        // A smart playlist picks its songs itself.
        if (Mixes.Get(id) is not { } mix || !TakesSongs(id)) return;
        var at = mix.Tracks.ToList().FindIndex(t => t.Id == song.Id);
        if (at < 0) { Show(L.F("“%@” is no longer in %@", song.DisplayTitle, mix.Title), "music.note.list"); return; }
        if (mix.Tracks.Any(t => t.Id == version.Id)) { Show(L.F("Already in %@", mix.Title), "checkmark.circle"); return; }
        var (old, count) = (mix.Tracks[at], mix.Tracks.Count);
        if (Mixes.Add([version], id) != 1) return;
        Mixes.Move(id, count, at);
        Mixes.Remove(old, id);
        Show(L.F("“%@” is now in %@", version.DisplayTitle, mix.Title), "arrow.2.squarepath", () =>
        {
            if (Mixes.Get(id) is not { } now) return;
            // Where the version is by now, or at the old place when it is gone.
            var place = now.Tracks.ToList().FindIndex(t => t.Id == version.Id);
            if (place >= 0) Mixes.Remove(version, id);
            else place = at;
            if (Mixes.Add([old], id) == 1 && Mixes.Get(id) is { } back) Mixes.Move(id, back.Tracks.Count - 1, Math.Min(place, back.Tracks.Count - 1));
        });
    }
}
