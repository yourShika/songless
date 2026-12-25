using System.Net;
using System.Text;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using Songless.Devices;
using Songless.Hub;
using Songless.Hub.Client;
using H = Songless.Hub.Protocol;

namespace OpenMusic.Core.Tests;

/// <summary>What the listener's devices give each other before a service is asked (hub/PROTOCOL.md 7e), between two devices
/// over a real hub. PackTests.swift has the same cases without one.</summary>
public sealed class PackTests : IAsyncLifetime
{
    /// <summary>One device with all its stores, put together as the apps do it.</summary>
    private sealed class Device : IAsyncDisposable
    {
        public readonly string Folder;
        public readonly LyricsLibrary Lyrics;
        public readonly PlayedSongs Played;
        public readonly MockProvider Service = new(ProviderId.YouTubeMusic);
        public readonly KeptPages Pages;
        public readonly PackExchange Packs;
        public readonly PlayedElsewhere Elsewhere;
        public readonly YouTubeMusicProvider YouTube;
        public readonly List<string> Asked = [];
        public readonly List<string> Said = [];
        public bool IsPrivate;
        /// <summary>Before it looks for what another device asks it for.</summary>
        public Action? BeforeGiving;
        public HubClient Client = null!;
        public string Canvases => Path.Combine(Folder, "canvas");
        public long Now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private sealed class NoNetwork : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("no network in tests");
        }

        public Device(string folder)
        {
            Folder = folder;
            Directory.CreateDirectory(folder);
            Lyrics = new(Path.Combine(folder, "lyrics"));
            Played = new(Path.Combine(folder, "played"), PlayedSongs.Megabyte * 10, freeSpace: _ => null);
            Packs = new(Path.Combine(folder, "packs"), () => IsPrivate ? null : Client, Find) { Log = Said.Add };
            Pages = new(Path.Combine(folder, "pages"), _ => "me", () => Now) { Packs = Packs, IsOn = () => !IsPrivate };
            Elsewhere = new(Played, Packs, ["m4a"]);
            YouTube = new(new YouTubeMusicProviderOptions { Handler = new NoNetwork() })
            {
                CanvasChoices = new CanvasChoices(Path.Combine(folder, "choices.json")),
                CanvasElsewhere = (song, choice, ct) => SongPacks.AskCanvasAsync(Packs, song, choice, ct),
            };
        }

        private H.SongPack? Find(string key)
        {
            lock (Asked) Asked.Add(key);
            BeforeGiving?.Invoke();
            return key.Split(':', 2) switch
            {
                ["lyrics", var id] => SongPacks.Lyrics(Lyrics, id),
                ["canvas", var id] => SongPacks.Canvas(YouTube, Canvases, id, _ => Stretch),
                _ => Pages.Give(key),
            };
        }

        public (double, double)? Stretch;

