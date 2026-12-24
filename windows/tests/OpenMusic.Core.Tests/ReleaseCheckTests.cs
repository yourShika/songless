using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>What the last look before a release found: Previous in a shuffled playlist that repeats, a song the engine went
/// into without a connection, and the song that another version is looked for with.</summary>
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

    /// <summary>Flow or gapless is in the next song already when the connection goes: it goes on.</summary>
    [Fact]
    public void ASongTheEngineWentIntoGoesOnWithoutAConnection() => OnMain(async () =>
    {
        var (player, engine, _) = Make();
        var songs = MakeTracks(3);
        player.Play(songs);
        await Playing(player, songs[0].Id);
        player.IsOnline = () => false;
        player.StaysOffline = () => true;
        engine.HandOff(at: 5);
        await player.SettleAsync();
        await Playing(player, songs[1].Id);
        // The one after it can't be reached.
        player.Next();
        await player.SettleAsync();
        Assert.NotEqual(PlaybackState.Playing, player.State);
    });

    /// <summary>Somebody's slowed upload plays: another version is looked for with the song, not with what the upload says.</summary>
    [Fact]
    public void AnotherVersionIsLookedForWithTheSongItself() => OnMain(async () =>
    {
        var (player, _, _) = Make();
        var song = new Track { ProviderID = "s1", Provider = ProviderId.Spotify, Title = "Some Song", Artists = [new ArtistRef(null, "Artist")], Duration = 200 };
        var slowed = MakeTracks(1)[0] with { Title = "Some Song (Slowed)", Artists = [new ArtistRef(null, "Fan Uploads")], Duration = 240 };
        player.PlaysElsewhere = t => t.Provider == ProviderId.Spotify;
        player.Substitute = (t, _) => Task.FromResult<Track?>(StandIns.StandIn(slowed, t));
        player.Play([song]);
        await Playing(player, slowed.Id);
        Assert.Equal(("Artist", 200d), (player.SongFor(player.Current!).Artists.Single().Name, player.SongFor(player.Current!).Duration));
        Assert.Equal(song.Id, player.SongFor(song).Id);
    });
}
