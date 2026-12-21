using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using Xunit;

namespace OpenMusic.Core.Tests;

/// <summary>Adding songs to a playlist on a service: after a write that may have landed anyway, nothing goes in twice
/// (audit 2026-12-20, BUG-11). The Swift twin is PlaylistAddingTests.swift.</summary>
public class PlaylistAddsTests
{
    private static Track Song(int i) => new()
    {
        ProviderID = $"s{i}", Provider = ProviderId.Spotify, Title = $"Song {i}", Artists = [new ArtistRef(null, "Artist")], Duration = 200,
    };

    private static async Task<(MockProvider Service, string Playlist, PlaylistWriteAccount Account)> Mine()
    {
        var service = new MockProvider(ProviderId.Spotify);
        var playlist = await service.CreatePlaylistAsync("Mine", null);
        return (service, playlist.ProviderID, new PlaylistWriteAccount(service.AuthStatus.Account?.Id, service.Session));
    }

    private static int Count(MockProvider service, string playlist) => service.Catalog.PlaylistTracks.GetValueOrDefault(playlist)?.Count ?? 0;

    [Fact]
    public async Task TheSecondBatchFailingThenAgainAddsEachSongOnce()
    {
        var (service, playlist, account) = await Mine();
        var songs = Enumerable.Range(0, 150).Select(Song).ToList();
        var adds = 0;
        service.PlaylistEditGate = kind => kind == "add" && ++adds == 2 ? throw ProviderException.Server(502, "Bad Gateway") : Task.CompletedTask;
        var adder = new PlaylistAdds();
        var e = await Assert.ThrowsAsync<PlaylistAddException>(() => adder.AddAsync(service, songs, playlist, account));
        Assert.Equal((100, 150), (e.Added, e.Total));
        Assert.Equal(100, Count(service, playlist));

        await adder.AddAsync(service, songs, playlist, account);
        Assert.Equal(songs.Select(s => s.Id), service.Catalog.PlaylistTracks[playlist].Select(t => t.Id));
    }

    [Fact]
    public async Task ALostAnswerWhoseSongsArrivedIsDone()
    {
        var (service, playlist, account) = await Mine();
        var songs = Enumerable.Range(0, 3).Select(Song).ToList();
        // They go in, the answer doesn't come back.
        service.AddFailure = (3, ProviderException.Network("timeout"));
        await new PlaylistAdds().AddAsync(service, songs, playlist, account);
        Assert.Equal(3, Count(service, playlist));
    }

    [Fact]
    public async Task OfflineAfterALostAnswerTheNextTryLooksFirst()
    {
        var (service, playlist, account) = await Mine();
        var songs = Enumerable.Range(0, 3).Select(Song).ToList();
        service.AddFailure = (3, ProviderException.Network("timeout"));
        // Looking fails too: can't tell.
        service.DetailFailure = ProviderException.Network("offline");
        var adder = new PlaylistAdds();
        await Assert.ThrowsAsync<ProviderException>(() => adder.AddAsync(service, songs, playlist, account));
        service.DetailFailure = null;
        await adder.AddAsync(service, songs, playlist, account);
        Assert.Equal(3, Count(service, playlist));
    }

    [Fact]
    public async Task OtherSongsStartAfresh()
    {
        var (service, playlist, account) = await Mine();
        var adds = 0;
        service.PlaylistEditGate = kind => kind == "add" && ++adds == 2 ? throw ProviderException.Server(502, "Bad Gateway") : Task.CompletedTask;
        var adder = new PlaylistAdds();
        await Assert.ThrowsAsync<PlaylistAddException>(() => adder.AddAsync(service, [.. Enumerable.Range(0, 150).Select(Song)], playlist, account));
        // Something else added meanwhile: that is what the listener asks for now, all of it.
        await adder.AddAsync(service, [.. Enumerable.Range(0, 5).Select(Song)], playlist, account);
        Assert.Equal(105, Count(service, playlist));
    }

    [Fact]
    public async Task AFailureBeforeAnythingIsInIsTheServicesOwn()
    {
        var (service, playlist, account) = await Mine();
        service.PlaylistEditGate = kind => kind == "add" ? throw ProviderException.Server(500, "Oops") : Task.CompletedTask;
        var e = await Assert.ThrowsAsync<ProviderException>(() => new PlaylistAdds().AddAsync(service, [Song(1)], playlist, account));
        Assert.Equal(ProviderErrorKind.Server, e.Kind);
        Assert.Equal(0, Count(service, playlist));
    }
}
