using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>Which songs are known to be liked, for the heart in lists: from the Liked Songs list once it was loaded, a
/// song's own listing, and the likes given or looked up here. Nothing is asked for it. UI thread.</summary>
public static class LikedSongs
{
    private static readonly Dictionary<ProviderId, (SessionIdentity Account, Dictionary<string, bool> Songs)> Known = [];

    /// <summary>A song's state became known or changed.</summary>
    public static event Action? Changed;

    /// <summary>A service's whole Liked Songs were loaded, and one song was liked or not anymore (smart playlists know them).</summary>
    public static event Action<ProviderId, IReadOnlyList<Track>>? Loaded;
    public static event Action<Track, bool>? Noted;

    public static bool IsLiked(Track track)
    {
        if (App.Services.ProviderFor(track.Provider) is not { IsSignedIn: true } service) return false;
        if (Known.TryGetValue(track.Provider, out var known) && known.Account == service.Session.Identity && known.Songs.TryGetValue(track.Id, out var liked)) return liked;
        return track.Extra.GetValueOrDefault("likeStatus") == "LIKE";
    }

    public static void Note(Track track, bool liked)
    {
        Noted?.Invoke(track, liked);
        var songs = For(track.Provider);
        if (songs.TryGetValue(track.Id, out var before) && before == liked) return;
        songs[track.Id] = liked;
        Changed?.Invoke();
    }

    /// <summary>The service's Liked Songs as loaded now.</summary>
    public static void NoteAll(ProviderId service, IReadOnlyList<Track> liked)
    {
        Loaded?.Invoke(service, liked);
        var songs = For(service);
        foreach (var id in songs.Keys.ToList()) songs[id] = false;
        foreach (var track in liked) songs[track.Id] = true;
        Changed?.Invoke();
    }

    private static Dictionary<string, bool> For(ProviderId service)
    {
        var account = App.Services.ProviderFor(service).Session.Identity;
        if (!Known.TryGetValue(service, out var known) || known.Account != account) Known[service] = known = (account, []);
        return known.Songs;
    }
}
