using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using OpenMusic.Core.Support;
using OpenMusic.LocalApi;

namespace OpenMusic.Core.Tests;

/// <summary>The local interface over real sockets on 127.0.0.1 (a free port): who gets in, what they get, commands.</summary>
public sealed class LocalApiTests : IAsyncLifetime
{
    private sealed class Host : ILocalHost
    {
        public List<LocalCommand> Commands { get; } = [];
        public List<string> Lines { get; } = [];
        public bool Possible { get; set; } = true;
        public bool Fails { get; set; }
        public byte[]? Cover { get; set; } = [1, 2, 3];

        public Task<bool> RunAsync(LocalCommand command)
        {
            if (Fails) throw new InvalidOperationException("secret detail");
            lock (Commands) Commands.Add(command);
            return Task.FromResult(Possible);
        }

        public Task<byte[]?> CoverAsync() => Task.FromResult(Cover);
        public void Log(string line) => Lines.Add(line);
    }

    private static readonly LocalTokens Tokens = LocalTokens.Create();
    private readonly Host _host = new();
    private readonly HttpClient _http = new();
    private LocalServer _server = null!;

    private static LocalStatus Playing(string title = "Song", bool isPrivate = false) => new()
    {
        State = "playing", Private = isPrivate, Track = new LocalTrack { Id = "youtubeMusic:1", Title = title, Artist = "Artist", Duration = 200 },
        Position = 10, Duration = 200, At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Volume = 40, Liked = true, Color = "#112233",
        Next = [new LocalTrack { Id = "spotify:2", Title = "Next" }],
    };

