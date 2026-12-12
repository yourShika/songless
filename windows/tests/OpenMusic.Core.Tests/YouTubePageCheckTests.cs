using System.Text.Json.Nodes;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>An empty page from one Songless can't read. The same cases as the iPhone's YouTubePageCheckTests.</summary>
[Collection("YouTubePageCheck")]
public class YouTubePageCheckTests : IDisposable
{
    private readonly List<string> _log = [];
    private int _told;

    public YouTubePageCheckTests()
    {
        YouTubePageCheck.Reset();
        YouTubePageCheck.Log = _log.Add;
        YouTubePageCheck.OnChange = () => _told++;
    }

    public void Dispose()
    {
        YouTubePageCheck.Log = null;
        YouTubePageCheck.OnChange = null;
        YouTubePageCheck.Reset();
    }

    private static JsonObject O(string key, JsonNode? value) => new() { [key] = value };

    private static JsonObject Page(string block, int entries)
    {
        var list = new JsonArray();
        for (var i = 0; i < entries; i++) list.Add((JsonNode)O("lockupViewModel", new JsonObject { ["title"] = "secret", ["videoId"] = $"v{i}" }));
        var tab = new JsonObject
        {
            ["endpoint"] = O("browseId", "FEmusic_home"),
            ["content"] = O("sectionListRenderer", O("contents", new JsonArray(O(block, O("contents", list))))),
        };
        return new JsonObject
        {
            // Ids beside the list: they don't count as its contents.
            ["responseContext"] = O("serviceTrackingParams", new JsonArray(O("browseId", "x1"), O("browseId", "x2"), O("browseId", "x3"))),
            ["header"] = O("musicDetailHeaderRenderer", O("menu", new JsonArray(O("playlistId", "h1"), O("videoId", "h2"), O("browseId", "h3")))),
            ["contents"] = O("singleColumnBrowseResultsRenderer", O("tabs", new JsonArray(O("tabRenderer", tab)))),
        };
    }

    [Fact]
    public void ContentNothingWasReadFromIsAChange()
    {
        Assert.True(YouTubePageCheck.IsUnreadable(Page("musicNovelShelfRenderer", 4), 0, "home"));
        Assert.Equal(["youtube: home: 4 entries, none readable; blocks: musicNovelShelfRenderer"], _log);
        // Known around, unknown inside: the entry's name is the interesting one. Never what is in it.
        Assert.True(YouTubePageCheck.IsUnreadable(Page("musicShelfRenderer", 3), 0, "home"));
        Assert.Equal("youtube: home: 3 entries, none readable; blocks: lockupViewModel", _log[^1]);
        Assert.DoesNotContain(_log, l => l.Contains("secret", StringComparison.Ordinal));
        // Each line once.
        Assert.True(YouTubePageCheck.IsUnreadable(Page("musicShelfRenderer", 3), 0, "home"));
        Assert.Equal(2, _log.Count);
    }

    [Fact]
    public void AnEmptyPageIsEmpty()
    {
        Assert.False(YouTubePageCheck.IsUnreadable(Page("musicShelfRenderer", 0), 0, "library"));
        Assert.False(YouTubePageCheck.IsUnreadable(Page("messageRenderer", 2), 0, "library"));
        Assert.False(YouTubePageCheck.IsUnreadable([], 0, "library"));
        Assert.Empty(_log);
    }

    [Fact]
    public void ASkippedBlockIsOnlyLogged()
    {
        Assert.False(YouTubePageCheck.IsUnreadable(Page("musicNovelShelfRenderer", 4), 12, "home"));
        Assert.Equal(["youtube: home: skipped a block Songless doesn't know: musicNovelShelfRenderer"], _log);
        Assert.False(YouTubePageCheck.IsUnreadable(Page("musicNovelShelfRenderer", 2), 12, "explore"));
        Assert.Single(_log);
    }

    [Theory]
    [InlineData(100, 100, 100, false)]
    [InlineData(100, 100, 130, false)] // some removed or private videos
    [InlineData(100, 100, 500, true)] // the second page wasn't found
    [InlineData(100, 2900, 3000, false)]
    [InlineData(40, 340, 500, false)] // a short last page is an end
    public void APlaylistThatStopsAfterAFullPageEndedEarly(int onPage, int loaded, int total, bool early) =>
        Assert.Equal(early, YouTubePageCheck.EndedEarly(onPage, loaded, total));

    [Fact]
    public void TellsOncePerRun()
    {
        YouTubePageCheck.NoteEnd(50, 250, 250);
        Assert.Empty(_log);
        YouTubePageCheck.NoteEnd(40, 240, 250);
        Assert.Equal(["youtube: playlist: 240 of 250 songs came"], _log);
        Assert.Equal(0, _told);
        YouTubePageCheck.NoteEnd(100, 100, 500);
        YouTubePageCheck.NoteEnd(100, 100, 600);
        Assert.Equal(1, _told);
        Assert.Equal(3, _log.Count);
    }
}

/// <summary>The same cases as the iPhone's SignInAnswerTests.</summary>
public class SignInAnswerTests
{
    [Theory]
    [InlineData("""{"responseContext":{"mainAppWebResponseContext":{"loggedOut":true}}}""", true)]
    [InlineData("""{"responseContext":{"mainAppWebResponseContext":{"loggedOut":false}}}""", false)]
    [InlineData("""{"responseContext":{"serviceTrackingParams":[{"service":"GFEEDBACK","params":[{"key":"logged_in","value":"0"}]}]}}""", true)]
    [InlineData("""{"responseContext":{"serviceTrackingParams":[{"service":"CSI","params":[{"key":"c","value":"x"}]},{"service":"GFEEDBACK","params":[{"key":"logged_in","value":"1"}]}]}}""", false)]
    [InlineData("""{"responseContext":{}}""", false)]
    [InlineData("""{"actions":[]}""", false)]
    public void OnlyAClearAnswerIsASignOut(string json, bool signedOut) =>
        Assert.Equal(signedOut, SignInAnswer.SaysSignedOut((JsonObject)JsonNode.Parse(json)!));
}

public class HubHostRetryTests
{
    [Fact]
    public void ThreeMoreTriesThenByHand()
    {
        Assert.Equal([5, 30, 120], Enumerable.Range(1, 3).Select(n => HubHostRetry.DelayAfter(n)!.Value.TotalSeconds));
        Assert.Null(HubHostRetry.DelayAfter(4));
        Assert.Null(HubHostRetry.DelayAfter(0));
    }
}
