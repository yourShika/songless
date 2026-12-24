using System.Net;
using OpenMusic.Providers.SoundCloud;

namespace OpenMusic.Core.Tests;

/// <summary>SoundCloud's api-v2 client and provider against saved answers (Fixtures/soundcloud) through a fake handler:
/// the client_id it reads from soundcloud.com, a refused sign-in, error mapping, search, sets with stub tracks and the
/// listener's likes.</summary>
public class SoundCloudApiTests
{
    private const string ApiHost = "api-v2.soundcloud.com";

    internal sealed class Store(string? token = null, AccountInfo? account = null, string? clientId = "cid") : ISoundCloudCredentialStore
    {
        public string? Token { get; private set; } = token;
        public AccountInfo? Account { get; private set; } = account;
        public string? ClientId { get; private set; } = clientId;
        public string? LoadToken() => Token;
        public bool SaveToken(string? token)
        {
            Token = token;
            return true;
        }
        public AccountInfo? LoadAccount() => Account;
        public void SaveAccount(AccountInfo? account) => Account = account;
        public string? LoadClientId() => ClientId;
        public void SaveClientId(string clientId) => ClientId = clientId;
    }

    private static (SoundCloudProvider Provider, FakeHttp Http, Store Store) Make(Store? store = null)
    {
        var http = new FakeHttp();
        store ??= new Store();
        return (new SoundCloudProvider(new SoundCloudProviderOptions { Store = store, Handler = http }), http, store);
    }

    /// <summary>soundcloud.com's page lists two app scripts; the last one read first has no client_id, the other does.</summary>
    private static HttpResponseMessage Website(FakeHttp.Sent r, string clientId) => r.Url.Host switch
    {
        "soundcloud.com" => FakeHttp.Text("""
            <html><head><script crossorigin src="https://a-v2.sndcdn.com/assets/0-aaa.js"></script>
            <script crossorigin src="https://a-v2.sndcdn.com/assets/49-zzz.js"></script></head></html>
            """),
        "a-v2.sndcdn.com" when r.Path.EndsWith("0-aaa.js", StringComparison.Ordinal) => FakeHttp.Text($$"""(function(){var e={client_id:"{{clientId}}",env:"production"};})();"""),
        "a-v2.sndcdn.com" => FakeHttp.Text("(function(){var nothing=1;})();"),
        _ => FakeHttp.Status(HttpStatusCode.NotFound),
    };

    // MARK: Search

    [Fact]
    public async Task SearchReadsEachListAndNamesTheArtistFirst()
    {
        var (soundcloud, http, _) = Make();
        http.Respond = r => r.Path switch
        {
            "/search/tracks" => FakeHttp.Fixture("soundcloud/search-tracks"),
            "/search/users" => FakeHttp.Fixture("soundcloud/search-users"),
            "/search/playlists_without_albums" => FakeHttp.Json("""{"collection":[{"kind":"playlist","id":5,"title":"Rainy Days","user":{"id":7,"username":"lofi label"}}]}"""),
            "/search/albums" => FakeHttp.Json("""{"collection":[{"kind":"playlist","id":6,"title":"Wet Streets","set_type":"album","release_date":"2024-10-01T00:00:00Z"}]}"""),
            _ => FakeHttp.Status(HttpStatusCode.NotFound),
        };

        var results = await soundcloud.SearchAsync(" rain cat ", SearchScope.All);

        Assert.Equal(4, http.Requests.Count);
        Assert.All(http.Requests, r => Assert.Equal("cid", r.Query("client_id")));
        Assert.All(http.Requests, r => Assert.Equal("rain cat", r.Query("q")));
        Assert.Equal("20", http.To("/search/tracks").Single().Query("limit"));
        Assert.Equal("6", http.To("/search/users").Single().Query("limit"));
        // The stub (an id only) is left out.
        Assert.Equal(["101", "102"], results.Tracks.Select(t => t.ProviderID));
        var rain = results.Tracks[0];
        // The publisher's artist comes first; the uploading label stays, for Go to Artist.
        Assert.Equal(["Rain Cat", "lofi label"], rain.Artists.Select(a => a.Name));
        Assert.Equal("7", rain.Artists[1].Id);
        Assert.Equal(184, rain.Duration); // the whole song, not the 30 s preview
        Assert.Equal("SNIP", rain.Extra["policy"]);
        Assert.Equal("Wet Streets", rain.Album?.Title);
        Assert.True(rain.IsExplicit);
        // Uploaded by the artist: named once. Blocked here: not playable.
        Assert.Equal(["Rain Cat"], results.Tracks[1].Artists.Select(a => a.Name));
        Assert.False(results.Tracks[1].IsPlayable);
        Assert.Equal(["8", "9"], results.Artists.Select(a => a.ProviderID));
        Assert.Equal("Rainy Days", Assert.Single(results.Playlists).Title);
        Assert.Equal((AlbumKind.Album, 2024), (Assert.Single(results.Albums).Kind, results.Albums[0].Year));
        // An artist named what was typed (accents and spaces aside) is the top result.
        Assert.Equal("8", Assert.IsType<MediaItem.ArtistItem>(results.Top).Artist.ProviderID);
    }

