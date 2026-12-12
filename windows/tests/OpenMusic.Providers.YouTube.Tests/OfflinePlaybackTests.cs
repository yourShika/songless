using OpenMusic.Core;
using OpenMusic.Providers.YouTube.InnerTube;
using OpenMusic.Providers.YouTube.Playback;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>Without a connection the player must hear "network", so it waits instead of skipping the song.</summary>
[Collection("YouTubeBotCheck")]
public class OfflinePlaybackTests : IDisposable
{
    public OfflinePlaybackTests() => YouTubeBotCheck.Reset();

    public void Dispose() => YouTubeBotCheck.Reset();

    [Fact]
    public async Task NoAnswerAtAllIsANetworkError()
    {
        var fake = new FakeYouTube { Override = (_, _) => throw new HttpRequestException("No such host is known.") };
        var resolver = new YouTubeStreamResolver(new InnerTubeClient(handler: fake.Handler));
        var e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid1"));
        Assert.Equal(ProviderErrorKind.Network, e.Kind);

        fake.Override = (client, _) => client == "VISIONOS"
            ? new() { Status = "UNPLAYABLE", Reason = "Video unavailable" }
            : throw new HttpRequestException("gone");
        e = await Assert.ThrowsAsync<ProviderException>(() => resolver.ResolveAsync("vid2"));
        Assert.Equal(ProviderErrorKind.Unplayable, e.Kind);
    }

    /// <summary>"YouTube couldn't be asked" isn't "no copy of the song".</summary>
    [Fact]
    public async Task AStandInThatCouldNotBeLookedUpIsANetworkError()
    {
        var offline = true;
        using var provider = new YouTubeMusicProvider(new YouTubeMusicProviderOptions
        {
            Handler = new FakeHandler(HttpResponseMessage (_) => offline ? throw new HttpRequestException("No such host is known.") : FakeHandler.Json("{}")),
        });
        var song = new Track { ProviderID = "s", Provider = ProviderId.Spotify, Title = "Song", Artists = [new ArtistRef(null, "Artist")] };
        var e = await Assert.ThrowsAsync<ProviderException>(() => provider.MatchSongAsync(song, throwOffline: true));
        Assert.Equal(ProviderErrorKind.Network, e.Kind);
        offline = false;
        Assert.Null(await provider.MatchSongAsync(song, throwOffline: true));
    }
}