        public async Task JoinAsync(SonglessHub hub, string name, string kind)
        {
            var giver = new SongFileGiver(id => PackExchange.IsPack(id) ? Packs.Give(id) : SongPacks.Played(Played, id), () => true);
            var options = new HubClientOptions { SongHandler = giver.AnswerAsync, Device = new H.DeviceInfo { Name = name, Kind = kind, Commands = [H.SongFiles.Gives, H.SongPack.Gives] } };
            Client = new HubClient(await HubPairing.PairAsync(new Uri($"https://127.0.0.1:{hub.Port}"), hub.CreatePairingCode().Code, options.Device, hub.Fingerprint), options);
            Client.Start();
            await Client.WaitUntilConnectedAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            YouTube.Dispose();
        }
    }

    private readonly string _directory = Directory.CreateTempSubdirectory("songless-packs").FullName;
    private SonglessHub _hub = null!;
    private Device _pc = null!, _phone = null!;

    public async Task InitializeAsync()
    {
        _hub = await SonglessHub.StartAsync(new HubOptions
        {
            DataDirectory = Path.Combine(_directory, "hub"), Port = 0, BindAddress = "127.0.0.1", Tls = HubTlsMode.SelfSigned, Mdns = false, PairingCodeWhenEmpty = false,
        });
        _pc = new(Path.Combine(_directory, "pc"));
        _phone = new(Path.Combine(_directory, "phone"));
        await _pc.JoinAsync(_hub, "PC", H.DeviceKinds.Pc);
        await _phone.JoinAsync(_hub, "Phone", H.DeviceKinds.IPhone);
        for (var i = 0; i < 100 && (_pc.Client.Devices.Count(d => d.Online) < 2 || _phone.Client.Devices.Count(d => d.Online) < 2); i++) await Task.Delay(50);
    }

    public async Task DisposeAsync()
    {
        await _pc.DisposeAsync();
        await _phone.DisposeAsync();
        await _hub.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }

    private static Track Song(string id) => new() { Provider = ProviderId.YouTubeMusic, ProviderID = id, Title = "Song " + id, Artists = [new ArtistRef(null, "Artist")], Duration = 200 };
    private static Lyrics Lines(double? time = 1) => new([new(time, "First test line"), new(time + 4, "Second test line")], "LRCLIB");

    // ---- Lyrics

    [Fact]
    public async Task Lyrics_come_from_the_other_device_with_their_date()
    {
        var at = DateTimeOffset.UtcNow.AddDays(-12);
        await _pc.Lyrics.KeepAsync(Song("a"), Lines(), at: at);
        var found = await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:a", null);
        Assert.Equal("First test line", found!.Value.Lyrics.Lines[0].Text);
        Assert.Equal("LRCLIB", found.Value.Lyrics.Source);
        Assert.InRange((found.Value.At - at).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Contains(_phone.Said, s => s.Contains("a pack (lyrics) came", StringComparison.Ordinal));
        // A version chosen by hand is another matter, and so are lyrics nobody has.
        Assert.Null(await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:a", "lrclib:5"));
        Assert.Null(await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:b", null));
    }

    [Fact]
    public async Task Only_lyrics_that_would_do_if_they_were_kept_here_are_taken()
    {
        await _pc.Lyrics.KeepAsync(Song("old"), Lines(), at: DateTimeOffset.UtcNow.AddDays(-40));
        await _pc.Lyrics.KeepAsync(Song("plain"), Lines(null));
        await _pc.Lyrics.KeepAsync(Song("words"), new([new(1, "<00:01.00> First <00:02.00> line")], "LRCLIB"));
        await _pc.Lyrics.KeepAsync(Song("chosen"), Lines(null), "lrclib:5", DateTimeOffset.UtcNow.AddDays(-400));
        foreach (var id in new[] { "old", "plain", "words", "chosen" }) Assert.Null(await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:" + id, null));
        Assert.NotNull(await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:chosen", "lrclib:5"));
    }

    [Fact]
    public async Task Nothing_goes_or_comes_in_a_private_session()
    {
        await _pc.Lyrics.KeepAsync(Song("a"), Lines());
        _phone.IsPrivate = true;
        Assert.Null(await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:a", null));
        Assert.Empty(_pc.Asked);
        (_phone.IsPrivate, _pc.IsPrivate) = (false, true);
        Assert.Null(await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:a", null));
        Assert.Empty(_pc.Asked);
    }

    [Fact]
    public async Task No_further_device_is_asked_once_a_private_session_begins()
    {
        await using var tablet = new Device(Path.Combine(_directory, "tablet"));
        await tablet.JoinAsync(_hub, "Tablet", H.DeviceKinds.IPhone);
        for (var i = 0; i < 100 && _phone.Client.Devices.Count(d => d.Online) < 3; i++) await Task.Delay(50);
        // It has them, but the PC is asked first.
        await tablet.Lyrics.KeepAsync(Song("a"), Lines());
        _pc.BeforeGiving = () => _phone.IsPrivate = true;
        Assert.Null(await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:a", null));
        Assert.Single(_pc.Asked);
        Assert.Empty(tablet.Asked);
        (_phone.IsPrivate, _pc.BeforeGiving) = (false, null);
        Assert.NotNull(await SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:a", null));
    }

    [Fact]
    public async Task What_waits_for_its_turn_is_not_asked_for_once_a_private_session_begins()
    {
        using var go = new ManualResetEventSlim();
        _pc.BeforeGiving = () => go.Wait(TimeSpan.FromSeconds(10));
        // Two at a time.
        var asks = new[] { "a", "b", "c" }.Select(id => SongPacks.AskLyricsAsync(_phone.Packs, "youtubeMusic:" + id, null)).ToList();
        _phone.IsPrivate = true;
        go.Set();
        await Task.WhenAll(asks);
        lock (_pc.Asked) Assert.DoesNotContain("lyrics:youtubeMusic:c", _pc.Asked);
    }

    // ---- Canvas

    private static byte[] Clip(int size, byte fill)
    {
        var bytes = Enumerable.Repeat(fill, size).ToArray();
        new byte[] { 0, 0, 0, 24 }.Concat(Encoding.ASCII.GetBytes("ftypisom")).ToArray().CopyTo(bytes, 0);
        return bytes;
    }

    [Fact]
    public async Task A_Canvas_comes_from_the_other_device_and_stays()
    {
        Directory.CreateDirectory(_pc.Canvases);
        // More than one part.
        var clip = Clip(900_000, 7);
        File.WriteAllBytes(Path.Combine(_pc.Canvases, "abcdefghijk.mp4"), clip);
        File.WriteAllText(Path.Combine(_pc.Canvases, "index.json"), """{"youtubeMusic:a":"abcdefghijk"}""");
        var got = Assert.IsType<CanvasClip.File>(await _phone.YouTube.CanvasClipAsync(Song("a"), _phone.Canvases));
        Assert.Equal(Path.Combine(_phone.Canvases, "abcdefghijk.mp4"), got.Path);
        Assert.Equal(clip, File.ReadAllBytes(got.Path));
        Assert.Single(Directory.GetFiles(_phone.Canvases, "*.mp4"));
        // The next time nobody is asked, and this device can give it on.
        _pc.Asked.Clear();
        Assert.IsType<CanvasClip.File>(await _phone.YouTube.CanvasClipAsync(Song("a"), _phone.Canvases));
        Assert.Empty(_pc.Asked);
        Assert.Equal("abcdefghijk", _phone.YouTube.SavedCanvas("youtubeMusic:a", _phone.Canvases)!.Value.VideoId);
    }

    [Fact]
    public async Task A_chosen_Canvas_is_only_taken_for_the_same_choice()
    {
        var choice = new CanvasChoice.Video("abcdefghijk", 12, 8, 0.5);
        Assert.True(_pc.YouTube.CanvasChoices!.Set(choice, "youtubeMusic:a"));
        Directory.CreateDirectory(_pc.Canvases);
        File.WriteAllBytes(YouTubeMusicProvider.ChosenFile(_pc.Canvases, choice), Clip(5000, 3));
        // The phone still has the automatic one: that isn't this clip.
        Assert.Null(await SongPacks.AskCanvasAsync(_phone.Packs, "youtubeMusic:a", null, default));
        Assert.True(_phone.YouTube.CanvasChoices!.Set(choice, "youtubeMusic:a"));
        var got = Assert.IsType<CanvasClip.File>(await _phone.YouTube.CanvasClipAsync(Song("a"), _phone.Canvases));
        Assert.Equal(YouTubeMusicProvider.ChosenFile(_phone.Canvases, choice), got.Path);
        // A saved file with more in it than the stretch is cut here.
        _pc.Stretch = (1.5, 8);
        File.Delete(got.Path);
        (double, double)? cut = null;
        _phone.YouTube.CanvasTrim = (source, start, length, target, _) => { cut = (start, length); File.Copy(source, target); return Task.CompletedTask; };
        // (What was given a moment ago is given again for a minute.)
        _pc.Packs.ForgetGiven();
        Assert.NotNull(await _phone.YouTube.CanvasClipAsync(Song("a"), _phone.Canvases));
        Assert.Equal((1.5, 8.0), cut);
    }

    [Theory]
    [InlineData("../../evil00", 5000, true)]
    [InlineData("abcdefghijk", 20, true)]
    [InlineData("abcdefghijk", 5000, false)]
    public async Task What_is_no_clip_is_not_saved(string video, int size, bool mp4)
    {
        _phone.YouTube.CanvasElsewhere = (_, _, _) => Task.FromResult<CanvasPiece?>(new(video, mp4 ? Clip(size, 1) : new byte[size]));
        Assert.Null(await _phone.YouTube.CanvasClipAsync(Song("a") with { Title = "" }, _phone.Canvases));
        Assert.Empty(Directory.Exists(_phone.Canvases) ? Directory.GetFiles(_phone.Canvases, "*.mp4") : []);
    }

    // ---- Playlists and albums

    [Fact]
    public async Task A_playlist_comes_from_disk_then_from_the_other_device_then_from_the_service()
    {
        var id = _pc.Service.Catalog.Playlists.First(p => !p.IsLikedSongs).ProviderID;
        _pc.Service.Catalog.PlaylistTracks[id] = [.. _pc.Service.Catalog.AllTracks.Take(60)];
        var detail = await _pc.Pages.PlaylistAsync(_pc.Service, id);
        var songs = detail.Tracks.ToList();
        for (var next = detail.Continuation; next is not null;)
        {
            // Not whole yet: the other device doesn't get it.
            Assert.Null(_pc.Pages.Give(KeptPages.PlaylistKey(ProviderId.YouTubeMusic, id)));
            var page = await _pc.Pages.TracksAsync(_pc.Service, next);
            songs.AddRange(page.Items);
            next = page.Continuation;
        }
        var asked = _pc.Service.PlaylistReads.Count;
        var again = await _pc.Pages.PlaylistAsync(_pc.Service, id);
        Assert.Equal(asked, _pc.Service.PlaylistReads.Count);
        Assert.Null(again.Continuation);
        Assert.Equal(songs.Select(t => t.Id), again.Tracks.Select(t => t.Id));
        Assert.Equal(detail.Playlist.Title, again.Playlist.Title);

        var there = await _phone.Pages.PlaylistAsync(_phone.Service, id);
        Assert.Empty(_phone.Service.PlaylistReads);
        Assert.Equal(songs.Select(t => t.Id), there.Tracks.Select(t => t.Id));
        // As it is now: the service.
        await _phone.Pages.PlaylistAsync(_phone.Service, id, fresh: true);
        Assert.Equal([$"fresh {id}"], _phone.Service.PlaylistReads);
    }

    [Fact]
    public async Task A_playlist_that_was_changed_or_is_old_is_asked_for_again()
    {
        _phone.IsPrivate = false;
        var id = _pc.Service.Catalog.Playlists.First(p => !p.IsLikedSongs).ProviderID;
        var key = KeptPages.PlaylistKey(ProviderId.YouTubeMusic, id);
        await _pc.Pages.PlaylistAsync(_pc.Service, id);
        _pc.Pages.Forget(key);
        await _pc.Pages.PlaylistAsync(_pc.Service, id);
        Assert.Equal(2, _pc.Service.PlaylistReads.Count);
        _pc.Now += (long)KeptPages.PlaylistAge.TotalMilliseconds;
        await _pc.Pages.PlaylistAsync(_pc.Service, id);
        Assert.Equal(3, _pc.Service.PlaylistReads.Count);
        // In a Private Session as if there were nothing.
        _pc.IsPrivate = true;
        await _pc.Pages.PlaylistAsync(_pc.Service, id);
        Assert.Equal(4, _pc.Service.PlaylistReads.Count);
    }

    [Fact]
    public async Task An_album_stays_the_same()
    {
        var id = _pc.Service.Catalog.Albums[0].ProviderID;
        var detail = await _pc.Pages.AlbumAsync(_pc.Service, id);
        var there = await _phone.Pages.AlbumAsync(_phone.Service, id);
        Assert.Contains(_phone.Said, s => s.Contains("a pack (album) came", StringComparison.Ordinal));
        Assert.Equal(detail.Tracks.Select(t => t.Id), there.Tracks.Select(t => t.Id));
        Assert.Equal((detail.Album.Title, detail.Summary, detail.Footnote), (there.Album.Title, there.Summary, there.Footnote));
        Assert.Equal(detail.MoreByArtist.Select(a => a.Id), there.MoreByArtist.Select(a => a.Id));
    }

    [Fact]
    public void Own_lists_and_mixes_are_not_kept()
    {
        foreach (var id in new[] { "LM", "LL", "SE", "RDCLAK5uy", "VLRDAMVMabc", "spotify:user:x:collection", "" }) Assert.False(KeptPages.IsLasting(id), id);
        foreach (var id in new[] { "VLPLabc", "PLabc", "37i9dQZF1DX", "OLAK5uy_abc", "MPREb_abc" }) Assert.True(KeptPages.IsLasting(id), id);
    }

    // ---- Songs

    private static Task<bool> Keep(PlayedSongs songs, string id, int size) => songs.KeepAsync(Song(id), _ =>
    {
        File.WriteAllBytes(Path.Combine(songs.Folder, id + ".m4a"), [.. Enumerable.Range(0, size).Select(i => (byte)i)]);
        return Task.FromResult(new PlayedSongs.Fetched(id + ".m4a", size, 201.5, -9.5));
    });

    [Fact]
    public async Task A_song_played_there_plays_here_without_its_service()
    {
        await Keep(_pc.Played, "a", 700_000);
        // Several ask at once: it comes once.
        var all = await Task.WhenAll(_phone.Elsewhere.StreamAsync(Song("a")), _phone.Elsewhere.StreamAsync(Song("a")), _phone.Elsewhere.StreamAsync(Song("a")));
        Assert.All(all, s => Assert.Equal((201.5, -9.5), (s!.Duration, s.LoudnessDb)));
        Assert.Equal(File.ReadAllBytes(Path.Combine(_pc.Played.Folder, "a.m4a")), File.ReadAllBytes(all[0]!.Url.LocalPath));
        Assert.Equal(1, _phone.Played.Count);
        Assert.Single(_phone.Said);
        Assert.Null(await _phone.Elsewhere.StreamAsync(Song("b")));
        // Nobody had it, and its service may still be asked.
        Assert.True(_phone.Played.Wants(Song("b")));
        Assert.True(await Keep(_phone.Played, "b", 100));
    }

    /// <summary>As the iPhone keeps YouTube's files: in fragments, which Windows' player answers with a jump to the end.</summary>
    [Fact]
    public async Task A_song_in_fragments_is_written_flat_before_it_plays_here()
    {
        var pieces = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fmp4_sine.m4a"));
        Task<bool> Kept(string id, byte[] file) => _pc.Played.KeepAsync(Song(id), _ =>
        {
            File.WriteAllBytes(Path.Combine(_pc.Played.Folder, id + ".m4a"), file);
            return Task.FromResult(new PlayedSongs.Fetched(id + ".m4a", file.Length, 6, -9.5));
        });
        Assert.True(await Kept("whole", pieces));
        Assert.True(await Kept("cut", pieces[..(pieces.Length / 2)]));
        var path = (await _phone.Elsewhere.StreamAsync(Song("whole")))!.Url.LocalPath;
        Assert.False(OpenMusic.Providers.YouTube.Playback.FragmentedMp4File.IsFragmented(path));
        Assert.Equal(new FileInfo(path).Length, _phone.Played.TotalBytes);
        // One that can't be written flat isn't taken: its service is asked.
        Assert.Null(await _phone.Elsewhere.StreamAsync(Song("cut")));
        Assert.Equal(1, _phone.Played.Count);
        Assert.Single(Directory.GetFiles(_phone.Played.Folder, "*.m4a"));
    }

    [Fact]
    public async Task A_device_that_does_not_answer_is_not_waited_for_again()
    {
        var slow = new PackExchange(Path.Combine(_directory, "slow"), () => _pc.Client, _ => { Thread.Sleep(1500); return null; });
        await _pc.Client.DisposeAsync();
        var giver = new SongFileGiver(id => slow.Give(id), () => true);
        var options = new HubClientOptions { SongHandler = giver.AnswerAsync, Device = new H.DeviceInfo { Name = "PC 2", Kind = H.DeviceKinds.Pc, Commands = [H.SongPack.Gives] } };
        _pc.Client = new HubClient(await HubPairing.PairAsync(new Uri($"https://127.0.0.1:{_hub.Port}"), _hub.CreatePairingCode().Code, options.Device, _hub.Fingerprint), options);
        _pc.Client.Start();
        for (var i = 0; i < 100 && !_phone.Client.Devices.Any(d => d.Online && d.Name == "PC 2"); i++) await Task.Delay(50);
        Assert.Null(await _phone.Packs.AskAsync("lyrics:x", TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await _phone.Packs.AskAsync("lyrics:x", TimeSpan.FromMilliseconds(1000), TimeSpan.FromSeconds(1)));
        Assert.True(clock.ElapsedMilliseconds < 200, $"waited {clock.ElapsedMilliseconds} ms");
    }

    // ---- The other language

    /// <summary>A playlist's and a song's pack as the iPhone writes them (PackTests.swift has these apps').</summary>
    [Fact]
    public void Packs_of_the_iPhone_are_read()
    {
        var detail = KeptPages.ToPlaylist(H.SongPack.Read(Convert.FromBase64String("U0xQMaUAAAB7Iml0ZW1zIjpbeyJhdCI6MTcwMDAwMDAwMDUwMCwiaW5mbyI6eyJjb250aW51YXRpb24iOiJtb3JlIiwib3duIjoiMSJ9LCJraW5kIjoicGxheWxpc3QiLCJzaXplIjoxMDR9LHsia2luZCI6InRyYWNrcyIsInNpemUiOjE3MX1dLCJrZXkiOiJwbGF5bGlzdDp5b3V0dWJlTXVzaWM6UEwxIn17InByb3ZpZGVyIjoieW91dHViZU11c2ljIiwiaXNFZGl0YWJsZSI6dHJ1ZSwidHJhY2tDb3VudCI6MSwidGl0bGUiOiJNaXgiLCJwcm92aWRlcklEIjoiUEwxIiwiZXh0cmEiOnt9fVt7ImR1cmF0aW9uIjoyMDAuNSwidGl0bGUiOiJBIiwicHJvdmlkZXIiOiJ5b3V0dWJlTXVzaWMiLCJwcm92aWRlcklEIjoiYSIsImlzRXhwbGljaXQiOmZhbHNlLCJpc1BsYXlhYmxlIjp0cnVlLCJhcnRpc3RzIjpbeyJpZCI6IlVDMSIsIm5hbWUiOiJBcnRpc3QifV0sImV4dHJhIjp7ImsiOiJ2In19XQ=="))!)!;
        Assert.Equal(("Mix", true, 1, "more"), (detail.Playlist.Title, detail.Playlist.IsEditable, detail.Playlist.TrackCount, detail.Continuation));
        var track = Assert.Single(detail.Tracks);
        Assert.Equal(("youtubeMusic:a", 200.5, "Artist", "UC1", "v"), (track.Id, track.Duration, track.Artists[0].Name, track.Artists[0].Id, track.Extra["k"]));
        var lyrics = SongPacks.Read(H.SongPack.Read(Convert.FromBase64String("U0xQMXUAAAB7Iml0ZW1zIjpbeyJhdCI6MTcwMDAwMDAwMDUwMCwiaW5mbyI6eyJjaG9pY2UiOiJscmNsaWI6NSJ9LCJraW5kIjoibHlyaWNzIiwic2l6ZSI6ODl9XSwia2V5IjoibHlyaWNzOnlvdXR1YmVNdXNpYzphIn17ImxpbmVzIjpbeyJ0ZXh0IjoiRmlyc3QgdGVzdCBsaW5lIiwidGltZSI6MS41fSx7InRleHQiOiJQbGFpbiBsaW5lIn1dLCJzb3VyY2UiOiJMUkNMSUIifQ=="))!, "lrclib:5", DateTimeOffset.UtcNow)!.Value;
        Assert.Equal([(1.5, "First test line"), (null, "Plain line")], lyrics.Lyrics.Lines.Select(l => (l.Time, l.Text)));
        Assert.Equal(1_700_000_000_500, lyrics.At.ToUnixTimeMilliseconds());
    }

    /// <summary>What PackTests.swift reads.</summary>
    [Fact]
    public void Packs_for_the_iPhone()
    {
        var a = new Track { Provider = ProviderId.YouTubeMusic, ProviderID = "a", Title = "A", Artists = [new ArtistRef("UC1", "Artist")], Duration = 200.5, Extra = new Dictionary<string, string> { ["k"] = "v" } };
        var detail = new PlaylistDetail(new Playlist { Provider = ProviderId.YouTubeMusic, ProviderID = "PL1", Title = "Mix", TrackCount = 2, IsEditable = true }, [a, Song("b")]) { Continuation = "more", EntryCount = 2 };
        var pack = KeptPages.Pack("playlist:youtubeMusic:PL1", detail, 1_700_000_000_500);
        Assert.Equal(detail.Tracks.Select(t => t.Id), KeptPages.ToPlaylist(H.SongPack.Read(pack.ToBytes())!)!.Tracks.Select(t => t.Id));
    }
}
