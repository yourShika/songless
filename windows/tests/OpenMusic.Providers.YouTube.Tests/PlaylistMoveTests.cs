using OpenMusic.Core;
using OpenMusic.Providers.YouTube.InnerTube;
using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>Edit Order on YouTube Music: the moved entry goes in front of the entry that follows it at its new place.</summary>
public class PlaylistMoveTests
{
    static Track E(string videoId, string setId) => new()
    {
        ProviderID = videoId, Provider = ProviderId.YouTubeMusic, Title = videoId,
        Extra = new Dictionary<string, string> { ["setVideoId"] = setId },
    };

    static readonly List<Track> Entries = [E("a", "s1"), E("b", "s2"), E("c", "s3"), E("d", "s4")];

    [Fact]
    public void DownGoesBeforeTheNextOneAfterItsPlace() =>
        Assert.Equal(new PlaylistEdit.Move("s1", "s4"), YouTubeMusicProvider.MoveEdit(Entries[0], 0, 2, Entries));

    [Fact]
    public void UpGoesBeforeTheOneItReplaces()
    {
        Assert.Equal(new PlaylistEdit.Move("s4", "s2"), YouTubeMusicProvider.MoveEdit(Entries[3], 3, 1, Entries));
        Assert.Equal(new PlaylistEdit.Move("s3", "s1"), YouTubeMusicProvider.MoveEdit(Entries[2], 2, 0, Entries));
    }

    [Fact]
    public void ToTheEndHasNoSuccessor() =>
        Assert.Equal(new PlaylistEdit.Move("s2", null), YouTubeMusicProvider.MoveEdit(Entries[1], 1, 3, Entries));

    [Fact]
    public void AChangedPlaylistMovesNothing()
    {
        Assert.True(Assert.Throws<PlaylistEditException>(() => YouTubeMusicProvider.MoveEdit(Entries[1], 0, 2, Entries)).IsChanged);
        Assert.True(Assert.Throws<PlaylistEditException>(() => YouTubeMusicProvider.MoveEdit(Entries[0], 0, 9, Entries)).IsChanged);
    }
}
