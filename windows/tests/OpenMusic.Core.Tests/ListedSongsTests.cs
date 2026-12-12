using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>Looking up the songs of a text or a screenshot with Convert Playlist's session.</summary>
public class ListedSongsTests
{
    private static Track Song(string id, string title, string artist, ProviderId provider) => new()
    {
        ProviderID = id, Provider = provider, Title = title, Artists = [new ArtistRef(null, artist)], Duration = 200,
    };

    private static FakeProvider Service(ProviderId id, params Track[] songs) => new(id) { SearchResult = new SearchResults { Tracks = songs } };

    private static ConvertSession Session(IReadOnlyList<PlaylistFileEntry> entries, FakeProvider target, ConvertMemory memory, params IMusicProvider[] others) =>
        new("List", "list", [.. entries.Select(e => ListedSongs.Of(e, target.Id))], target, memory, new ConvertJobs(null)) { Others = others };

    [Fact]
    public async Task SongsAreSearchedOnTheirOwnServiceThenTheTargetThenTheOthers()
    {
        var youTube = Service(ProviderId.YouTubeMusic, Song("y1", "Paper Moon", "Blue Foxes", ProviderId.YouTubeMusic));
        var spotify = Service(ProviderId.Spotify, Song("s1", "Regen", "Anna", ProviderId.Spotify), Song("s2", "Paper Moon", "Blue Foxes", ProviderId.Spotify), Song("s3", "Paper Moon", "Blue Foxes", ProviderId.Spotify));
        var session = Session(
        [
            new() { Artist = "Blue Foxes", Title = "Paper Moon" },
            new() { Artist = "Anna", Title = "Regen" },
            new() { Artist = "Blue Foxes", Title = "Paper Moon", Link = "https://open.spotify.com/track/s3" },
            new() { Artist = "Nobody", Title = "Elsewhere" },
        ], youTube, new ConvertMemory(null), youTube, spotify);
        Assert.True(session.IsList);

        await session.MatchAsync();

        Assert.Equal(["y1", "s1", "s3", null], session.Rows.Select(r => r.Choice?.ProviderID));
        Assert.Equal(SongMatching.Confidence.Confident, session.Rows[2].Confidence);
        Assert.Equal(SongMatching.Confidence.NotFound, session.Rows[3].Confidence);
        // A YouTube Music playlist holds only the first; a Songless one all three.
        Assert.Single(session.Included);
        session.SaveAsMix = true;
        Assert.Equal(3, session.Included.Count);
    }

    [Fact]
    public async Task ALinkAloneIsOpenedOnItsServiceOnly()
    {
        var youTube = Service(ProviderId.YouTubeMusic);
        var session = Session([new() { Link = "https://open.spotify.com/track/s3" }], youTube, new ConvertMemory(null), Service(ProviderId.Spotify));
        await session.MatchAsync();
        // The fake can't open songs by link: that failed, and nothing was searched for.
        Assert.True(session.Rows[0].Failed);
        Assert.Equal(0, youTube.Searches);
    }

    [Fact]
    public async Task ChoicesAreRememberedByArtistAndTitle()
    {
        var youTube = Service(ProviderId.YouTubeMusic, Song("y1", "Paper Moon", "Blue Foxes", ProviderId.YouTubeMusic));
        var memory = new ConvertMemory(null);
        var first = Session([new() { Artist = "Blue Foxes", Title = "Paper Moon" }], youTube, memory);
        first.Choose(first.Rows[0], Song("mine", "Paper Moon (Live)", "Blue Foxes", ProviderId.YouTubeMusic));
        first.Remember();
        var again = Session([new() { Artist = "blue foxes", Title = "PAPER MOON" }], youTube, memory);
        await again.MatchAsync();
        Assert.Equal("mine", again.Rows[0].Choice?.ProviderID);
        Assert.Equal(0, youTube.Searches);
    }
}
