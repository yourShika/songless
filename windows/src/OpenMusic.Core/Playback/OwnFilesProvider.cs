using System.ComponentModel;

namespace OpenMusic.Core;

/// <summary>What the player needs to play the listener's own files: an engine for <see cref="ProviderId.Local"/>, nothing else.
/// It isn't a service: it belongs to the player alone, never to the services an app lists, signs in to or searches (Swift:
/// <c>OwnFilesProvider</c>).</summary>
/// <param name="engine">The one the services' songs play on, so that the next song is prepared and blended into.</param>
public sealed class OwnFilesProvider(IPlaybackEngine engine) : IMusicProvider
{
    public ProviderId Id => ProviderId.Local;
    public ProviderCapabilities Capabilities => ProviderCapabilities.Playback;
    public IPlaybackEngine PlaybackEngine => engine;

    public AuthStatus AuthStatus => AuthStatus.SignedOut;
    public Task RestoreSessionAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SignOutAsync() => Task.CompletedTask;

    public event PropertyChangedEventHandler? PropertyChanged
    {
        add { }
        remove { }
    }

    private static ProviderException No(string what) => ProviderException.NotSupported(what);

    public Task<IReadOnlyList<Shelf>> HomeAsync(CancellationToken ct = default) => Task.FromException<IReadOnlyList<Shelf>>(No("Home"));
    public Task<IReadOnlyList<Shelf>> ExploreAsync(CancellationToken ct = default) => Task.FromException<IReadOnlyList<Shelf>>(No("New"));
    public Task<Shelf> ShelfAsync(string moreToken, CancellationToken ct = default) => Task.FromException<Shelf>(No("Shelves"));
    public Task<SearchResults> SearchAsync(string query, SearchScope scope, CancellationToken ct = default) => Task.FromException<SearchResults>(No("Search"));
    public Task<IReadOnlyList<string>> SearchSuggestionsAsync(string query, CancellationToken ct = default) => Task.FromException<IReadOnlyList<string>>(No("Search"));
    public Task<AlbumDetail> AlbumAsync(string id, CancellationToken ct = default) => Task.FromException<AlbumDetail>(No("Albums"));
    public Task<ArtistDetail> ArtistAsync(string id, CancellationToken ct = default) => Task.FromException<ArtistDetail>(No("Artists"));
    public Task<PlaylistDetail> PlaylistAsync(string id, CancellationToken ct = default) => Task.FromException<PlaylistDetail>(No("Playlists"));
    public Task<Page<Track>> PlaylistTracksAsync(string continuation, CancellationToken ct = default) => Task.FromException<Page<Track>>(No("Playlists"));
    public Task<Track> TrackAsync(string id, CancellationToken ct = default) => Task.FromException<Track>(No("Opening songs by link"));
    public Task<Page<MediaItem>> LibraryAsync(LibraryKind kind, string? continuation, CancellationToken ct = default) => Task.FromException<Page<MediaItem>>(No("The library"));
    public Task SetLikedAsync(Track track, bool liked, CancellationToken ct = default) => Task.FromException(No("Liking songs"));
    public Task<bool> IsLikedAsync(Track track, CancellationToken ct = default) => Task.FromException<bool>(No("Liking songs"));
    public Task SetSavedAsync(MediaItem item, bool saved, CancellationToken ct = default) => Task.FromException(No("The library"));
    public Task<Playlist> CreatePlaylistAsync(string title, string? description, CancellationToken ct = default) => Task.FromException<Playlist>(No("Playlists"));
    public Task AddAsync(IReadOnlyList<Track> tracks, string playlistId, CancellationToken ct = default) => Task.FromException(No("Playlists"));
    public Task RemoveAsync(IReadOnlyList<Track> tracks, string playlistId, CancellationToken ct = default) => Task.FromException(No("Playlists"));
    public Task<IReadOnlyList<Track>> RadioAsync(Track seed, CancellationToken ct = default) => Task.FromException<IReadOnlyList<Track>>(No("Radio"));
    public Task<IReadOnlyList<Track>> RadioAsync(string seedId, CancellationToken ct = default) => Task.FromException<IReadOnlyList<Track>>(No("Radio"));
    public Task<Lyrics?> LyricsAsync(Track track, CancellationToken ct = default) => Task.FromException<Lyrics?>(No("Lyrics"));
}
