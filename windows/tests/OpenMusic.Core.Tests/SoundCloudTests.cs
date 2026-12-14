using System.Text.Json;
using OpenMusic.Providers.SoundCloud;

namespace OpenMusic.Core.Tests;

/// <summary>SoundCloud's pure parts: request URLs, stream choice, artwork sizes and JSON mapping (no network).</summary>
public class SoundCloudTests
{
    [Fact]
    public void NextHrefKeepsItsOwnQueryAndGetsTheClientId()
    {
        var url = SoundCloudClient.BuildUrl("https://api-v2.soundcloud.com/users/1/track_likes?offset=2024-01-01T00%3A00%3A00.000Z%2C1&limit=50&client_id=old",
            new Dictionary<string, string>(), "new");
        Assert.Equal("https://api-v2.soundcloud.com/users/1/track_likes?offset=2024-01-01T00%3A00%3A00.000Z%2C1&limit=50&client_id=new", url.OriginalString);
        var search = SoundCloudClient.BuildUrl("/search/tracks", new Dictionary<string, string> { ["q"] = "a b&c", ["limit"] = "5" }, "id");
        Assert.Equal("https://api-v2.soundcloud.com/search/tracks?limit=5&q=a%20b%26c&client_id=id", search.OriginalString);
    }

    [Fact]
    public void PicksTheBestFullStreamTheMediaPlayerPlays()
    {
        SCTranscoding T(string protocol, string mime, string preset, bool snipped = false) => new("https://x/" + preset + protocol, protocol, mime) { Preset = preset, Snipped = snipped };
        var opus = T("hls", "audio/ogg; codecs=\"opus\"", "opus_0_0");
        var mp3 = T("progressive", "audio/mpeg", "mp3_1_0");
        var aac = T("hls", "audio/mp4; codecs=\"mp4a.40.2\"", "aac_160k");
        var preview = T("hls", "audio/mp4; codecs=\"mp4a.40.2\"", "aac_256k", snipped: true);
        Assert.Same(aac, SoundCloudStreamResolver.Pick([opus, mp3, aac, preview]));
        Assert.Same(mp3, SoundCloudStreamResolver.Pick([opus, mp3]));
        Assert.Null(SoundCloudStreamResolver.Pick([opus]));
        Assert.Equal(160, SoundCloudStreamResolver.Kbps(aac));
        Assert.Equal(128, SoundCloudStreamResolver.Kbps(mp3));
    }

    [Fact]
    public void ArtworkComesInEverySize()
    {
        var art = SCMap.Artwork("https://i1.sndcdn.com/artworks-abc-large.jpg")!;
        Assert.Equal(4, art.Images.Count);
        Assert.Equal("https://i1.sndcdn.com/artworks-abc-t500x500.jpg", art.Url(400)!.AbsoluteUri);
        Assert.Null(SCMap.Artwork(""));
    }

    [Fact]
    public void MapsATrackWithItsPublisherArtistFirst()
    {
        using var doc = JsonDocument.Parse("""
            {"id":21559550,"title":"Aruarian Dance","duration":30000,"full_duration":250660,"policy":"SNIP","streamable":true,
             "artwork_url":null,"user":{"id":6762420,"username":"label","avatar_url":"https://i1.sndcdn.com/avatars-x-large.jpg"},
             "publisher_metadata":{"artist":"Nujabes","album_title":"Modal Soul","explicit":false},
             "media":{"transcodings":[{"url":"https://u","preset":"aac_160k","snipped":true,"format":{"protocol":"hls","mime_type":"audio/mp4"}}]}}
            """);
        var sc = SCTrack.From(doc.RootElement)!;
        var track = SCMap.Track(sc)!;
        Assert.Equal("21559550", track.ProviderID);
        Assert.Equal(ProviderId.SoundCloud, track.Provider);
        Assert.Equal(["Nujabes", "label"], track.Artists.Select(a => a.Name));
        Assert.Null(track.Artists[0].Id);
        Assert.Equal("6762420", track.Artists[1].Id);
        Assert.Equal("Modal Soul", track.Album?.Title);
        Assert.Equal(250.66, track.Duration!.Value, 2);
        Assert.Equal("SNIP", track.Extra["policy"]);
        Assert.NotNull(track.Artwork);
        Assert.Single(sc.Transcodings);
        Assert.Null(SCMap.Track(SCTrack.From(JsonDocument.Parse("""{"id":5,"kind":"track"}""").RootElement)!));
    }

    /// <summary>Label uploads that only SoundCloud's own apps play are no stand-in for a song YouTube refuses.</summary>
    [Theory]
    [InlineData("cbc-encrypted-hls", true)]
    [InlineData("hls", false)]
    public void OnlyEncryptedStreamsAreMarked(string protocol, bool isProtected)
    {
        using var doc = JsonDocument.Parse($$$"""
            {"id":7,"title":"Song","duration":180000,"policy":"MONETIZE","streamable":true,"user":{"id":1,"username":"Artist"},
             "media":{"transcodings":[{"url":"https://u","preset":"aac_160k","snipped":false,"format":{"protocol":"{{{protocol}}}","mime_type":"audio/mp4; codecs=\"mp4a.40.2\""}}]}}
            """);
        var track = SCMap.Track(SCTrack.From(doc.RootElement)!)!;
        Assert.Equal(isProtected ? "protected" : null, OpenMusic.Core.Support.SoundCloudStandIn.Unplayable(track));
    }

    [Fact]
    public void SetsBecomeAlbumsOrPlaylists()
    {
        using var doc = JsonDocument.Parse("""
            {"collection":[{"id":1,"kind":"playlist","title":"EP","set_type":"ep","release_date":"2019-05-01T00:00:00Z","tracks":[{"id":7}]},
                           {"id":"soundcloud:system-playlists:x","kind":"system-playlist","title":"Mix"}, 42],"next_href":"https://n"}
            """);
        var page = SCCollection<SCPlaylist>.From(doc.RootElement, SCPlaylist.From);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal("https://n", page.NextHref);
        Assert.IsType<MediaItem.AlbumItem>(SCMap.Item(page.Items[0]));
        Assert.Equal(AlbumKind.Ep, SCMap.Album(page.Items[0]).Kind);
        Assert.Equal(2019, SCMap.Album(page.Items[0]).Year);
        var mix = SCMap.Playlist(page.Items[1]);
        Assert.Equal("SoundCloud", mix.Owner);
        Assert.Equal("soundcloud:system-playlists:x", mix.ProviderID);
    }
}
