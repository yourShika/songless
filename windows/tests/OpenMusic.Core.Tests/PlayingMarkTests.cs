using System.Text.Json;
using System.Text.Json.Nodes;
using static OpenMusic.Core.Tests.T;

namespace OpenMusic.Core.Tests;

/// <summary>Which list marks the song that plays (<see cref="PlaybackContext.Marks"/>): the one it was started from. The
/// cases are the <c>sources</c> of Tests/SonglessLogicTests/Fixtures/queue-order.json, which the iPhone runs too.</summary>
public class PlayingMarkTests
{
    private static readonly PlaybackContext Mix = new(PlaybackContextKind.Playlist, "Mix", "mix:1");
    private static readonly PlaybackContext Search = new(PlaybackContextKind.Search, "love");

    [Fact]
    public void TheSharedCases()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "queue-order.json")))!["sources"]!.AsArray();
        Assert.Equal(12, cases.Count);
        foreach (var c in cases)
        {
            var (playing, page) = (c!["playing"].Deserialize<PlaybackContext>(), c["page"].Deserialize<PlaybackContext>());
            Assert.True(PlaybackContext.Marks(playing, page) == c["marks"]!.GetValue<bool>(), c["name"]!.GetValue<string>());
        }
    }

    [Fact]
    public void ARowIsTheSongThatWasChosen()
    {
        var song = MakeTracks(2)[0];
        var other = MakeTracks(2)[1];
        var entry = new QueueEntry(song, context: Mix);
        Assert.True(entry.IsRow(song, Mix));
        Assert.True(entry.IsRow(song, null));
        Assert.False(entry.IsRow(other, Mix));
        Assert.False(entry.IsRow(song, Search));
        // A copy that plays for it is still that row, on both sides.
        var copy = other with { ProviderID = "copy", Provider = ProviderId.SoundCloud, Extra = new Dictionary<string, string> { ["substituteFor"] = song.Id } };
        Assert.True((entry with { Track = copy }).IsRow(song, Mix));
        Assert.True(entry.IsRow(copy, Mix));
        Assert.False((entry with { Track = copy }).IsRow(other, Mix));
    }

    [Fact]
    public void TheSameSongFromAnotherListIsToldAtOnce()
    {
        var player = new PlayerController(new ManualScheduler()) { Autoplay = false };
        player.Register(new FakeProvider());
        var songs = MakeTracks(3);
        player.Play(songs, startAt: 1, context: Search);
        Assert.False(player.CurrentEntry!.IsRow(songs[1], Mix));

        var told = new List<PlaybackContext?>();
        var raised = new List<PlaybackContext?>();
        player.AddChangeHandler(change => { if (change == PlayerChange.Track) told.Add(player.CurrentContext); });
        player.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PlayerController.Current)) raised.Add(player.CurrentContext); };
        player.Play(songs, startAt: 1, context: Mix);
        Assert.Contains(Mix, told);
        Assert.Contains(Mix, raised);
        Assert.True(player.CurrentEntry!.IsRow(songs[1], Mix));

        // Songs added by themselves play from nowhere, a whole album from itself.
        var album = new PlaybackContext(PlaybackContextKind.Album, "Album", "a1", ProviderId.Spotify);
        player.PlayNext([songs[2]]);
        player.Next();
        Assert.False(player.CurrentEntry!.IsRow(songs[2], Mix));
        Assert.True(player.CurrentEntry.IsRow(songs[2], null));
        player.PlayNext([songs[0]], album);
        player.Next();
        Assert.True(player.CurrentEntry!.IsRow(songs[0], album));
        Assert.False(player.CurrentEntry.IsRow(songs[0], Mix));
    }
}
