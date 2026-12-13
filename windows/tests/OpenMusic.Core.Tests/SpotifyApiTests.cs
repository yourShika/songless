using System.Globalization;
using System.Net;
using System.Text.Json;
using OpenMusic.Providers.Spotify;

namespace OpenMusic.Core.Tests;

/// <summary>Spotify's Web API client and provider against saved answers (Fixtures/spotify) through a fake handler: the
/// requests it makes, how it reads the answers, and how it handles refused tokens, rate limits and server errors.</summary>
public class SpotifyApiTests
{
    private sealed class TokenStore(SpotifyToken? token) : ISpotifyTokenStore
    {
        public SpotifyToken? Token { get; private set; } = token;
        public int Saves { get; private set; }
        public AccountInfo? Account { get; set; }
        public SpotifyToken? Load() => Token;
        public bool Save(SpotifyToken? token)
        {
            Saves++;
            Token = token;
            return true;
        }
        public AccountInfo? LoadAccount() => Account;
        public void SaveAccount(AccountInfo? account) => Account = account;
    }

    private static SpotifyToken Fresh(string access = "access-1") =>
        new(access, "refresh-1", DateTimeOffset.UtcNow.AddHours(1), "scope", "0123456789abcdef0123456789abcdef");

    private static (SpotifyProvider Provider, FakeHttp Http, TokenStore Store) Make(SpotifyToken? token = null, string? me = "me")
    {
        var http = new FakeHttp();
        var store = new TokenStore(token ?? Fresh());
        var provider = new SpotifyProvider(new SpotifyProviderOptions { Store = store, Handler = http });
        provider.Api.UserId = me;
        return (provider, http, store);
    }

    private static HttpResponseMessage TokenAnswer(string access) =>
        FakeHttp.Json($$"""{"access_token":"{{access}}","token_type":"Bearer","expires_in":3600,"refresh_token":"refresh-2","scope":"scope"}""");

    // MARK: Search

    [Fact]
    public async Task SearchReadsEveryKindAndPicksTheTopResult()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => r.Path == "/v1/search" ? FakeHttp.Fixture("spotify/search-all") : FakeHttp.Status(HttpStatusCode.NotFound);

        var results = await spotify.SearchAsync("  night owls ", SearchScope.All);

