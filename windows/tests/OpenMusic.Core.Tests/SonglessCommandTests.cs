using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>The songless:// commands for automations (the ones from before are in ParityTests).</summary>
public class SonglessCommandTests
{
    private static SonglessCommand? Parse(string rest) => SonglessCommand.Parse(new Uri("songless://" + rest));

    [Fact]
    public void AutomationCommandsParse()
    {
        Assert.Equal(new SonglessCommand.Sleep(30), Parse("sleep?minutes=30"));
        Assert.Equal(new SonglessCommand.Sleep(0), Parse("sleep?minutes=0"));
        Assert.Equal(new SonglessCommand.Sleep(0), Parse("sleep?minutes=off"));
        Assert.Equal(new SonglessCommand.Sleep(null, EndOfSong: true), Parse("sleep?minutes=end"));
        Assert.Equal(new SonglessCommand.Sleep(null), Parse("sleep"));
        Assert.Equal(new SonglessCommand.PlayLiked(true), Parse("liked?shuffle=1"));
        Assert.Equal(new SonglessCommand.PlayLiked(false), Parse("liked"));
        Assert.Equal(new SonglessCommand.PlayDownloads(true), Parse("downloads?shuffle=1"));
        Assert.Equal(new SonglessCommand.Radio(), Parse("radio"));
        Assert.Equal(new SonglessCommand.Control(SonglessCommand.Transport.Play), Parse("resume"));
        Assert.Equal(new SonglessCommand.SetRepeat(RepeatMode.All), Parse("repeat?mode=all"));
        Assert.Equal(new SonglessCommand.SetRepeat(RepeatMode.One), Parse("repeat?mode=One"));
        Assert.Equal(new SonglessCommand.SetRepeat(null), Parse("repeat"));
        Assert.Equal(new SonglessCommand.Search("Daft Punk"), Parse("search?q=Daft+Punk"));
        Assert.Equal(new SonglessCommand.PlaySearch("Blinding Lights"), Parse("play?q=Blinding%20Lights"));
        Assert.Equal(new SonglessCommand.PlayMix("Discover Weekly", SonglessCommand.MixService.Spotify, false), Parse("mix?name=Discover%20Weekly&service=spotify"));
        Assert.Equal(new SonglessCommand.PlayMix("Chill", null, true), Parse("mix?name=Chill&shuffle=1"));
        Assert.Equal(new SonglessCommand.PlayMix("My Mix", SonglessCommand.MixService.YouTubeMusic, false), Parse("mix?name=My%20Mix&service=youtubeMusic"));
    }

    [Theory]
    [InlineData("?on=1", true)]
    [InlineData("?on=true", true)]
    [InlineData("?on=ON", true)]
    [InlineData("?on=0", false)]
    [InlineData("?on=off", false)]
    [InlineData("", null)]
    [InlineData("?on=", null)]
    public void SwitchesAreOnOffOrSwitchOver(string query, bool? on)
    {
        Assert.Equal(new SonglessCommand.SetShuffle(on), Parse("shuffle" + query));
        Assert.Equal(new SonglessCommand.SetFlow(on), Parse("flow" + query));
        Assert.Equal(new SonglessCommand.SetPrivate(on), Parse("private" + query));
    }

    [Theory]
    [InlineData("40", 0.4)]
    [InlineData("40%25", 0.4)]
    [InlineData("12.5", 0.125)]
    [InlineData("0", 0)]
    [InlineData("250", 1)]
    [InlineData("-3", 0)]
    public void VolumeIsAPercentage(string level, double expected) =>
        Assert.Equal(expected, Assert.IsType<SonglessCommand.SetVolume>(Parse("volume?level=" + level)).Level, 6);

    [Theory]
    [InlineData("volume")]
    [InlineData("volume?level=loud")]
    [InlineData("volume?level=NaN")]
    [InlineData("sleep?minutes=-5")]
    [InlineData("sleep?minutes=soon")]
    [InlineData("sleep?minutes=100000")]
    [InlineData("shuffle?on=perhaps")]
    [InlineData("repeat?mode=twice")]
    [InlineData("mix")]
    [InlineData("mix?name=%20")]
    [InlineData("mix?name=Chill&service=tape")]
    [InlineData("search")]
    [InlineData("search?q=%20")]
    public void NonsenseIsNoCommand(string rest) => Assert.Null(Parse(rest));

    [Fact]
    public void PlainPlayStaysPlay()
    {
        Assert.Equal(new SonglessCommand.Control(SonglessCommand.Transport.Play), Parse("play"));
        Assert.Equal(new SonglessCommand.Control(SonglessCommand.Transport.Play), Parse("play?q="));
    }

    [Fact]
    public void OnlyWhatOpensAPageBringsTheWindowUp()
    {
        foreach (var rest in new[] { "toggle", "like", "sleep?minutes=5", "liked", "radio", "volume?level=5", "mix?name=a", "play?q=a", "private?on=1" })
            Assert.True(Parse(rest)!.StaysInBackground, rest);
        foreach (var rest in new[] { "playlist?name=a", "search?q=a", "open?url=https%3A%2F%2Fopen.spotify.com%2Ftrack%2Fabc" })
            Assert.False(Parse(rest)!.StaysInBackground, rest);
    }

    [Fact]
    public void EveryLinkOnTheHelpListIsACommand()
    {
        // "open?url=" waits for a link.
        foreach (var (link, _) in SonglessCommand.Help.Where(h => !h.Link.EndsWith("url=", StringComparison.Ordinal)))
            Assert.NotNull(SonglessCommand.Parse(new Uri(link)));
    }
}