    public async Task InitializeAsync() => _server = await LocalServer.StartAsync(_host, Tokens, Playing(), port: 0);

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
    }

    private string Url(string path, string? token = null) =>
        $"http://127.0.0.1:{_server.Port}{path}" + (token is null ? "" : (path.Contains('?') ? "&" : "?") + "token=" + Uri.EscapeDataString(token));

    private async Task<HttpStatusCode> Ask(string path, string? token, Action<HttpRequestMessage>? change = null, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, Url(path, token));
        change?.Invoke(request);
        using var response = await _http.SendAsync(request);
        return response.StatusCode;
    }

    // MARK: Who gets in

    [Fact]
    public async Task EverythingNeedsAToken()
    {
        foreach (var path in new[] { "/api/status", "/api/cover", "/api/command/next", "/api/ws", "/api/nothing" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await Ask(path, null));
            Assert.Equal(HttpStatusCode.Unauthorized, await Ask(path, "wrong"));
            Assert.Equal(HttpStatusCode.Unauthorized, await Ask(path, ""));
        }
        Assert.Empty(_host.Commands);
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/status", Tokens.View));
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/status", null, r => r.Headers.Authorization = new("Bearer", Tokens.Control)));
        // Two tokens in one address are none.
        Assert.Equal(HttpStatusCode.Unauthorized, await Ask("/api/status?token=x", Tokens.Control));
    }

    [Theory]
    [InlineData("evil.example")]
    [InlineData("evil.example:PORT")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:1")]
    [InlineData("localhost.evil.example:PORT")]
    public async Task AnotherHostNameIsRefusedEvenWithTheToken(string host) =>
        Assert.Equal(HttpStatusCode.Forbidden, await Ask("/api/status", Tokens.Control, r => r.Headers.Host = host.Replace("PORT", $"{_server.Port}")));

    [Fact]
    public async Task OtherSitesAreRefusedAndItsOwnPageIsNot()
    {
        foreach (var origin in new[] { "https://evil.example", "null", "http://127.0.0.1", $"https://127.0.0.1:{_server.Port}", "file://" })
            Assert.Equal(HttpStatusCode.Forbidden, await Ask("/api/command/next", Tokens.Control, r => r.Headers.TryAddWithoutValidation("Origin", origin)));
        foreach (var site in new[] { "cross-site", "same-site" })
            Assert.Equal(HttpStatusCode.Forbidden, await Ask("/api/command/next", Tokens.Control, r => r.Headers.Add("Sec-Fetch-Site", site)));
        Assert.Empty(_host.Commands);
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/status", Tokens.View, r => r.Headers.TryAddWithoutValidation("Origin", $"http://127.0.0.1:{_server.Port}")));
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/status", Tokens.View, r => r.Headers.Add("Sec-Fetch-Site", "same-origin")));
        Assert.Equal(HttpStatusCode.OK, await Ask("/overlay", null, r => r.Headers.Add("Sec-Fetch-Site", "none")));
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/status", Tokens.View, r => r.Headers.Host = $"LOCALHOST:{_server.Port}"));
    }

    [Fact]
    public async Task NoAnswerLetsAnotherSiteRead()
    {
        using var response = await _http.GetAsync(Url("/api/status", Tokens.View));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await Ask("/api/status", Tokens.Control, method: HttpMethod.Options));
    }

    [Fact]
    public void ItListensOnThisPcOnly()
    {
        var listening = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == _server.Port).ToList();
        Assert.All(listening, e => Assert.Equal(IPAddress.Loopback, e.Address));
    }

    [Fact]
    public async Task ATakenPortIsAnIOException() =>
        await Assert.ThrowsAnyAsync<IOException>(() => LocalServer.StartAsync(_host, Tokens, new LocalStatus(), _server.Port));

    // MARK: Status

    [Fact]
    public async Task TheStatusHasTheSongAndCountsThePositionOn()
    {
        var status = await _http.GetFromJsonAsync<JsonElement>(Url("/api/status", Tokens.View));
        Assert.Equal("status", status.GetProperty("type").GetString());
        Assert.True(status.GetProperty("playing").GetBoolean());
        Assert.Equal("Song", status.GetProperty("track").GetProperty("title").GetString());
        Assert.Equal("Next", status.GetProperty("next")[0].GetProperty("title").GetString());
        Assert.Equal(40, status.GetProperty("volume").GetInt32());
        Assert.True(status.GetProperty("liked").GetBoolean());

        var at = DateTimeOffset.FromUnixTimeMilliseconds(1_000_000);
        var playing = Playing() with { At = 1_000_000 };
        Assert.Equal(12.5, playing.For(LocalAccess.View, at.AddSeconds(2.5)).Position);
        Assert.Equal(200, playing.For(LocalAccess.View, at.AddSeconds(900)).Position);
        Assert.Equal(10, (playing with { State = "paused" }).For(LocalAccess.View, at.AddSeconds(9)).Position);
    }

    /// <param name="here">On this PC, or only on a device it plays in sync with.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APrivateSessionShowsItsSongOnlyToWhoMayControl(bool here)
    {
        _server.Publish(Playing(isPrivate: here) with { PrivateElsewhere = !here });
        var seen = await _http.GetStringAsync(Url("/api/status", Tokens.View));
        Assert.DoesNotContain("Song\"", seen);
        Assert.DoesNotContain("Artist", seen);
        Assert.DoesNotContain("Next\"", seen);
        Assert.Contains("\"track\":null", seen);
        Assert.Contains("\"private\":true", seen);
        Assert.DoesNotContain("lsewhere", seen);
        Assert.Equal(HttpStatusCode.NotFound, await Ask("/api/cover", Tokens.View));
        var own = await _http.GetFromJsonAsync<JsonElement>(Url("/api/status", Tokens.Control));
        // What the private command switches: the PC's own session.
        Assert.Equal(here, own.GetProperty("private").GetBoolean());
        Assert.Equal("Song", own.GetProperty("track").GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/cover", Tokens.Control));
    }

    [Fact]
    public async Task TheCoverIsThePictureOrNotFound()
    {
        Assert.Equal(_host.Cover, await _http.GetByteArrayAsync(Url("/api/cover?song=1", Tokens.View)));
        _host.Cover = null;
        Assert.Equal(HttpStatusCode.NotFound, await Ask("/api/cover", Tokens.View));
    }

    [Fact]
    public void ASongKeepsOnlyCoversFromTheWeb()
    {
        var track = new Track { ProviderID = "a", Provider = ProviderId.Spotify, Title = "T", Artists = [], Artwork = Artwork.FromUrl(new Uri("mock://demo/1")) };
        Assert.Null(LocalTrack.From(track).Cover);
        Assert.Equal("https://open.spotify.com/track/a", LocalTrack.From(track).Url);
        Assert.Equal("https://i.example/c.jpg", LocalTrack.From(track, cover: new Uri("https://i.example/c.jpg")).Cover);
    }

    // MARK: Commands

    [Fact]
    public async Task CommandsRunWithGetAndPost()
    {
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/command/next", Tokens.Control));
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/command/volume?level=30", Tokens.Control, method: HttpMethod.Post));
        using var posted = await _http.PostAsJsonAsync(Url("/api/command", Tokens.Control), new { command = "seek", seconds = 42.5 });
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        Assert.Equal(
            [
                Link("next"), new LocalCommand.SetVolume(0.3),
                new LocalCommand.SeekTo(42.5),
            ], _host.Commands);
    }

    [Fact]
    public async Task TheViewTokenMayOnlyLook()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await Ask("/api/command/next", Tokens.View));
        Assert.Equal(HttpStatusCode.Forbidden, await Ask("/api/command/next", Tokens.View, method: HttpMethod.Post));
        Assert.Empty(_host.Commands);
    }

    [Fact]
    public async Task WrongCommandsSaySo()
    {
        Assert.Equal(HttpStatusCode.NotFound, await Ask("/api/command/explode", Tokens.Control));
        Assert.Equal(HttpStatusCode.BadRequest, await Ask("/api/command/volume?level=loud", Tokens.Control));
        Assert.Equal(HttpStatusCode.BadRequest, await Ask("/api/command", Tokens.Control));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await Ask("/api/command/next", Tokens.Control, method: HttpMethod.Delete));
        // What a form on a web page could send.
        using var form = await _http.PostAsync(Url("/api/command", Tokens.Control), new StringContent("{\"command\":\"next\"}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.BadRequest, form.StatusCode);
        _host.Possible = false;
        Assert.Equal(HttpStatusCode.Conflict, await Ask("/api/command/like", Tokens.Control));
        _host.Fails = true;
        using var failed = await _http.GetAsync(Url("/api/command/next", Tokens.Control));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("secret detail", await failed.Content.ReadAsStringAsync());
        Assert.DoesNotContain(_host.Lines, l => l.Contains("secret detail") || l.Contains(Tokens.Control));
    }

    [Fact]
    public async Task ATooLongBodyIsRefused()
    {
        using var content = new StringContent("{\"command\":\"" + new string('a', 20_000) + "\"}", Encoding.UTF8, "application/json");
        try
        {
            using var response = await _http.PostAsync(Url("/api/command", Tokens.Control), content);
            Assert.False(response.IsSuccessStatusCode);
        }
        catch (HttpRequestException)
        {
            // The server answers before it has read everything and closes: whoever still sends may see only that.
        }
        Assert.Empty(_host.Commands);
    }

    private static LocalCommand.Link Link(string link) => new(SonglessCommand.Parse(new Uri("songless://" + link))!);

    public static TheoryData<string, string, LocalCommand?> CommandTexts => new()
    {
        { "seek", "by=-10", new LocalCommand.SeekBy(-10) },
        { "seek", "seconds=0", new LocalCommand.SeekTo(0) },
        { "seek", "seconds=-1", null },
        { "seek", "", null },
        { "like", "", Link("like") },
        { "like", "on=0", new LocalCommand.SetLiked(false) },
        { "like", "on=toggle", new LocalCommand.SetLiked(null) },
        { "like", "on=maybe", null },
        { "volume", "by=-5", new LocalCommand.VolumeBy(-0.05) },
        { "volume", "level=50", new LocalCommand.SetVolume(0.5) },
        { "mute", "", new LocalCommand.Mute(null) },
        { "mute", "on=1", new LocalCommand.Mute(true) },
        { "REPEAT", "mode=one", Link("repeat?mode=one") },
        { "pair", "", null },
        { "signin-callback", "", null },
    };

    [Theory]
    [MemberData(nameof(CommandTexts))]
    public void CommandsParse(string name, string query, LocalCommand? expected) =>
        Assert.Equal(expected, LocalCommand.Parse(name, ServiceLink.Query(new Uri("http://x/?" + query))));

    [Theory]
    [InlineData("playlist?name=Road%20Trip&shuffle=1")]
    [InlineData("mix?name=Discover%20Weekly&service=spotify")]
    [InlineData("play?q=Rock%20%2B%20Roll%20%26%20100%25")]
    [InlineData("open?url=https%3A%2F%2Fopen.spotify.com%2Ftrack%2Fabc")]
    [InlineData("search?q=Queen")]
    [InlineData("sleep?minutes=30")]
    [InlineData("sleep?end=song")]
    [InlineData("liked?shuffle=1")]
    [InlineData("downloads")]
    [InlineData("radio")]
    [InlineData("resume")]
    [InlineData("flow?on=1")]
    [InlineData("private?on=0")]
    public void ALinkAndACommandMeanTheSame(string link)
    {
        Assert.NotNull(Link(link).Command);
        Assert.Equal(Link(link), LocalCommand.Parse(link.Split('?')[0], ServiceLink.Query(new Uri("http://x/?" + link.Split('?').ElementAtOrDefault(1)))));
    }

    // MARK: WebSocket

    private async Task<ClientWebSocket> Connect(string token)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_server.Port}/api/ws?token={Uri.EscapeDataString(token)}"), CancellationToken.None);
        return socket;
    }

    private static async Task<JsonElement> Read(ClientWebSocket socket)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buffer = new byte[64 * 1024];
        var length = 0;
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(length), deadline.Token);
            if (part.MessageType == WebSocketMessageType.Close) return default;
            length += part.Count;
            if (part.EndOfMessage) return JsonDocument.Parse(buffer.AsMemory(0, length)).RootElement;
        }
    }

    private static Task Send(ClientWebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    [Fact]
    public async Task TheSocketSendsTheStatusAndItsChanges()
    {
        using var socket = await Connect(Tokens.View);
        Assert.Equal("Song", (await Read(socket)).GetProperty("track").GetProperty("title").GetString());
        _server.Publish(Playing("Second") with { State = "paused" });
        Assert.Equal("Second", (await Read(socket)).GetProperty("track").GetProperty("title").GetString());
        await Send(socket, "{\"command\":\"next\",\"id\":\"7\"}");
        var answer = await Read(socket);
        Assert.False(answer.GetProperty("ok").GetBoolean());
        Assert.Equal("7", answer.GetProperty("id").GetString());
        Assert.Empty(_host.Commands);
    }

    [Fact]
    public async Task TheSocketTakesCommandsFromTheControlToken()
    {
        _server.Publish(Playing() with { State = "paused" });
        using var socket = await Connect(Tokens.Control);
        await Read(socket);
        await Send(socket, "{\"command\":\"shuffle\",\"on\":true,\"id\":1}");
        var answer = await Read(socket);
        Assert.True(answer.GetProperty("ok").GetBoolean());
        Assert.Equal("1", answer.GetProperty("id").GetString());
        Assert.Equal([Link("shuffle?on=1")], _host.Commands);
        await Send(socket, "nonsense");
        Assert.False((await Read(socket)).GetProperty("ok").GetBoolean());
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
    }

    [Fact]
    public async Task TheSocketRefusesOtherSites()
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "https://evil.example");
        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_server.Port}/api/ws?token={Tokens.Control}"), CancellationToken.None));
    }

    [Fact]
    public async Task NewTokensEndTheOldOnes()
    {
        _server.Publish(Playing() with { State = "paused" });
        using var socket = await Connect(Tokens.Control);
        await Read(socket);
        var fresh = LocalTokens.Create();
        _server.Replace(fresh);
        Assert.Equal(JsonValueKind.Undefined, (await Read(socket)).ValueKind);
        Assert.Equal(HttpStatusCode.Unauthorized, await Ask("/api/status", Tokens.Control));
        Assert.Equal(HttpStatusCode.OK, await Ask("/api/status", fresh.Control));
    }

    // MARK: Overlay, tokens, files

    [Fact]
    public async Task TheOverlayPageIsThereWithoutSecretsAndLoadsOnlyItsOwn()
    {
        foreach (var path in new[] { "/overlay", "/overlay.css", "/overlay.js" })
        {
            using var response = await _http.GetAsync(Url(path));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(Tokens.Control, text);
            Assert.DoesNotContain("innerHTML", text);
            Assert.DoesNotContain("https://", text);
        }
    }

    [Fact]
    public void TokensAreLongDifferentAndSurviveSaving()
    {
        var tokens = LocalTokens.Create();
        Assert.NotEqual(tokens.Control, tokens.View);
        Assert.True(tokens.Control.Length >= 32);
        Assert.Equal(tokens, LocalTokens.Decode(tokens.Encode()));
        Assert.Null(LocalTokens.Decode(null));
        Assert.Null(LocalTokens.Decode("a\nb"u8.ToArray()));
        Assert.DoesNotContain(tokens.Control, tokens.ToString());
        Assert.Equal(LocalAccess.Control, tokens.AccessOf(tokens.Control));
        Assert.Equal(LocalAccess.View, tokens.AccessOf(tokens.View));
        Assert.Equal(LocalAccess.None, tokens.AccessOf(null));
    }

    [Fact]
    public void ATokenInAnAddressIsNotLogged()
    {
        var line = LogRedaction.Redact($"GET http://127.0.0.1:7845/api/status?x=1&token={Tokens.Control} failed, /overlay?look=bar#token={Tokens.View}");
        Assert.DoesNotContain(Tokens.Control, line);
        Assert.DoesNotContain(Tokens.View, line);
        Assert.Contains("x=1", line);
    }

    [Fact]
    public void TheObsFilesFollowTheSongAndEmptyAgain()
    {
        var folder = Path.Combine(Path.GetTempPath(), "songless-obs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new ObsFiles(folder);
            files.Clear();
            Assert.False(Directory.Exists(folder));
            files.WriteTexts(new LocalTrack { Id = "1", Title = "Żółć", Artist = "Ä & Ö", Album = "Album" });
            files.WriteCover([1, 2, 3]);
            Assert.Equal("Żółć – Ä & Ö", File.ReadAllText(Path.Combine(folder, "song.txt")));
            Assert.Equal((byte)0xC5, File.ReadAllBytes(Path.Combine(folder, "title.txt"))[0]); // UTF-8 without a mark
            Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(folder, "cover.png")));
            files.Clear();
            Assert.Equal("", File.ReadAllText(Path.Combine(folder, "song.txt")));
            Assert.Equal(ObsFiles.NoCover, File.ReadAllBytes(Path.Combine(folder, "cover.png")));
            Assert.Equal(6, Directory.GetFiles(folder).Length); // with the mark
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TheObsFilesNeverTouchFilesThatWereThere()
    {
        var folder = Path.Combine(Path.GetTempPath(), "songless-obs-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "cover.png"), [9, 9]);
            File.WriteAllText(Path.Combine(folder, "title.txt"), "mine");
            var song = new LocalTrack { Id = "1", Title = "Song" };
            // The listener's own folder itself is refused, and left alone.
            var refused = new ObsFiles(folder);
            Assert.Throws<IOException>(() => refused.WriteTexts(song));
            Assert.Throws<IOException>(() => refused.WriteCover([1]));
            refused.Clear();
            Assert.Equal(2, Directory.GetFiles(folder).Length);
            // Songless writes into its own folder inside it.
            var files = new ObsFiles(ObsFiles.FolderIn(folder));
            files.WriteTexts(song);
            files.WriteCover([1]);
            Assert.Equal("Song", File.ReadAllText(Path.Combine(files.Folder, "title.txt")));
            // After a crash the files still hold a song: they are known as Songless's.
            new ObsFiles(files.Folder).WriteTexts(song with { Title = "Next" });
            Assert.Equal("Next", File.ReadAllText(Path.Combine(files.Folder, "title.txt")));
            new ObsFiles(files.Folder).Clear();
            Assert.Equal("", File.ReadAllText(Path.Combine(files.Folder, "title.txt")));
            Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "title.txt")));
            Assert.Equal([9, 9], File.ReadAllBytes(Path.Combine(folder, "cover.png")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