        var sent = Assert.Single(http.Requests);
        Assert.Equal("Bearer access-1", sent.Authorization);
        Assert.Equal("night owls", sent.Query("q"));
        Assert.Equal("track,album,artist,playlist", sent.Query("type"));
        Assert.Equal("10", sent.Query("limit"));
        Assert.Equal("from_token", sent.Query("market"));
        // Episodes and nulls are left out; a track that can't play is listed as such.
        Assert.Equal(["t1", "t2"], results.Tracks.Select(t => t.ProviderID));
        var first = results.Tracks[0];
        Assert.Equal(["The Night Owls", "Guest"], first.Artists.Select(a => a.Name));
        Assert.Equal(201.5, first.Duration);
        Assert.True(first.IsExplicit);
        Assert.Equal("XXA001234567", first.Extra["isrc"]);
        Assert.Equal("The Night Owls", first.Extra["albumArtist"]);
        Assert.Equal("Late Hours", first.Album?.Title);
        Assert.Equal(2, first.Artwork?.Images.Count);
        Assert.False(results.Tracks[1].IsPlayable);
        // Spotify files EPs under "single".
        Assert.Equal([AlbumKind.Album, AlbumKind.Ep, AlbumKind.Single], results.Albums.Select(a => a.Kind));
        Assert.Equal(2019, results.Albums[1].Year);
        Assert.Equal("indie,dream pop", results.Artists[0].Extra["genres"]);
        // Owned or collaborative playlists can be edited; descriptions lose their HTML.
        Assert.Equal([true, false, true], results.Playlists.Select(p => p.IsEditable));
        Assert.Equal("Songs for <b>late</b> nights by me", results.Playlists[0].Summary);
        Assert.Null(results.Playlists[1].Summary);
        Assert.Equal(7, results.Playlists[0].TrackCount);
        Assert.Equal(40, results.Playlists[1].TrackCount);
        // A song titled exactly what was typed beats an artist that only starts with it.
        Assert.Equal("t1", Assert.IsType<MediaItem.TrackItem>(results.Top).Track.ProviderID);
    }

    [Fact]
    public async Task ASearchForOneKindReadsTwoPagesWithoutRepeats()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => FakeHttp.Json(r.Query("offset") == "0"
            ? """{"tracks":{"items":[{"type":"track","id":"a","name":"A","artists":[]},{"type":"track","id":"b","name":"B","artists":[]}]}}"""
            : """{"tracks":{"items":[{"type":"track","id":"b","name":"B","artists":[]},{"type":"track","id":"c","name":"C","artists":[]}]}}""");

        var results = await spotify.SearchAsync("abc", SearchScope.Songs);

        Assert.Equal(["0", "10"], http.Requests.Select(r => r.Query("offset")).Order());
        Assert.All(http.Requests, r => Assert.Equal("track", r.Query("type")));
        Assert.Equal(["a", "b", "c"], results.Tracks.Select(t => t.ProviderID));
        Assert.Null(results.Top);
        var empty = await spotify.SearchAsync("   ", SearchScope.All);
        Assert.Empty(empty.Tracks);
        Assert.Equal(2, http.Requests.Count); // nothing sent for an empty query
    }

    // MARK: Albums and playlists

    [Fact]
    public async Task AnAlbumFollowsItsTrackPagesAndWritesTheFootnote()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US"); // the date in the footnote; only for this test
        var (spotify, http, _) = Make();
        http.Respond = r => r.Path switch
        {
            "/v1/albums/al1" => FakeHttp.Fixture("spotify/album"),
            "/v1/albums/al1/tracks" => FakeHttp.Fixture("spotify/album-tracks-2"),
            "/v1/artists/ar1/albums" => FakeHttp.Json("""{"items":[{"id":"al1","name":"Late Hours","album_type":"album"},{"id":"al3","name":"Four Songs","album_type":"single","total_tracks":4}]}"""),
            _ => FakeHttp.Status(HttpStatusCode.NotFound),
        };

        var album = await spotify.AlbumAsync("al1");

        Assert.Equal("2", http.To("/v1/albums/al1/tracks").Single().Query("offset"));
        Assert.Equal(["t1", "t3", "t4"], album.Tracks.Select(t => t.ProviderID));
        // The album's tracks carry no album of their own: they get the album's, and its cover.
        Assert.All(album.Tracks, t => Assert.Equal("al1", t.Album?.Id));
        Assert.NotNull(album.Tracks[0].Artwork);
        Assert.False(album.Tracks[2].IsPlayable);
        Assert.Equal("3 songs, 1 hr 20 min · March 5, 2021\n℗ 2021 Owl Records Ltd", album.Footnote);
        // More by the artist, without this album.
        Assert.Equal(["al3"], album.MoreByArtist.Select(a => a.ProviderID));
    }

    /// <summary>Asked for together, Spotify lists every album before the first single.</summary>
    [Fact]
    public async Task AnArtistsNewSingleIsFoundBesideManyAlbums()
    {
        var (spotify, http, _) = Make();
        static string Item(string id, string type, string date) => $$"""{"id":"{{id}}","name":"{{id}}","album_type":"{{type}}","total_tracks":1,"release_date":"{{date}}"}""";
        var albums = Enumerable.Range(0, 12).Select(i => Item($"al{i}", "album", $"{2020 - i}-05-01")).ToList();
        var singles = new[] { Item("si1", "single", "2026-03-13"), Item("si2", "single", "2019-01-01") };
        http.Respond = r =>
        {
            var groups = r.Query("include_groups")!.Split(',');
            var all = (groups.Contains("album") ? albums : []).Concat(groups.Contains("single") ? singles : []);
            return r.Path == "/v1/artists/ar1/albums" ? FakeHttp.Json($$"""{"items":[{{string.Join(',', all.Take(int.Parse(r.Query("limit")!)))}}]}""") : FakeHttp.Status(HttpStatusCode.NotFound);
        };

        var found = await spotify.NewReleasesAsync("ar1");

        Assert.Equal(["si1", "al0", "al1", "si2", "al2", "al3", "al4"], found.Select(r => r.Item.Title));
        Assert.Equal("2026-03-13", found[0].Date);
        Assert.Equal(2, http.Requests.Count);
    }

    [Fact]
    public async Task APageLinkToAnotherHostIsRefused()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => FakeHttp.Json("""{"id":"al1","name":"A","tracks":{"items":[],"next":"https://evil.example/v1/albums/al1/tracks?offset=2"}}""");

        var error = await Assert.ThrowsAsync<ProviderException>(() => spotify.AlbumAsync("al1"));

        Assert.Equal(ProviderErrorKind.Decoding, error.Kind);
        Assert.DoesNotContain(http.Requests, r => r.Url.Host != "api.spotify.com");
    }

    [Fact]
    public async Task AnOwnPlaylistListsItsEntriesWithTheirPlaces()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => r.Path == "/v1/playlists/pl1" ? FakeHttp.Fixture("spotify/playlist-own") : FakeHttp.Status(HttpStatusCode.NotFound);

        var detail = await spotify.PlaylistAsync("pl1");

        Assert.Equal("track", http.Requests.Single().Query("additional_types"));
        Assert.True(detail.Playlist.IsEditable);
        Assert.Equal("Rain & coffee", detail.Playlist.Summary);
        Assert.Equal("snap7", detail.Playlist.Extra["snapshot"]);
        Assert.Equal(120, detail.Playlist.TrackCount);
        Assert.Equal(["t1", "t2"], detail.Tracks.Select(t => t.ProviderID));
        Assert.Equal([0, 3], detail.Positions);
        Assert.Equal(4, detail.EntryCount);
        Assert.Equal("spotify:episode:e1", Assert.Single(detail.UnlistedEntries!).Value);
        Assert.Equal("https://api.spotify.com/v1/playlists/pl1/items?offset=100&limit=100", detail.Continuation);
        Assert.False(detail.Playlist.Extra.ContainsKey("itemsUnavailable"));
    }

    [Fact]
    public async Task SomeoneElsesPlaylistSaysItsSongsAreNotReadable()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => r.Path == "/v1/playlists/pl2" ? FakeHttp.Fixture("spotify/playlist-other") : FakeHttp.Status(HttpStatusCode.NotFound);

        var detail = await spotify.PlaylistAsync("pl2");

        Assert.Empty(detail.Tracks);
        Assert.Equal("true", detail.Playlist.Extra["itemsUnavailable"]);
        Assert.False(detail.Playlist.IsEditable);
        Assert.Equal("Someone", detail.Playlist.Owner);
    }

    // MARK: Library

    [Fact]
    public async Task LikedSongsPageOnWithSpotifysNextLink()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => r.Path == "/v1/me/tracks" ? FakeHttp.Fixture("spotify/liked-songs") : FakeHttp.Status(HttpStatusCode.NotFound);

        var page = await spotify.LibraryAsync(LibraryKind.LikedSongs, null);
        Assert.Equal("50", http.Requests[0].Query("limit"));
        Assert.Equal(2, page.Items.Count);
        Assert.False(Assert.IsType<MediaItem.TrackItem>(page.Items[1]).Track.IsPlayable); // a local file
        Assert.Equal("https://api.spotify.com/v1/me/tracks?offset=50&limit=50", page.Continuation);

        await spotify.LibraryAsync(LibraryKind.LikedSongs, page.Continuation);
        Assert.Equal("50", http.Requests[1].Query("offset"));
        Assert.Null(http.Requests[1].Query("market")); // the link is followed as Spotify gave it
    }

    [Fact]
    public async Task FollowedArtistsReadTheCursorPage()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => r.Path == "/v1/me/following" ? FakeHttp.Fixture("spotify/following") : FakeHttp.Status(HttpStatusCode.NotFound);

        var page = await spotify.LibraryAsync(LibraryKind.Artists, null);

        Assert.Equal("artist", http.Requests[0].Query("type"));
        Assert.Equal(["ar1", "ar2"], page.Items.Select(i => Assert.IsType<MediaItem.ArtistItem>(i).Artist.ProviderID));
        Assert.Equal("https://api.spotify.com/v1/me/following?type=artist&after=ar2&limit=50", page.Continuation);
    }

    [Fact]
    public async Task RecentPlaysKeepWhenEachPlayed()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => r.Path == "/v1/me/player/recently-played" ? FakeHttp.Fixture("spotify/recently-played") : FakeHttp.Status(HttpStatusCode.NotFound);

        var plays = await spotify.RecentPlaysAsync(20);

        Assert.Equal("20", http.Requests[0].Query("limit"));
        // An entry without a readable time or without a track is left out.
        Assert.Equal(["t1", "t2"], plays.Select(p => p.Track.ProviderID));
        Assert.Equal(new DateTimeOffset(2026, 3, 14, 20, 0, 0, 123, TimeSpan.Zero), plays[0].PlayedAt);
        Assert.Equal(new DateTimeOffset(2026, 3, 14, 19, 55, 0, TimeSpan.Zero), plays[1].PlayedAt);
    }

    // MARK: Playlist edits

    [Fact]
    public async Task EditsSendTheUrisSpotifyExpects()
    {
        var (spotify, http, _) = Make();
        http.Respond = r => r.Method == HttpMethod.Get
            ? FakeHttp.Json("""{"items":[{"item":{"uri":"spotify:track:moved"}}]}""")
            : FakeHttp.Json("""{"snapshot_id":"s"}""");
        var tracks = T.MakeTracks(150, "x", ProviderId.Spotify);

        await spotify.AddAsync(tracks, "pl1");
        var adds = http.Requests.Where(r => r.Method == HttpMethod.Post).ToList();
        Assert.Equal(2, adds.Count); // 100 a request
        Assert.All(adds, r => Assert.Equal("/v1/playlists/pl1/items", r.Path));
        Assert.Equal(100, JsonDocument.Parse(adds[0].Body!).RootElement.GetProperty("uris").GetArrayLength());
        Assert.Equal("spotify:track:x0", JsonDocument.Parse(adds[0].Body!).RootElement.GetProperty("uris")[0].GetString());

        // Removals: each song once, sorted.
        await spotify.RemoveAsync([tracks[2], tracks[1], tracks[2]], "pl1");
        var removal = http.Requests.Last();
        Assert.Equal(HttpMethod.Delete, removal.Method);
        Assert.Equal("""{"items":[{"uri":"spotify:track:x1"},{"uri":"spotify:track:x2"}]}""", removal.Body);

        // A move checks the song is still where it was, then counts insert_before in the list before the move.
        var moved = T.MakeTracks(1, "moved", ProviderId.Spotify)[0] with { ProviderID = "moved" };
        await spotify.MoveAsync(moved, "pl1", 2, 5);
        Assert.Equal("2", http.Requests[^2].Query("offset"));
        Assert.Equal("""{"range_start":2,"range_length":1,"insert_before":6}""", http.Requests[^1].Body);
        await spotify.MoveAsync(moved, "pl1", 5, 2);
        Assert.Equal("""{"range_start":5,"range_length":1,"insert_before":2}""", http.Requests[^1].Body);
        var count = http.Requests.Count;
        await Assert.ThrowsAsync<PlaylistEditException>(() => spotify.MoveAsync(tracks[0], "pl1", 2, 5));
        Assert.Equal(count + 1, http.Requests.Count); // read, not written
    }

    // MARK: Tokens, limits, errors

    [Fact]
    public async Task ATokenAboutToLapseIsRefreshedFirstAndSaved()
    {
        var token = Fresh("old") with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(30) };
        var (spotify, http, store) = Make(token);
        http.Respond = r => r.Url.Host == "accounts.spotify.com" ? TokenAnswer("new") : FakeHttp.Json("""{"id":"t1","name":"Song","artists":[]}""");

        var track = await spotify.TrackAsync("t1");

        Assert.Equal("t1", track.ProviderID);
        var refresh = http.Requests[0];
        Assert.Equal("/api/token", refresh.Path);
        Assert.Contains("grant_type=refresh_token", refresh.Body);
        Assert.Contains("refresh_token=refresh-1", refresh.Body);
        Assert.Contains("client_id=0123456789abcdef0123456789abcdef", refresh.Body);
        Assert.Equal("Bearer new", http.Requests[1].Authorization);
        Assert.Equal("new", store.Token?.AccessToken);
        Assert.Equal("refresh-2", store.Token?.RefreshToken); // Spotify rotates it
    }

    [Fact]
    public async Task A401RefreshesOnceAndTriesAgain()
    {
        var (spotify, http, _) = Make();
        var calls = 0;
        http.Respond = r => r.Url.Host == "accounts.spotify.com" ? TokenAnswer("access-2")
            : ++calls == 1 ? FakeHttp.Status(HttpStatusCode.Unauthorized) : FakeHttp.Json("""{"id":"t1","name":"Song","artists":[]}""");

        await spotify.TrackAsync("t1");
        Assert.Equal(["Bearer access-1", null, "Bearer access-2"], http.Requests.Select(r => r.Authorization));

        // Refused again after the refresh: signed out, without a loop.
        http.Respond = r => r.Url.Host == "accounts.spotify.com" ? TokenAnswer("access-3") : FakeHttp.Status(HttpStatusCode.Unauthorized);
        var error = await Assert.ThrowsAsync<ProviderException>(() => spotify.TrackAsync("t1"));
        Assert.Equal(ProviderErrorKind.NotSignedIn, error.Kind);
        Assert.Equal(6, http.Requests.Count);
    }

    [Fact]
    public async Task ARefusedRefreshTokenSignsOut()
    {
        static HttpResponseMessage Refused(FakeHttp.Sent _) =>
            FakeHttp.Json("""{"error":"invalid_grant","error_description":"Refresh token revoked"}""", HttpStatusCode.BadRequest);
        // At launch: the saved account is shown, then dropped when Spotify refuses the sign-in.
        var (spotify, http, store) = Make(Fresh() with { ExpiresAt = DateTimeOffset.UtcNow });
        store.Account = new AccountInfo("Me", id: "me");
        http.Respond = Refused;
        await spotify.RestoreSessionAsync();
        Assert.Equal(AuthState.SignedOut, spotify.AuthStatus.State);
        Assert.Null(store.Token);
        Assert.Null(store.Account);

        // The same through a request.
        (spotify, http, store) = Make(Fresh() with { ExpiresAt = DateTimeOffset.UtcNow });
        http.Respond = Refused;
        var revoked = false;
        spotify.Api.Revoked += () => revoked = true;
        var error = await Assert.ThrowsAsync<ProviderException>(() => spotify.TrackAsync("t1"));
        Assert.Equal(ProviderErrorKind.NotSignedIn, error.Kind);
        Assert.True(revoked);
        Assert.Null(store.Token);
        Assert.False(spotify.Api.HasToken);
        Assert.All(http.Requests, r => Assert.Equal("accounts.spotify.com", r.Url.Host));
    }

    [Fact]
    public async Task RateLimitsAreWaitedOutAFewTimes()
    {
        var (spotify, http, _) = Make();
        var calls = 0;
        http.Respond = _ => ++calls <= 3 ? FakeHttp.RateLimited(0) : FakeHttp.Json("""{"id":"t1","name":"Song","artists":[]}""");
        Assert.Equal("t1", (await spotify.TrackAsync("t1")).ProviderID);
        Assert.Equal(4, http.Requests.Count);

        // A fourth one in a row, or a long wait, gives up.
        calls = 0;
        http.Respond = _ => FakeHttp.RateLimited(0);
        Assert.Equal(ProviderErrorKind.RateLimited, (await Assert.ThrowsAsync<ProviderException>(() => spotify.TrackAsync("t1"))).Kind);
        Assert.Equal(8, http.Requests.Count);
        http.Respond = _ => FakeHttp.RateLimited(60);
        Assert.Equal(ProviderErrorKind.RateLimited, (await Assert.ThrowsAsync<ProviderException>(() => spotify.TrackAsync("t1"))).Kind);
        Assert.Equal(9, http.Requests.Count);
    }

    [Fact]
    public async Task AServerErrorIsTriedAgainOnceForReadsOnly()
    {
        var (spotify, http, _) = Make();
        var calls = 0;
        http.Respond = _ => ++calls == 1 ? FakeHttp.Status(HttpStatusCode.BadGateway) : FakeHttp.Json("""{"id":"t1","name":"Song","artists":[]}""");
        await spotify.TrackAsync("t1");
        Assert.Equal(2, http.Requests.Count);

        http.Respond = _ => FakeHttp.Status(HttpStatusCode.ServiceUnavailable, "down");
        var error = await Assert.ThrowsAsync<ProviderException>(() => spotify.TrackAsync("t1"));
        Assert.Equal((ProviderErrorKind.Server, 503), (error.Kind, error.StatusCode));
        Assert.Equal(4, http.Requests.Count);

        // A write isn't repeated: it may have gone through.
        await Assert.ThrowsAsync<ProviderException>(() => spotify.AddAsync(T.MakeTracks(1, provider: ProviderId.Spotify), "pl1"));
        Assert.Equal(5, http.Requests.Count);
    }

    [Fact]
    public async Task AnEndpointGoneForThisAppIsTriedOncePerSession()
    {
        var (spotify, http, _) = Make();
        http.Respond = _ => FakeHttp.Status(HttpStatusCode.Forbidden);

        Assert.Null(await spotify.Api.OptionalAsync("artists/ar1/related-artists", "artists/related-artists"));
        Assert.Null(await spotify.Api.OptionalAsync("artists/ar2/related-artists", "artists/related-artists"));
        Assert.Single(http.Requests);

        // A new sign-in tries again.
        spotify.Api.SetToken(Fresh("access-9"), "me");
        http.Respond = _ => FakeHttp.Json("""{"artists":[]}""");
        Assert.NotNull(await spotify.Api.OptionalAsync("artists/ar1/related-artists", "artists/related-artists"));
        Assert.Equal(2, http.Requests.Count);

        // Other failures aren't taken as "gone".
        http.Respond = _ => FakeHttp.Status(HttpStatusCode.BadRequest);
        await Assert.ThrowsAsync<ProviderException>(() => spotify.Api.OptionalAsync("browse/new-releases", "browse/new-releases"));
    }

    [Fact]
    public async Task WithoutASignInNothingIsSent()
    {
        var http = new FakeHttp();
        var spotify = new SpotifyProvider(new SpotifyProviderOptions { Store = new TokenStore(null), Handler = http });
        Assert.Equal(ProviderErrorKind.NotSignedIn, (await Assert.ThrowsAsync<ProviderException>(() => spotify.TrackAsync("t1"))).Kind);
        Assert.Empty(http.Requests);
    }

    // MARK: Mapping

    [Fact]
    public void FootnotesAndDatesReadLikeSpotifys()
    {
        Assert.Equal("1 song, 3 minutes", SpotifyMapping.AlbumFootnote(1, 200, null, null));
        Assert.Equal("12 songs, 1 minute · 2021", SpotifyMapping.AlbumFootnote(12, 61, "2021", ""));
        Assert.Equal("2 songs, 2 hr 0 min · February 29, 2024\n© X", SpotifyMapping.AlbumFootnote(2, 7200, "2024-02-29", "© X", CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("29. Februar 2024", SpotifyMapping.FormattedDate("2024-02-29", CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal("29 lutego 2024", SpotifyMapping.FormattedDate("2024-02-29", OpenMusic.Core.Support.RegionFormats.For("pl", CultureInfo.GetCultureInfo("de-DE"))));
        Assert.Equal("2023", SpotifyMapping.FormattedDate("2023-02-30")); // no such day: the year only
        Assert.Equal("2023", SpotifyMapping.FormattedDate("2023-07"));
        Assert.Null(SpotifyMapping.FormattedDate("soon"));
        Assert.Equal(AlbumKind.Single, SpotifyMapping.Kind("single", null));
        Assert.Equal(AlbumKind.Compilation, SpotifyMapping.Kind("COMPILATION", 30));
        Assert.Equal(AlbumKind.Unknown, SpotifyMapping.Kind("appears_on", 3));
    }

    [Fact]
    public void TheAccountShowsThePlanAndTheLargestPicture()
    {
        using var doc = JsonDocument.Parse("""
            {"id":"u1","display_name":"Listener","product":"premium",
             "images":[{"url":"https://i.scdn.co/image/small","width":64},{"url":"https://i.scdn.co/image/big","width":300}]}
            """);
        var account = SpotifyMapping.Account(doc.RootElement);
        Assert.Equal(("Listener", "Premium", "u1"), (account.Name, account.Detail, account.Id));
        Assert.Equal("https://i.scdn.co/image/big", account.Avatar?.ToString());
        using var free = JsonDocument.Parse("""{"id":"u2","product":"open"}""");
        Assert.Equal(("u2", "Free"), (SpotifyMapping.Account(free.RootElement).Name, SpotifyMapping.Account(free.RootElement).Detail));
    }
}
