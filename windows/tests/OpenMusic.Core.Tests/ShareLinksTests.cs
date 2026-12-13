using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>Share Links and Other Versions, with the cases both apps read (<c>share-links.json</c>,
/// <c>song-versions.json</c>; ShareLinksTests.swift).</summary>
public class ShareLinksTests
{
    private static JsonObject Cases(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", name + ".json")))!.AsObject();

    private static IEnumerable<JsonObject> List(JsonObject cases, string key) => cases[key]!.AsArray().Select(n => n!.AsObject());

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    [Fact]
    public void SonglessLinks()
    {
        var all = Cases("share-links");
        foreach (var item in List(all, "songless"))
        {
            var link = ShareLinks.Songless(new Uri(Text(item["page"])), Text(item["words"]));
            Assert.Equal(Text(item["link"]), link);
            var open = Assert.IsType<SonglessCommand.Open>(SonglessCommand.Parse(new Uri(link)));
            Assert.Equal(ServiceLink.Parse(Text(item["page"])), open.Link);
            Assert.True(open.Play);
            Assert.Equal(Text(item["words"]), open.Words);
        }
        foreach (var link in all["notPlaying"]!.AsArray())
            Assert.False(SonglessCommand.Parse(new Uri(Text(link))) is SonglessCommand.Open { Play: true }, Text(link));
    }

    [Fact]
    public void AllLinksAsText()
    {
        foreach (var item in List(Cases("share-links"), "text"))
        {
            var links = item["links"]!.AsArray().Select(l => new ShareLinks.Link(ProviderIdExtensions.Parse(Text(l![0]))!.Value, new Uri(Text(l[1])), l[2]!.GetValue<bool>()));
            Assert.Equal(item["lines"]!.AsArray().Select(Text), ShareLinks.Text(Text(item["title"]), links, item["songless"]?.GetValue<string>(), Text(item["unsure"])).Split('\n'));
        }
    }

    [Fact]
    public void AlbumsElsewhere()
    {
        static Album Album(JsonNode list, string id) => new()
        {
            ProviderID = id, Provider = ProviderId.Spotify, Title = Text(list[0]), Artists = [new ArtistRef(null, Text(list[1]))], TrackCount = list[2]?.GetValue<int>(),
        };
        foreach (var item in List(Cases("share-links"), "albums"))
        {
            var candidates = item["candidates"]!.AsArray().Select((c, i) => Album(c!, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var found = ShareLinks.Find(candidates, Album(item["album"]!, "a"), null);
            Assert.Equal(item["found"]?.GetValue<int>().ToString(System.Globalization.CultureInfo.InvariantCulture), found?.Album.ProviderID);
            Assert.Equal(item["sure"]!.GetValue<bool>(), found?.IsSure ?? false);
        }
    }

    private static Track Track(JsonNode list, ProviderId service) => new()
    {
        ProviderID = Text(list[0]), Provider = service, Title = Text(list[1]), Duration = list[3]!.GetValue<int>(),
        Artists = [.. Text(list[2]).Split(", ").Select(a => new ArtistRef(null, a))],
    };

    [Fact]
    public void VersionsInGroups()
    {
        ProviderId[] services = [ProviderId.YouTubeMusic, ProviderId.Spotify, ProviderId.SoundCloud];
        var all = Cases("song-versions");
        static string Show(IEnumerable<(string Group, IEnumerable<string> Ids)> groups) => string.Join("; ", groups.Select(g => $"{g.Group}: {string.Join(' ', g.Ids)}"));
        foreach (var item in List(all, "cases"))
        {
            var hits = item["hits"]!.AsArray().Select((list, i) => (IReadOnlyList<Track>)[.. list!.AsArray().Select(h => Track(h!, services[i]))]).ToList();
            var sections = SongVersions.Sections(hits, Track(item["song"]!, ProviderId.YouTubeMusic));
            var want = item["groups"]!.AsObject().OrderBy(g => Enum.Parse<SongVersions.Group>(g.Key, ignoreCase: true)).Select(g => (g.Key, g.Value!.AsArray().Select(Text)));
            Assert.Equal(Text(item["name"]) + " " + Show(want), Text(item["name"]) + " " + Show(sections.Select(s => (s.Group.ToString().ToLowerInvariant(), s.Tracks.Select(t => t.ProviderID)))));
        }
        foreach (var item in List(all, "queries"))
            Assert.Equal(Text(item["query"]), SongVersions.Query(Track(item["song"]!, ProviderId.Spotify),
                item["more"] is { } more ? Enum.Parse<SongVersions.Group>(Text(more), ignoreCase: true) : null));
    }

    [Fact]
    public void WebPages()
    {
        static Track Song(ProviderId service, params (string, string)[] extra) =>
            new() { ProviderID = "id1", Provider = service, Title = "T", Artists = [], Extra = extra.ToDictionary(e => e.Item1, e => e.Item2) };
        Assert.Null(WebLinks.For(MediaItem.Of(Song(ProviderId.SoundCloud))));
        Assert.Equal("https://soundcloud.com/a/b", WebLinks.For(MediaItem.Of(Song(ProviderId.SoundCloud, ("webURL", "https://soundcloud.com/a/b"))))!.AbsoluteUri);
        // A stand-in shares its original.
        Assert.Equal("https://open.spotify.com/track/sp1", WebLinks.For(MediaItem.Of(Song(ProviderId.YouTubeMusic, ("substituteFor", "spotify:sp1"))))!.AbsoluteUri);
        Assert.Equal("https://music.youtube.com/watch?v=id1", WebLinks.For(MediaItem.Of(Song(ProviderId.YouTubeMusic)))!.AbsoluteUri);
        Assert.Null(WebLinks.For(MediaItem.Of(new Playlist { ProviderID = "category:x", Provider = ProviderId.YouTubeMusic, Title = "Focus" })));
    }

    /// <summary>Copy Link passes on the song that was chosen, also while SoundCloud's copy of it plays or is the download;
    /// Links for All Services still finds the copy itself.</summary>
    [Fact]
    public void StandInsShareTheSongTheyStandInFor()
    {
        static Track Song(ProviderId service, string id, string? page = null) => new()
        {
            ProviderID = id, Provider = service, Title = "T", Artists = [new ArtistRef(null, "A")],
            Extra = page is null ? [] : new Dictionary<string, string> { ["webURL"] = page },
        };
        static string? Page(Track track) => WebLinks.For(MediaItem.Of(track))?.AbsoluteUri;

        var copy = Song(ProviderId.SoundCloud, "9", "https://soundcloud.com/a/copy");
        var youtube = Song(ProviderId.YouTubeMusic, "yt1");
        var spotify = Song(ProviderId.Spotify, "sp1");
        Assert.Equal("https://music.youtube.com/watch?v=yt1", Page(SoundCloudStandIn.Mark(copy, youtube)));
        Assert.Equal("https://open.spotify.com/track/sp1", Page(SoundCloudStandIn.Mark(copy, spotify)));
        Assert.Equal("https://music.youtube.com/watch?v=yt1", WebLinks.OfPlaying(SoundCloudStandIn.Mark(copy, youtube))?.AbsoluteUri);
        // SoundCloud's page is a name: the stand-in only has the original's, not its own.
        Assert.Null(Page(WebLinks.AsItself(SoundCloudStandIn.Mark(copy, youtube))));

        // The download of a song whose audio is another service's.
        DownloadedSong Saved(Track track, Track source) => new() { Track = track, Source = source, File = "f.m4a", Bytes = 1, Date = DateTimeOffset.UnixEpoch };
        Assert.Equal("https://open.spotify.com/track/sp1", Page(Saved(spotify, copy).PlayableTrack));
        Assert.Equal("https://soundcloud.com/a/copy", Page(Saved(copy, youtube).PlayableTrack));

        // YouTube Music's copy of a SoundCloud song: the page stays SoundCloud's; what is heard is YouTube Music's.
        var stand = youtube with { Extra = WebLinks.SharedAs(copy, new() { ["substituteFor"] = copy.Id, ["substituteFrom"] = "soundcloud" }) };
        Assert.Equal("https://soundcloud.com/a/copy", Page(stand));
        Assert.Equal("https://music.youtube.com/watch?v=yt1", Page(WebLinks.AsItself(stand)));
        Assert.Equal("https://music.youtube.com/watch?v=yt1", WebLinks.OfPlaying(stand)?.AbsoluteUri);
        // A song that stands in for nobody is left as it is.
        Assert.Equal("https://soundcloud.com/a/copy", Page(WebLinks.AsItself(copy)));
    }
}