    [Fact]
    public async Task OneFailingListDoesNotCostTheOthers()
    {
        var (soundcloud, http, _) = Make();
        http.Respond = r => r.Path == "/search/tracks" ? FakeHttp.Fixture("soundcloud/search-tracks") : FakeHttp.Status(HttpStatusCode.InternalServerError);

        var results = await soundcloud.SearchAsync("rain", SearchScope.All);

        Assert.Equal(2, results.Tracks.Count);
        Assert.Empty(results.Artists);
        Assert.Empty(results.Playlists);
        Assert.Null(results.Top);

        // All of them failing reports why the songs did.
        http.Respond = _ => FakeHttp.Status(HttpStatusCode.TooManyRequests);
        var error = await Assert.ThrowsAsync<ProviderException>(() => soundcloud.SearchAsync("rain", SearchScope.All));
        Assert.Equal(ProviderErrorKind.RateLimited, error.Kind);
    }

    [Fact]
    public async Task ErrorsMapToWhatTheAppShows()
    {
        var (soundcloud, http, _) = Make();
        http.Respond = _ => FakeHttp.Status(HttpStatusCode.NotFound);
        Assert.Equal(ProviderErrorKind.NotFound, (await Assert.ThrowsAsync<ProviderException>(() => soundcloud.TrackAsync("1"))).Kind);
        http.Respond = _ => FakeHttp.Status(HttpStatusCode.BadGateway, "bad gateway");
        var server = await Assert.ThrowsAsync<ProviderException>(() => soundcloud.TrackAsync("1"));
        Assert.Equal((ProviderErrorKind.Server, 502), (server.Kind, server.StatusCode));
        http.Respond = _ => FakeHttp.Text("<html>not json</html>");
        Assert.Equal(ProviderErrorKind.Decoding, (await Assert.ThrowsAsync<ProviderException>(() => soundcloud.TrackAsync("1"))).Kind);
        // Nothing is repeated.
        Assert.Equal(3, http.Requests.Count);
    }

    // MARK: client_id and sign-in

