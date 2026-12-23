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

    private static JsonObject Endpoint(string id, string type) =>
        O("browseEndpoint", new JsonObject { ["browseId"] = id, ["browseEndpointContextSupportedConfigs"] = O("browseEndpointContextMusicConfig", O("pageType", type)) });

    private static JsonObject Rows(string key, int count, Func<int, JsonObject> row) =>
        O("contents", O("sectionListRenderer", O("contents", new JsonArray(O("musicShelfRenderer",
            O("contents", new JsonArray(Enumerable.Range(0, count).Select(i => (JsonNode)O(key, row(i))).ToArray())))))));

    private static JsonObject Run(string text, JsonObject endpoint) => new() { ["text"] = text, ["navigationEndpoint"] = endpoint };

    /// <summary>A song as YouTube sends it: one row links to several things.</summary>
    private static JsonObject Song(int i) => new()
    {
        ["playlistItemData"] = O("videoId", $"v{i}"),
        ["flexColumns"] = new JsonArray(
            O("column", O("text", O("runs", new JsonArray(Run("Title", O("watchEndpoint", new JsonObject { ["videoId"] = $"v{i}", ["playlistId"] = "PL" })))))),
            O("column", O("text", O("runs", new JsonArray(Run("Artist", Endpoint("UC1", "MUSIC_PAGE_TYPE_ARTIST")), Run("Album", Endpoint("MPRE1", "MUSIC_PAGE_TYPE_ALBUM"))))))),
        ["menu"] = O("menuRenderer", O("items", new JsonArray(O("menuNavigationItemRenderer", O("navigationEndpoint", O("watchEndpoint", O("videoId", $"v{i}"))))))),
    };

    private static JsonObject Episode(int i) => new()
    {
        ["title"] = O("runs", new JsonArray(Run("Title", Endpoint($"MPED{i}", "MUSIC_PAGE_TYPE_NON_MUSIC_AUDIO_TRACK_PAGE")))),
        ["subtitle"] = O("runs", new JsonArray(Run("Show", Endpoint($"MPSP{i}", "MUSIC_PAGE_TYPE_PODCAST_SHOW_DETAIL_PAGE")))),
        ["onTap"] = O("watchEndpoint", new JsonObject
        {
            ["videoId"] = $"e{i}",
            ["watchEndpointMusicSupportedConfigs"] = O("watchEndpointMusicConfig", O("musicVideoType", "MUSIC_VIDEO_TYPE_PODCAST_EPISODE")),
        }),
    };

    [Fact]
    public void WhatIsSkippedOnPurposeIsNoChange()
    {
        foreach (var count in new[] { 1, 20 })
        {
            foreach (var row in new[] { "musicMultiRowListItemRenderer", "musicResponsiveListItemRenderer", "lockupViewModel" })
                Assert.False(YouTubePageCheck.IsUnreadable(Rows(row, count, Episode), 0, "playlist"));
        }
        // A podcast show, an audiobook and a listener's channel.
        foreach (var (id, type) in new[] { ("MPSP", "MUSIC_PAGE_TYPE_PODCAST_SHOW_DETAIL_PAGE"), ("B", "MUSIC_PAGE_TYPE_AUDIOBOOK"), ("UC", "MUSIC_PAGE_TYPE_USER_CHANNEL") })
            Assert.False(YouTubePageCheck.IsUnreadable(Rows("musicResponsiveListItemRenderer", 5, i => O("navigationEndpoint", Endpoint($"{id}{i}", type))), 0, "library"));
        Assert.Empty(_log);
    }

    /// <summary>One row links to a song, its artist and its album: still one entry.</summary>
    [Fact]
    public void AnEntryCountsOnce()
    {
        Assert.Equal(1, YouTubePageCheck.Contents(Rows("lockupViewModel", 1, Song)).Entries);
        Assert.False(YouTubePageCheck.IsUnreadable(Rows("lockupViewModel", 1, Song), 0, "search"));
        Assert.True(YouTubePageCheck.IsUnreadable(Rows("lockupViewModel", 3, Song), 0, "search"));
        // A song someone uploaded themselves links to their channel, and is a song.
        var upload = Song(0);
        upload["byline"] = Endpoint("UC2", "MUSIC_PAGE_TYPE_USER_CHANNEL");
        Assert.Equal(1, YouTubePageCheck.Contents(Rows("lockupViewModel", 1, _ => upload)).Entries);
        // Entries wrapped once more, in a block that is new too.
        var wrapped = O("contents", O("richGridRenderer", O("contents", new JsonArray(
            Enumerable.Range(0, 4).Select(i => (JsonNode)O("richItemRenderer", O("content", O("lockupViewModel", Song(i))))).ToArray()))));
        Assert.Equal(4, YouTubePageCheck.Contents(wrapped).Entries);
    }

    [Theory]
    [InlineData(1, 100, 100, 100, false)]
    [InlineData(1, 100, 100, 130, false)] // some removed or private videos
    [InlineData(1, 100, 100, 416, true)] // the second page wasn't found
    [InlineData(2, 100, 200, 416, true)] // nor the third
    [InlineData(2, 40, 140, 416, false)] // a short last page is an end
    [InlineData(3, 97, 297, 416, false)] // both kinds of page led on before: YouTube's own end
    [InlineData(3, 98, 298, 416, false)]
    [InlineData(29, 100, 2900, 3000, false)]
    public void APlaylistThatStopsAfterAFullPageEndedEarly(int page, int onPage, int loaded, int total, bool early) =>
        Assert.Equal(early, YouTubePageCheck.EndedEarly(page, onPage, loaded, total));

    /// <summary>A page after the first: songs, then whatever leads on.</summary>
    private static JsonObject NextPage(params JsonObject[] last) => O("onResponseReceivedActions", new JsonArray(O("appendContinuationItemsAction",
        O("continuationItems", new JsonArray([O("musicResponsiveListItemRenderer", Song(0)), .. last])))));

    [Fact]
    public void AnEndNamesWhatLeadsOnButNeverItsToken()
    {
        Assert.Empty(YouTubePageCheck.Continuations(NextPage()));
        Assert.Empty(YouTubePageCheck.Continuations([]));
        Assert.Equal(["continuationItems.continuationItemRenderer.continuationEndpoint.browseNextCommand.token"], YouTubePageCheck.Continuations(
            NextPage(O("continuationItemRenderer", O("continuationEndpoint", O("browseNextCommand", O("token", "secret")))))));
        // The token's name is new too.
        Assert.Equal(["onResponseReceivedActions.appendContinuationItemsAction.continuationItems.continuationItemRenderer"], YouTubePageCheck.Continuations(
            NextPage(O("continuationItemRenderer", O("cursor", "secret")))));
        // Beside the list, under a key that is an id.
        var beside = NextPage();
        beside["continuationContents"] = O("v1", O("continuations", new JsonArray(O("nextContinuationData", O("continuation", "secret")))));
        Assert.Equal(["continuationContents.?.continuations.nextContinuationData.continuation"], YouTubePageCheck.Continuations(beside));
    }

    [Fact]
    public void AnEndOnALaterPageIsOnlyLogged()
    {
        YouTubePageCheck.NoteEnd(3, 97, 297, 416, NextPage());
        YouTubePageCheck.NoteEnd(3, 98, 298, 416, NextPage(O("continuationItemRenderer", O("cursor", "secret"))));
        Assert.Equal(0, _told);
        Assert.Equal(
        [
            "youtube: playlist: 297 of 416 songs came; ended on page 3 (97 songs), no continuation left",
            "youtube: playlist: 298 of 416 songs came; ended on page 3 (98 songs), continuation not read: " +
            "onResponseReceivedActions.appendContinuationItemsAction.continuationItems.continuationItemRenderer",
        ], _log);
        YouTubePageCheck.NoteEnd(2, 100, 200, 416, NextPage());
        Assert.Equal(1, _told);
    }

    /// <summary>A last page with nothing but the entry for the next one, or with nothing at all, is no change.</summary>
    [Fact]
    public void ALastPageWithoutSongsIsEmpty()
    {
        var next = O("continuationItemRenderer", O("continuationEndpoint", O("continuationCommand", O("token", "t"))));
        foreach (var items in new[] { new JsonArray(), new JsonArray(next) })
        {
            var page = O("onResponseReceivedActions", new JsonArray(O("appendContinuationItemsAction", O("continuationItems", items))));
            Assert.False(YouTubePageCheck.IsUnreadable(page, 0, "playlist, next page"));
        }
        Assert.Empty(_log);
        YouTubePageCheck.NoteEnd(2, 0, 100, 416, []);
        Assert.Equal(0, _told);
    }

    [Fact]
    public void AMergedPageTellsOnlyAboutAChange()
    {
        YouTubePageCheck.TellIf(null);
        YouTubePageCheck.TellIf(ProviderException.Network("offline"));
        Assert.Equal(0, _told);
        YouTubePageCheck.TellIf(new YouTubeChangedException());
        Assert.Equal(1, _told);
    }

    [Fact]
    public void TellsOncePerRun()
    {
        YouTubePageCheck.NoteEnd(3, 50, 250, 250, []);
        Assert.Empty(_log);
        YouTubePageCheck.NoteEnd(3, 40, 240, 250, []);
        Assert.Equal(["youtube: playlist: 240 of 250 songs came; ended on page 3 (40 songs), no continuation left"], _log);
        Assert.Equal(0, _told);
        YouTubePageCheck.NoteEnd(1, 100, 100, 500, []);
        YouTubePageCheck.NoteEnd(1, 100, 100, 600, []);
        YouTubePageCheck.TellIf(new YouTubeChangedException());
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
