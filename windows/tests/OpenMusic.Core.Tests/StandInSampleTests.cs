using System.Text.Json;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;

namespace OpenMusic.Core.Tests;

/// <summary>Titles as uploads really have them: whether the one hit there is stands in. The Swift twin is
/// Tests/SonglessLogicTests/StandInSampleTests.swift; both read Fixtures/stand-in-sample.json.</summary>
public class StandInSampleTests
{
    private static JsonElement Pairs => JsonDocument.Parse(T.Fixture("swift/stand-in-sample")).RootElement.GetProperty("pairs");

    public static TheoryData<string> Names => [.. Pairs.EnumerateArray().Select(p => p.GetProperty("name").GetString()!)];

    [Theory]
    [MemberData(nameof(Names))]
    public void TheHitStandsInOrNot(string name)
    {
        var pair = Pairs.EnumerateArray().Single(p => p.GetProperty("name").GetString() == name);
        var song = StandInRulesTests.Read(pair.GetProperty("song"), ProviderId.Spotify);
        var hit = StandInRulesTests.Read(pair.GetProperty("hit"), ProviderId.YouTubeMusic);
        Assert.Equal(pair.GetProperty("same").GetBoolean(), StandInRules.Best([hit], song) is not null);
    }

    private static Track Copy(string id, string title, string channel, string type = "UGC") => new()
    {
        ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = title, Artists = [new ArtistRef(null, channel)], Duration = 200,
        Extra = new Dictionary<string, string> { ["musicVideoType"] = "MUSIC_VIDEO_TYPE_" + type },
    };

    /// <summary>An 8D copy plays, and the listener opens the version picker to get away from it: the song itself comes first.</summary>
    [Fact]
    public void ThePickerPutsTheSongFirstNotWhatIsLikeTheCopyThatPlays()
    {
        var song = new Track { ProviderID = "s", Provider = ProviderId.Spotify, Title = "Some Song", Artists = [new ArtistRef(null, "Artist")], Duration = 200 };
        var edit = Copy("8d", "Some Song (8D Audio)", "Artist");
        var plain = Copy("plain", "Some Song", "Artist", "ATV");
        Assert.Equal(["plain", "8d"], SongMatcher.Choices([edit, plain], OpenMusic.Core.Library.StandIns.StandIn(edit, song)).Select(t => t.ProviderID));
    }
}