    [Fact]
    public async Task ARetiredClientIdIsReadAgainFromSoundCloudsScripts()
    {
        const string fresh = "AbCdEfGhIjKlMnOpQrStUv12";
        var (soundcloud, http, store) = Make(new Store(clientId: "old"));
        http.Respond = r => r.Url.Host != ApiHost ? Website(r, fresh)
            : r.Query("client_id") == "old" ? FakeHttp.Status(HttpStatusCode.Unauthorized)
            : FakeHttp.Json("""{"kind":"track","id":1,"title":"Song","user":{"id":2,"username":"u"}}""");

        var track = await soundcloud.TrackAsync("1");

        Assert.Equal("Song", track.Title);
        Assert.Equal(fresh, store.ClientId);
        Assert.Equal(
            ["api-v2.soundcloud.com/tracks", "soundcloud.com/", "a-v2.sndcdn.com/assets/49-zzz.js", "a-v2.sndcdn.com/assets/0-aaa.js", "api-v2.soundcloud.com/tracks"],
            http.Requests.Select(r => r.Url.Host + r.Path.Replace("/1", "", StringComparison.Ordinal)));
        Assert.Equal(fresh, http.Requests[^1].Query("client_id"));

        // Refused again within the minute: soundcloud.com isn't read again.
        http.Respond = r => r.Url.Host != ApiHost ? Website(r, fresh) : FakeHttp.Status(HttpStatusCode.Forbidden);
        var error = await Assert.ThrowsAsync<ProviderException>(() => soundcloud.TrackAsync("1"));
        Assert.Equal(ProviderErrorKind.NotSignedIn, error.Kind);
        Assert.Equal(6, http.Requests.Count);
    }

    [Fact]
    public async Task WithoutASavedClientIdTheFirstRequestReadsOne()
    {
        var (soundcloud, http, store) = Make(new Store(clientId: null));
        http.Respond = r => r.Url.Host != ApiHost ? Website(r, "ZyXwVuTsRqPoNmLkJiHgFe98") : FakeHttp.Json("""{"collection":[]}""");

        await soundcloud.SearchAsync("x", SearchScope.Songs);
        await soundcloud.SearchAsync("y", SearchScope.Songs);

        Assert.Equal("ZyXwVuTsRqPoNmLkJiHgFe98", store.ClientId);
        Assert.Single(http.Requests, r => r.Url.Host == "soundcloud.com");
        Assert.All(http.To("/search/tracks"), r => Assert.Equal("ZyXwVuTsRqPoNmLkJiHgFe98", r.Query("client_id")));
    }

    [Fact]
    public async Task ARefusedSignInIsDroppedForPublicReads()
    {
        var http = new FakeHttp();
        const string current = "cid000000000000000000000";
        var client = new SoundCloudClient(token: "tok", clientId: current, handler: http);
        var refused = 0;
        client.TokenRefused = () => refused++;
        // SoundCloud's scripts still name the same client_id: the sign-in is what it refuses.
        http.Respond = r => r.Url.Host != ApiHost ? Website(r, current)
            : r.Authorization is not null ? FakeHttp.Status(HttpStatusCode.Unauthorized)
            : FakeHttp.Fixture("soundcloud/search-tracks");

        var page = await client.SearchTracksAsync("rain", 5);

        Assert.Equal(3, page.Items.Count);
        Assert.Equal(1, refused);
        Assert.Equal("OAuth tok", http.Requests[0].Authorization);
        Assert.Null(http.Requests[^1].Authorization);
    }

    [Fact]
    public async Task ARefusedSignInStillReadsSignedOutWhenSoundCloudComIsDown()
    {
        var http = new FakeHttp();
        const string old = "cid000000000000000000000";
        var client = new SoundCloudClient(token: "tok", clientId: old, handler: http);
        var refused = 0;
        client.TokenRefused = () => refused++;
        // The sign-in is refused and soundcloud.com can't be read for a new client_id: the old one still works signed out.
        http.Respond = r => r.Url.Host != ApiHost ? FakeHttp.Status(HttpStatusCode.InternalServerError)
            : r.Authorization is not null ? FakeHttp.Status(HttpStatusCode.Unauthorized)
            : r.Query("client_id") == old ? FakeHttp.Fixture("soundcloud/search-tracks")
            : FakeHttp.Status(HttpStatusCode.Unauthorized);

        var page = await client.SearchTracksAsync("rain", 5);

        Assert.Equal(3, page.Items.Count);
        Assert.Equal(1, refused);
        Assert.Single(http.Requests, r => r.Url.Host == "soundcloud.com");
        var api = http.Requests.Where(r => r.Url.Host == ApiHost).ToList();
        Assert.Equal(2, api.Count);
        Assert.All(api, r => Assert.Equal(old, r.Query("client_id")));
        Assert.Null(api[^1].Authorization);
    }

