using OpenMusic.Core.Mock;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>History › Remove from History and Clear History (Windows additions; Swift has no counterpart yet).</summary>
public class HistoryEditingTests
{
    private static (PlayerController Player, IReadOnlyList<Track> Tracks) WithHistory()
    {
        var player = new PlayerController();
        var provider = new MockProvider(ProviderId.YouTubeMusic);
        player.Register(provider);
        var tracks = provider.SampleTracks(3);
        var now = DateTimeOffset.UtcNow;
        player.MergeHistory(tracks.Select((t, i) => new PlayedTrack(t, now.AddMinutes(-i))));
        return (player, tracks);
    }

    [Fact]
    public void RemoveFromHistoryTakesOnlyThoseSongs() => OnMain(() =>
    {
        var (player, tracks) = WithHistory();
        var changes = new List<PlayerChange>();
        player.AddChangeHandler(changes.Add);
        player.RemoveFromHistory([tracks[1].Id]);
        Assert.Equal([tracks[0].Id, tracks[2].Id], player.RecentlyPlayed.Select(p => p.Track.Id));
        Assert.Contains(PlayerChange.Queue, changes);
        return Task.CompletedTask;
    });

    [Fact]
    public void RemovingAnUnknownSongChangesNothing() => OnMain(() =>
    {
        var (player, _) = WithHistory();
        var changes = new List<PlayerChange>();
        player.AddChangeHandler(changes.Add);
        player.RemoveFromHistory(["youtubeMusic:nope"]);
        Assert.Equal(3, player.RecentlyPlayed.Count);
        Assert.Empty(changes);
        return Task.CompletedTask;
    });

    [Fact]
    public void ClearHistoryEmptiesItAndMergeBringsItBack() => OnMain(() =>
    {
        var (player, tracks) = WithHistory();
        var before = player.RecentlyPlayed.ToList();
        player.ClearHistory();
        Assert.Empty(player.RecentlyPlayed);
        player.MergeHistory(before);
        Assert.Equal(tracks.Select(t => t.Id), player.RecentlyPlayed.Select(p => p.Track.Id));
        return Task.CompletedTask;
    });
}
