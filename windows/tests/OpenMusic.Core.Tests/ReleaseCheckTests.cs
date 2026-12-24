using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Previous in a shuffled playlist that repeats: it leads to the song heard before, whatever the queue mixes for the
/// next round.</summary>
public class ReleaseCheckTests
{
    private static readonly PlaybackContext List = new(PlaybackContextKind.Playlist, "Late Night", "PL1", ProviderId.YouTubeMusic);

    private static (PlayerController Player, FakeEngine Engine, List<PlayerController.LoadFailure> Ahead) Make()
    {
        var youtube = new FakeProvider();
        var player = new PlayerController(new ManualScheduler()) { Autoplay = false };
        player.Register(youtube);
        var ahead = new List<PlayerController.LoadFailure>();
        player.OnPassedOver = ahead.Add;
        return (player, youtube.Engine, ahead);
    }

    private static async Task Playing(PlayerController player, string id) =>
        Assert.True(await WaitUntil(() => player.Current?.Id == id && player.State == PlaybackState.Playing, 3), $"{player.Current?.Id} {player.State} instead of {id}");

    /// <summary>Shuffle turned on near the end, then the last song: Previous goes to the one just heard.</summary>
    [Fact]
    public void PreviousInTheLastSongOfAShuffledPlaylistGoesToTheOneJustHeard() => OnMain(async () =>
    {
        var (player, engine, _) = Make();
        var songs = MakeTracks(12);
        player.Play(songs, 9, context: List);
        await Playing(player, songs[9].Id);
        player.RepeatMode = RepeatMode.All;
        engine.Finish();
        await Playing(player, songs[10].Id);
        player.Shuffle = true;
        engine.Finish();
        await Playing(player, songs[11].Id);
        player.Previous();
        await Playing(player, songs[10].Id);
    });

    /// <summary>The rest of the list can't be opened: the songs before the current one stay where they are.</summary>
    [Fact]
    public void PreviousStaysRightWhenTheRestIsPassedOver() => OnMain(async () =>
    {
        var (player, engine, ahead) = Make();
        var songs = MakeTracks(12);
        engine.UnpreparableIds.UnionWith(songs.Skip(10).Select(s => s.Id));
        engine.FailingIds.UnionWith(songs.Skip(10).Select(s => s.Id));
        player.Play(songs, 7, context: List);
        await Playing(player, songs[7].Id);
        player.RepeatMode = RepeatMode.All;
        engine.Finish();
        await Playing(player, songs[8].Id);
        engine.Finish();
        await Playing(player, songs[9].Id);
        player.Shuffle = true;
        Assert.True(await WaitUntil(() => ahead.Count == 2, 3), $"{ahead.Count}");
        player.Previous();
        await Playing(player, songs[8].Id);
    });
}