    [Fact]
    public async Task SignedInOnlyRequestsNeedTheSignIn()
    {
        var http = new FakeHttp();
        var client = new SoundCloudClient(clientId: "cid", handler: http);
        Assert.Equal(ProviderErrorKind.NotSignedIn, (await Assert.ThrowsAsync<ProviderException>(() => client.LikedTrackIdsAsync())).Kind);
        Assert.Empty(http.Requests);

        // Signed in but refused: no retry signed out for the listener's own things.
        client.Token = "tok";
        var refused = 0;
        client.TokenRefused = () => refused++;
        http.Respond = r => r.Url.Host != ApiHost ? Website(r, "cid000000000000000000000") : FakeHttp.Status(HttpStatusCode.Unauthorized);
        Assert.Equal(ProviderErrorKind.NotSignedIn, (await Assert.ThrowsAsync<ProviderException>(() => client.LikedTrackIdsAsync())).Kind);
        Assert.Equal(0, refused);
        Assert.All(http.Requests.Where(r => r.Url.Host == ApiHost), r => Assert.Equal("OAuth tok", r.Authorization));
    }

    [Fact]
    public async Task LikedTrackIdsAreReadInEveryShapeSoundCloudSends()
    {
        var http = new FakeHttp();
        var client = new SoundCloudClient(token: "tok", clientId: "cid", handler: http);
        http.Respond = _ => FakeHttp.Json("""{"collection":[1,"2",{"id":3},{"id":"4"},true,null]}""");
        Assert.Equal(["1", "2", "3", "4"], (await client.LikedTrackIdsAsync()).Order());
        Assert.Equal("5000", http.Requests[0].Query("limit"));
        http.Respond = _ => FakeHttp.Json("[5,6]");
        Assert.Equal(["5", "6"], (await client.LikedTrackIdsAsync()).Order());
    }

    // MARK: Sets

    [Fact]
    public async Task APlaylistFetchesItsStubTracksAndKeepsTheOrder()
    {
        var (soundcloud, http, _) = Make();
        http.Respond = r => r.Path switch
        {
            "/playlists/555" => FakeHttp.Fixture("soundcloud/playlist"),
            // SoundCloud answers in its own order.
            "/tracks" => FakeHttp.Json("""
                [{"kind":"track","id":204,"title":"Fourth","duration":60000,"user":{"id":7,"username":"lofi label"}},
                 {"kind":"track","id":202,"title":"Second","duration":90000,"user":{"id":7,"username":"lofi label"}}]
                """),
            _ => FakeHttp.Status(HttpStatusCode.NotFound),
        };

        var detail = await soundcloud.PlaylistAsync("555");

        Assert.Equal("202,204", http.To("/tracks").Single().Query("ids"));
        Assert.Equal(["First", "Second", "Third", "Fourth"], detail.Tracks.Select(t => t.Title));
        Assert.Null(detail.Continuation);
        // A set without a cover of its own shows its first track's.
        Assert.Contains("artworks-third", detail.Playlist.Artwork?.Url(300)?.ToString());
        Assert.Equal("lofi label", detail.Playlist.Owner);

        // As an album: the footnote counts what was found.
        var album = await soundcloud.AlbumAsync("555");
        Assert.Equal("4 songs, 7 minutes", album.Footnote);
        Assert.Equal("loops for late nights", album.Summary);
    }

