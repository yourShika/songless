using OpenMusic.Core;

namespace Songless.Mobile.App;

public sealed partial class Streams
{
    /// <summary>A downloaded song's file. The second argument is set when the last answer didn't play. UI thread.</summary>
    public Func<Track, bool, PlayableStream?>? Local { get; set; }

    /// <summary>One source for every service (the demo's made-up sound).</summary>
    public Streams ForAll(IStreamResolver resolver)
    {
        Fallback = resolver;
        return this;
    }

    /// <summary>The audio of a song that was played before (<see cref="OpenMusic.Core.Library.PlayedSongs"/>): after a
    /// download, before the service. Any thread.</summary>
    public Func<Track, bool, PlayableStream?>? Played { get; set; }

    private Task<PlayableStream>? SavedOr(Track track, bool forceRefresh) =>
        (Local?.Invoke(track, forceRefresh) ?? Played?.Invoke(track, forceRefresh)) is { } saved ? Task.FromResult(saved) : null;

    /// <summary>The service's own audio, also when the song is saved: what a download fetches.</summary>
    public Task<PlayableStream> ResolveOnlineAsync(Track track, CancellationToken ct) =>
        (_byService.GetValueOrDefault(track.Provider) ?? Fallback ?? throw ProviderException.Unplayable(L.F("%@ can't play here.", track.Provider.DisplayName())))
        .ResolveStreamAsync(track, false, ct);
}
