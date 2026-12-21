using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

public class CrossServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "openmusic-links-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private static Track T(ProviderId p, string id, string title, bool playable = true) =>
        new() { ProviderID = id, Provider = p, Title = title, IsPlayable = playable };

    private static Album A(ProviderId p, string id, string title, int? year = null, string artist = "Daft Punk") =>
        new() { ProviderID = id, Provider = p, Title = title, Year = year, Artists = [new ArtistRef(null, artist)] };

    private static Artist Ar(ProviderId p, string id, string name, string? subtitle = null, Dictionary<string, string>? extra = null) =>
        new() { ProviderID = id, Provider = p, Name = name, Subtitle = subtitle, Extra = extra ?? [] };

    [Fact]
    public void TitlePartsSplitTheNameFromTheKindOfRecording()
    {
        var live = SongMatching.Parts("Get Lucky (Live at Wembley)");
        Assert.Equal("get lucky", live.Base);
        Assert.Contains(SongMatching.Version.Live, live.Versions);
        var remix = SongMatching.Parts("Get Lucky Remix");
        Assert.Equal("get lucky", remix.Base);
        Assert.Contains(SongMatching.Version.Remix, remix.Versions);
        // "Live Forever" is a song, not a live take.
        Assert.Empty(SongMatching.Parts("Live Forever").Versions);
        Assert.Equal("krzyz", SongMatching.Normalize("Krzyż (Official Video)"));
    }

    [Fact]
    public void ArtistNamesScoreAsOnTheIPhone()
    {
        Assert.Equal(100, ArtistLinks.Score("Daft Punk", "daft punk"));
        Assert.Equal(95, ArtistLinks.Score("ACDC", "AC/DC"));
        Assert.Equal(85, ArtistLinks.Score("DaftPunkVEVO", "Daft Punk"));
        Assert.Equal(85, ArtistLinks.Score("The Weeknd", "Weeknd"));
        Assert.Equal(0, ArtistLinks.Score("Justice", "Daft Punk"));
    }

    [Fact]
    public void BestPrefersTheClosestNameThenVerifiedThenFollowers()
    {
        var sp = ProviderId.Spotify;
        var best = ArtistLinks.Best([Ar(sp, "a", "DaftPunkVEVO"), Ar(sp, "b", "Daft Punk", "1.2M monthly listeners"), Ar(sp, "c", "Daft Punk", "3.4M monthly listeners")], "Daft Punk");
        Assert.Equal("c", best!.Value.Artist.ProviderID);
        Assert.Equal(100, best.Value.Score);
        var verified = ArtistLinks.Best([Ar(sp, "a", "Daft Punk", "9M monthly listeners"), Ar(sp, "b", "Daft Punk", extra: new() { [ArtistLinks.VerifiedKey] = "1" })], "Daft Punk");
        Assert.Equal("b", verified!.Value.Artist.ProviderID);
        Assert.Null(ArtistLinks.Best([Ar(sp, "a", "Justice")], "Daft Punk"));
    }

    [Fact]
    public void StatsReadNumbersInEveryShape()
    {
        Assert.Equal(12_300_000, ArtistStats.Number("12.3M monthly listeners"));
        Assert.Equal(1234, ArtistStats.Number("1,234 followers"));
        Assert.Equal(1_500_000, ArtistStats.Number("1,5 M Abonnenten"));
        Assert.Equal(980_000, ArtistStats.Number("980K subscribers"));
        Assert.Null(ArtistStats.Number("Artist"));
        var stat = ArtistStats.For(new ArtistDetail(Ar(ProviderId.YouTubeMusic, "x", "X", "2.1M subscribers")));
        Assert.Equal(new ArtistStats.Stat(ProviderId.YouTubeMusic, 2_100_000, ArtistStats.StatKind.Subscribers), stat);
        var followers = ArtistStats.For(new ArtistDetail(Ar(ProviderId.SoundCloud, "x", "X", extra: new() { [ArtistLinks.FollowersKey] = "4200" })));
        Assert.Equal(ArtistStats.StatKind.Followers, followers!.Kind);
        Assert.Equal(4200, followers.Count);
    }

    [Fact]
    public void AnArtistCardReadsItsStatFromTheArtistAlone()
    {
        // win-7: a card has the artist, not its page.
        Assert.Equal(ArtistStats.StatKind.MonthlyListeners, ArtistStats.For(Ar(ProviderId.Spotify, "x", "X", "27.4M monthly listeners"))!.Kind);
        Assert.Equal(27_400_000, ArtistStats.For(Ar(ProviderId.YouTubeMusic, "x", "X", "27.4M subscribers"))!.Count);
        Assert.Null(ArtistStats.For(Ar(ProviderId.YouTubeMusic, "x", "X", "Band from Berlin")));
    }

    [Fact]
    public void TopSongsRankSongsHighOnSeveralServicesFirst()
    {
        var yt = ProviderId.YouTubeMusic;
        var sp = ProviderId.Spotify;
        var songs = ArtistMerge.TopSongs([
            (yt, [T(yt, "1", "Around the World"), T(yt, "2", "Get Lucky", playable: false), T(yt, "3", "One More Time")]),
            (sp, [T(sp, "a", "Get Lucky"), T(sp, "b", "One More Time"), T(sp, "c", "Get Lucky (Live)")]),
        ]);
        Assert.Equal(["Get Lucky", "One More Time", "Around the World", "Get Lucky (Live)"], songs.Select(s => s.Track.Title));
        // The playable copy plays; both services are named.
        Assert.Equal(sp, songs[0].Track.Provider);
        Assert.Equal([yt, sp], songs[0].Services);
    }

    [Fact]
    public void ReleasesMergeByNameNewestFirst()
    {
        var yt = ProviderId.YouTubeMusic;
        var sp = ProviderId.Spotify;
        var albums = ArtistMerge.Releases([
            [A(yt, "y1", "Discovery", 2001), A(yt, "y2", "Homework")],
            [A(sp, "s1", "Discovery"), A(sp, "s2", "Random Access Memories", 2013)],
        ]);
        Assert.Equal(["Random Access Memories", "Discovery", "Homework"], albums.Select(r => r.Album.Title));
        Assert.Equal("s1", Assert.Single(albums[1].Others).ProviderID);
        var singles = ArtistMerge.Releases([[A(sp, "s3", "Discovery")]], albums.Select(r => ArtistMerge.ReleaseKey(r.Album)).ToHashSet());
        Assert.Empty(singles);
    }

    [Fact]
    public void RelatedAlternatesWithoutTheArtistItself()
    {
        var yt = ProviderId.YouTubeMusic;
        var sp = ProviderId.Spotify;
        var related = ArtistMerge.Related([[Ar(yt, "1", "Justice"), Ar(yt, "2", "Daft Punk"), Ar(yt, "3", "Air")], [Ar(sp, "a", "justice"), Ar(sp, "b", "Cassius")]], "Daft Punk");
        Assert.Equal(["Justice", "Cassius", "Air"], related.Select(a => a.Name));
    }

    [Fact]
    public void LinkStoreRemembersFoundAndMissedAndTheWayBack()
    {
        var path = Path.Combine(_dir, "artistLinks.v1.json");
        var time = new Clock(DateTimeOffset.Parse("2026-12-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var store = new ServiceLinkStore<Artist>(path, OpenMusicJsonContext.Default.Artist, time);
        var origin = Ar(ProviderId.YouTubeMusic, "UC1", "Daft Punk");
        var found = Ar(ProviderId.Spotify, "sp1", "Daft Punk");
        Assert.IsType<LinkLookup<Artist>.Unknown>(store.Lookup(origin.Id, ProviderId.Spotify));
        store.Save((found, 100), origin.Id, ProviderId.Spotify, (origin, found.Id, origin.Provider));
        store.Save(null, origin.Id, ProviderId.SoundCloud);

        // Read again from the file.
        var again = new ServiceLinkStore<Artist>(path, OpenMusicJsonContext.Default.Artist, time);
        Assert.Equal(new LinkLookup<Artist>.Found(found, 100), again.Lookup(origin.Id, ProviderId.Spotify));
        Assert.Equal(new LinkLookup<Artist>.Found(origin, 100), again.Lookup(found.Id, ProviderId.YouTubeMusic));
        Assert.IsType<LinkLookup<Artist>.Missing>(again.Lookup(origin.Id, ProviderId.SoundCloud));

        // A miss is asked again after two days, a find after a month.
        time.Now += TimeSpan.FromDays(3);
        Assert.IsType<LinkLookup<Artist>.Unknown>(again.Lookup(origin.Id, ProviderId.SoundCloud));
        Assert.IsType<LinkLookup<Artist>.Found>(again.Lookup(origin.Id, ProviderId.Spotify));
        time.Now += TimeSpan.FromDays(30);
        Assert.IsType<LinkLookup<Artist>.Unknown>(again.Lookup(origin.Id, ProviderId.Spotify));
    }

    [Fact]
    public void AlbumMatchingNeedsTheNameAndAnArtist()
    {
        var album = A(ProviderId.YouTubeMusic, "y", "Discovery (Remastered)");
        Assert.True(AlbumLinks.TitleMatches(album.Title, "Discovery"));
        Assert.True(AlbumLinks.ArtistMatches(A(ProviderId.Spotify, "s", "Discovery", artist: "DaftPunkVEVO"), album));
        Assert.False(AlbumLinks.ArtistMatches(A(ProviderId.Spotify, "s", "Discovery", artist: "Justice"), album));
        Assert.Equal("Discovery (Remastered) Daft Punk", AlbumLinks.Query(album));
    }

    [Fact]
    public async Task MockMirrorLendsAnArtistAndSavesShowInTheLibrary()
    {
        var yt = new MockProvider(ProviderId.YouTubeMusic);
        var sp = new MockProvider(ProviderId.Spotify);
        var name = yt.Catalog.Artists[0].Name;
        sp.MirrorArtists(yt, name);
        var found = (await sp.SearchAsync(name, SearchScope.Artists)).Artists.Single(a => a.Name == name);
        var detail = await sp.ArtistAsync(found.ProviderID);
        Assert.False(detail.IsFollowed);
        Assert.NotEmpty(detail.TopTracks);
        Assert.All(detail.TopTracks, t => Assert.Equal(ProviderId.Spotify, t.Provider));
        Assert.Equal(yt.Catalog.AlbumsBy(yt.Catalog.Artists[0].ProviderID).Count - 1, detail.Albums.Count + detail.Singles.Count);

        Assert.DoesNotContain((await sp.LibraryAsync(LibraryKind.Artists, null)).Items, i => i.Title == name);
        await sp.SetSavedAsync(MediaItem.Of(found), true);
        Assert.True((await sp.ArtistAsync(found.ProviderID)).IsFollowed);
        Assert.Contains((await sp.LibraryAsync(LibraryKind.Artists, null)).Items, i => i.Title == name);

        var saved = (await yt.LibraryAsync(LibraryKind.Albums, null)).Items[0];
        await yt.SetSavedAsync(saved, false);
        Assert.DoesNotContain((await yt.LibraryAsync(LibraryKind.Albums, null)).Items, i => i.Id == saved.Id);
        Assert.Equal("0", (await yt.AlbumAsync(((MediaItem.AlbumItem)saved).Album.ProviderID)).Album.Extra["saved"]);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
