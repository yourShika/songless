using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// One <see cref="IStreamResolver"/> for every service that plays through this PC's own player: it hands each track to
/// its service's resolver (YouTube Music, SoundCloud, the mock). So one <see cref="MediaPlaybackEngine"/> plays them
/// all, crossfades between them and keeps one entry in the Windows media flyout.
/// </summary>
public sealed class ServiceStreamResolver : IStreamResolver
{
    private readonly Dictionary<ProviderId, IStreamResolver> _resolvers = [];

    public ServiceStreamResolver With(ProviderId provider, IStreamResolver resolver)
    {
        _resolvers[provider] = resolver;
        return this;
    }

    /// <summary>Resolvers for services without one of their own (the demo's mock).</summary>
    public IStreamResolver? Fallback { get; set; }

    public bool Handles(ProviderId provider) => _resolvers.ContainsKey(provider) || Fallback is not null;

    /// <summary>A song saved for offline listening (<see cref="DownloadCenter"/>): played from disk before any service is asked.</summary>
    public Func<Track, PlayableStream?>? Local { get; set; }

    /// <summary>The audio of a song that was played before (<see cref="Core.Library.PlayedSongs"/>): after a download,
    /// before the service.</summary>
    public Func<Track, PlayableStream?>? Played { get; set; }

    /// <summary>The audio of a YouTube Music song another of the listener's devices has: before YouTube is asked.</summary>
    public Func<Track, CancellationToken, Task<PlayableStream?>>? Elsewhere { get; set; }

    public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
    {
        // The listener's own file: no copy of it is anywhere else.
        if (track.IsOwn) return await ServiceStreamAsync(track, forceRefresh, ct);
        if ((Local?.Invoke(track) ?? Played?.Invoke(track)) is { } local) return local;
        if (!forceRefresh && Elsewhere is { } ask && await ask(track, ct) is { } there) return there;
        return await ServiceStreamAsync(track, forceRefresh, ct);
    }

    /// <summary>The service's own audio.</summary>
    public Task<PlayableStream> ServiceStreamAsync(Track track, bool forceRefresh, CancellationToken ct) =>
        (_resolvers.GetValueOrDefault(track.Provider) ?? (track.IsOwn ? null : Fallback)
         ?? throw ProviderException.Unplayable($"{track.Provider.DisplayName()} can't play on this PC."))
        .ResolveStreamAsync(track, forceRefresh, ct);
}