    [Fact]
    public async Task ALongPlaylistLoadsFiftyAtATime()
    {
        var (soundcloud, http, _) = Make();
        var ids = Enumerable.Range(1000, 60).ToList();
        static string Stub(string id) => "{\"id\":" + id + "}";
        static string Full(string id) => "{\"kind\":\"track\",\"id\":" + id + ",\"title\":\"T" + id + "\"}";
        var set = "{\"kind\":\"playlist\",\"id\":9,\"title\":\"Long\",\"tracks\":[" + string.Join(',', ids.Select(i => Stub(i.ToString()))) + "]}";
        http.Respond = r => r.Path switch
        {
            "/playlists/9" => FakeHttp.Json(set),
            "/tracks" => FakeHttp.Json("[" + string.Join(',', r.Query("ids")!.Split(',').Select(Full)) + "]"),
            _ => FakeHttp.Status(HttpStatusCode.NotFound),
        };

        var detail = await soundcloud.PlaylistAsync("9");
        Assert.Equal(50, detail.Tracks.Count);
        Assert.Equal("ids:" + string.Join(',', ids.Skip(50)), detail.Continuation);

        var rest = await soundcloud.PlaylistTracksAsync(detail.Continuation!);
        Assert.Equal(ids.Skip(50).Select(i => "T" + i), rest.Items.Select(t => t.Title));
        Assert.Null(rest.Continuation);
        await Assert.ThrowsAsync<ProviderException>(() => soundcloud.PlaylistTracksAsync("https://elsewhere"));
    }

    // MARK: Library

    [Fact]
    public async Task LikedSongsPageOnWithTheNextHrefAsSoundCloudGaveIt()
    {
        var (soundcloud, http, _) = Make(new Store("tok", new AccountInfo("me", id: "42")));
        http.Respond = r => r.Path switch
        {
            "/me" => FakeHttp.Json("""{"kind":"user","id":42,"username":"me","permalink":"me-on-sc"}"""),
            "/users/42/track_likes" => FakeHttp.Fixture("soundcloud/track-likes"),
            _ => FakeHttp.Status(HttpStatusCode.NotFound),
        };
        Assert.Equal(ProviderErrorKind.NotSignedIn,
            (await Assert.ThrowsAsync<ProviderException>(() => soundcloud.LibraryAsync(LibraryKind.LikedSongs, null))).Kind);

        await soundcloud.RestoreSessionAsync();
        Assert.Equal(AuthState.SignedIn, soundcloud.AuthStatus.State);
        Assert.Equal("soundcloud.com/me-on-sc", soundcloud.AuthStatus.Account?.Detail);

        var page = await soundcloud.LibraryAsync(LibraryKind.LikedSongs, null);
        var first = http.To("/users/42/track_likes").Single();
        Assert.Equal(("50", "OAuth tok"), (first.Query("limit"), first.Authorization));
        // Liked sets aren't songs.
        Assert.Equal(["301", "302"], page.Items.Select(i => Assert.IsType<MediaItem.TrackItem>(i).Track.ProviderID));

        await soundcloud.LibraryAsync(LibraryKind.LikedSongs, page.Continuation);
        Assert.EndsWith("track_likes?offset=2026-03-01T08%3A00%3A00.000Z%2C302&limit=50&client_id=cid", http.Requests[^1].Url.OriginalString);
    }

    [Fact]
    public async Task ASignInRefusedAtLaunchSignsOut()
    {
        var store = new Store("tok", new AccountInfo("me", id: "42"));
        var (soundcloud, http, _) = Make(store);
        http.Respond = r => r.Url.Host != ApiHost ? Website(r, "cid000000000000000000000") : FakeHttp.Status(HttpStatusCode.Unauthorized);

        await soundcloud.RestoreSessionAsync();

        Assert.Equal(AuthState.SignedOut, soundcloud.AuthStatus.State);
        Assert.Null(store.Token);
    }

    [Fact]
    public async Task OfflineAtLaunchKeepsTheSavedAccount()
    {
        var store = new Store("tok", new AccountInfo("me", id: "42"));
        var (soundcloud, http, _) = Make(store);
        http.Respond = _ => throw new HttpRequestException("offline");

        await soundcloud.RestoreSessionAsync();

        Assert.Equal(AuthState.SignedIn, soundcloud.AuthStatus.State);
        Assert.Equal("tok", store.Token);
        Assert.Equal("me", soundcloud.AuthStatus.Account?.Name);
    }
}
