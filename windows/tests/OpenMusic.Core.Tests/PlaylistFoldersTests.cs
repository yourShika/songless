using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>Folders in Library and pinned service playlists (collections <c>folder</c> and <c>place</c>). Swift twin:
/// Tests/SonglessHubKitTests/PlaylistFoldersTests.swift.</summary>
public class PlaylistFoldersTests
{
    private sealed class Device
    {
        public long Now { get; set; } = 1_773_518_400_000;
        public SharedRecordStore Store { get; }
        public PlaylistFolders Folders { get; }

        public Device()
        {
            Store = new SharedRecordStore(null, now: () => Now);
            Folders = new PlaylistFolders(Store);
            Store.Adopt("hub", seen: 0);
        }

        /// <summary>Both get what the other has and they haven't.</summary>
        public void Meet(Device other)
        {
            var mine = Store.Pending(Now, limit: int.MaxValue);
            var theirs = other.Store.Pending(Now, limit: int.MaxValue);
            other.Store.Apply(mine);
            Store.Apply(theirs);
            Store.Sent(mine);
            other.Store.Sent(theirs);
        }
    }

    private static readonly PlaylistRef Mix = PlaylistRef.Mix(Guid.Parse("6a1f3c2e-0b7d-4e59-9c4a-1d2e3f405162"));
    private static readonly PlaylistRef Spotify = PlaylistRef.Service(ProviderId.Spotify, "37i9dQ:x");
    private static readonly PlaylistRef YouTube = PlaylistRef.Service(ProviderId.YouTubeMusic, "PL123");

    private static string Names(PlaylistFolders folders) => string.Join(" ", folders.All.Select(f => f.Name));

    [Fact]
    public void APlaylistsIdNamesItsService()
    {
        Assert.Equal("mix:6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162", Mix.Id);
        Assert.True(Mix.MixId is not null && Mix.ServicePlaylist is null);
        Assert.Equal("spotify:37i9dQ:x", Spotify.Id);
        Assert.Equal("youtubeMusic:PL123", YouTube.Id);
        Assert.Equal(("spotify", "37i9dQ:x"), Spotify.ServicePlaylist);
        Assert.Null(new PlaylistRef("spotify:").ServicePlaylist);
        Assert.Null(new PlaylistRef("x").ServicePlaylist);
    }

    [Fact]
    public void FoldersAreMadeRenamedAndOrdered()
    {
        var device = new Device();
        var folders = device.Folders;
        Assert.Null(folders.Create("  "));
        var a = folders.Create(" A ")!;
        var b = folders.Create("B")!;
        device.Now += 60_000;
        var c = folders.Create("C")!;
        Assert.Equal("A B C", Names(folders));
        Assert.True(folders.Rename(b.Id, "Bee") && !folders.Rename(b.Id, "") && !folders.Rename("gone", "x"));

        Assert.True(folders.Move(c.Id, 0));
        Assert.Equal("C A Bee", Names(folders));
        Assert.True(folders.Move(c.Id, 2));
        Assert.Equal("A Bee C", Names(folders));
        // Between two often enough that the room between them is used up.
        for (var i = 0; i < 60; i++)
        {
            var last = folders.All[2];
            Assert.True(folders.Move(last.Id, 1));
            Assert.Equal(last.Id, folders.All[1].Id);
        }
        // A new one still comes last, also after a folder from a clock that is ahead.
        folders.Create("New");
        Assert.Equal("New", folders.All[^1].Name);
        device.Store.Get(PlaylistFolders.Folders).Set("F", new FolderRecord { Name = "Future", Created = device.Now + 900_000 });
        folders.Create("Newer");
        Assert.EndsWith("Future Newer", Names(folders), StringComparison.Ordinal);
        Assert.Equal("A", folders.Get(a.Id)!.Name);
    }

    [Fact]
    public void PlaylistsOfAnyServiceGoIntoAFolder()
    {
        var folders = new Device().Folders;
        var changes = 0;
        var a = folders.Create("A")!;
        var b = folders.Create("B")!;
        folders.Changed += () => changes++;
        Assert.True(folders.Put([Mix, Spotify, YouTube], a.Id,
            new Dictionary<PlaylistRef, (string, string?)> { [Spotify] = ("Zzz", "https://i.scdn.co/x"), [YouTube] = ("abc", "data:image/png;base64,xx") }));
        Assert.Equal(1, changes);
        Assert.Equal([Mix, YouTube, Spotify], folders.PlaylistsIn(a.Id));
        Assert.Equal(("Zzz", "https://i.scdn.co/x"), (folders.PlaceOf(Spotify)!.Title, folders.PlaceOf(Spotify)!.Cover));
        Assert.Null(folders.PlaceOf(YouTube)!.Cover);
        // In one folder at a time; out of it, nothing is kept.
        Assert.True(folders.Put(Mix, b.Id));
        Assert.Equal(b.Id, folders.FolderOf(Mix));
        Assert.Equal([YouTube, Spotify], folders.PlaylistsIn(a.Id));
        Assert.True(folders.Put(Mix, null) && folders.PlaceOf(Mix) is null);
        Assert.True(!folders.Put(Mix, "gone") && folders.FolderOf(Mix) is null);
    }

    [Fact]
    public void ServicePlaylistsArePinnedInOrder()
    {
        var folders = new Device().Folders;
        var a = folders.Create("A")!;
        Assert.True(folders.SetPinned(YouTube, true, "Y") && folders.SetPinned(Spotify, true));
        Assert.Equal([YouTube, Spotify], folders.Pinned);
        Assert.False(folders.SetPinned(Mix, true)); // a Songless playlist's pin is its own
        // A pin and a folder are kept apart.
        Assert.True(folders.Put(YouTube, a.Id));
        Assert.True(folders.SetPinned(YouTube, false));
        Assert.Equal([Spotify], folders.Pinned);
        Assert.Equal(a.Id, folders.FolderOf(YouTube));
        Assert.True(folders.PinnedAt(YouTube) is null && folders.PinnedAt(Spotify) is not null);
        Assert.Equal("Y", folders.PlaceOf(YouTube)!.Title);
    }

    /// <summary>From a tampered backup, or another device.</summary>
    [Fact]
    public void NumbersThatCantBeTrueDontCountAndDontCrash()
    {
        var device = new Device();
        var folders = device.Folders;
        var backup = SharedRecordStore.FromBackupNode(System.Text.Json.Nodes.JsonNode.Parse("""
            {"folder": {"A": {"name": "A", "created": 1000, "order": 1e19}, "B": {"name": "B", "created": 9223372036854775807},
                        "C": {"name": "C", "created": 2000, "order": -1e300}, "D": {"name": "D", "created": "x", "order": 3000.5}, "E": {"created": 1}},
             "place": {"spotify:1": {"pinned": 9223372036854775807}, "spotify:2": {"pinned": 1e19, "folder": "A"}, "spotify:3": {"pinned": 5}}}
            """));
        Assert.Equal(8, device.Store.Restore(backup));
        Assert.Equal("B A C D", Names(folders));
        Assert.True(folders.Create("New") is not null);
        Assert.Equal("B A C D New", Names(folders));
        Assert.True(folders.Move("A", 4) && folders.Move("B", 2) && folders.Rename("A", "Aa"));
        Assert.Equal("C D B New Aa", Names(folders));
        Assert.Equal(["spotify:3"], folders.Pinned.Select(p => p.Id));
        Assert.Equal("A", folders.FolderOf(new PlaylistRef("spotify:2")));
        Assert.True(folders.SetPinned(Spotify, true) && folders.SetPinned(new PlaylistRef("spotify:1"), true));
        Assert.Equal(["spotify:3", Spotify.Id, "spotify:1"], folders.Pinned.Select(p => p.Id));
    }

    [Fact]
    public void AFolderDeletedOnAnotherDevice()
    {
        Device a = new(), b = new();
        var folder = a.Folders.Create("Road")!;
        a.Folders.Put([Mix, Spotify], folder.Id);
        a.Meet(b);
        Assert.Equal(2, b.Folders.PlaylistsIn(folder.Id).Count);

        // Deleted on one, a playlist put into it on the other meanwhile: no folder, and the playlists are in none.
        a.Now += 1000;
        var deleted = a.Folders.Delete(folder.Id)!;
        b.Now += 2000;
        b.Folders.Put(YouTube, folder.Id);
        a.Meet(b);
        foreach (var device in (Device[])[a, b])
        {
            Assert.Empty(device.Folders.All);
            Assert.True(device.Folders.FolderOf(YouTube) is null && device.Folders.FolderOf(Mix) is null);
            Assert.Empty(device.Folders.PlaylistsIn(folder.Id));
        }

        // Undo: everything is in it again, on both.
        a.Now += 5000;
        Assert.True(a.Folders.Restore(deleted));
        a.Meet(b);
        Assert.Equal("Road", Names(b.Folders));
        Assert.True(b.Folders.PlaylistsIn(folder.Id).ToHashSet().SetEquals([Mix, Spotify, YouTube]));

        // Deleted on one, renamed later on the other: it stays, with what is in it.
        a.Now += 1000;
        b.Now = a.Now + 1000;
        a.Folders.Delete(folder.Id);
        b.Folders.Rename(folder.Id, "Road Trip");
        a.Meet(b);
        Assert.Equal("Road Trip", Names(a.Folders));
        Assert.Equal(3, a.Folders.PlaylistsIn(folder.Id).Count);
    }

    [Fact]
    public void AFullListMakesRoomFromDeletedFolders()
    {
        var device = new Device();
        var folders = device.Folders;
        var gone = folders.Create("Gone")!;
        var kept = folders.Create("Kept")!;
        var many = Enumerable.Range(0, PlaylistFolders.Places.Cap).Select(i => PlaylistRef.Service(ProviderId.Spotify, $"{i}")).ToList();
        Assert.True(folders.Put(many, gone.Id));
        Assert.False(folders.Put(YouTube, kept.Id));
        folders.SetPinned(many[7], true);
        folders.Delete(gone.Id);
        Assert.True(folders.Put(YouTube, kept.Id));
        Assert.Equal([YouTube], folders.PlaylistsIn(kept.Id));
        Assert.Equal([many[7]], folders.Pinned);
        Assert.Equal(2, device.Store.Get(PlaylistFolders.Places).Count);

        for (var i = 0; i < 600; i++) folders.Create($"{i}");
        Assert.True(folders.All.Count == 500 && !folders.CanCreate && folders.Create("one more") is null);
    }

    [Fact]
    public void AnAlbumCanBePinnedButIsNoPlaylist()
    {
        var device = new Device();
        var album = PlaylistRef.Album(ProviderId.Spotify, "4x:y");
        Assert.Equal("spotify:album:4x:y", album.Id);
        Assert.True(album.ServicePlaylist is null && album.MixId is null && album.ServiceAlbum is ("spotify", "4x:y"));
        Assert.True(new PlaylistRef("spotify:album:").ServiceAlbum is null && Spotify.ServiceAlbum is null && Mix.ServiceAlbum is null);
        Assert.True(device.Folders.SetPinned(Spotify, true) && device.Folders.SetPinned(album, true, "Album", "https://example.com/a.jpg"));
        Assert.Equal([Spotify, album], device.Folders.Pinned);
        Assert.Equal("Album", device.Folders.PlaceOf(album)?.Title);
        // Behind a Songless playlist that was pinned by a clock that is ahead.
        Assert.True(device.Folders.SetPinned(YouTube, true, after: device.Now + 90_000));
        Assert.Equal(device.Now + 90_001, device.Folders.PinnedAt(YouTube));
    }

    [Fact]
    public void PinsAreMovedByHand()
    {
        var now = 100_000_000L;
        PlaylistRef A = new("a:1"), B = new("b:1"), C = new("c:1");
        List<(PlaylistRef, long)> pins = [(A, 50_000), (B, 60_500), (C, 61_000)];
        static string Text(IReadOnlyDictionary<PlaylistRef, long> times) => string.Join(" ", times.OrderBy(t => t.Key.Id, StringComparer.Ordinal).Select(t => $"{t.Key.Id}={t.Value}"));
        Assert.Equal("", Text(PlaylistFolders.PinOrder(pins, 1, 1, now)));
        Assert.Equal("", Text(PlaylistFolders.PinOrder(pins, 7, 1, now)));
        Assert.Equal("c:1=51000", Text(PlaylistFolders.PinOrder(pins, 2, 1, now)));
        Assert.Equal("c:1=49000", Text(PlaylistFolders.PinOrder(pins, 2, 0, now)));
        Assert.Equal("a:1=62000", Text(PlaylistFolders.PinOrder(pins, 0, 9, now)));
        // No whole second between the two: all anew, before now.
        Assert.Equal("a:1=99998000 b:1=99997000 c:1=99999000", Text(PlaylistFolders.PinOrder(pins, 0, 1, now)));

        var device = new Device();
        device.Folders.SetPinned(Spotify, true);
        device.Folders.SetPinned(YouTube, true);
        device.Folders.SetPinTimes(new Dictionary<PlaylistRef, long> { [YouTube] = 5000, [Mix] = 6000, [new PlaylistRef("spotify:new")] = 7000 });
        Assert.Equal([YouTube, Spotify], device.Folders.Pinned);
        Assert.Equal(2, device.Store.Get(PlaylistFolders.Places).Count);
    }

    [Fact]
    public void PlaylistsAreShownWhereTheyBelong()
    {
        var device = new Device();
        var folders = device.Folders;
        var a = folders.Create("A")!;
        var empty = folders.Create("B")!;
        var rest = PlaylistRef.Service(ProviderId.SoundCloud, "9");
        folders.Put([Mix, YouTube, Spotify], a.Id);
        folders.SetPinned(Spotify, true);
        (PlaylistRef Id, string Title)[] all = [(rest, "Z"), (Mix, "b 10"), (YouTube, "a"), (Spotify, "C")];
        var shelf = folders.Arrange(all, p => p.Id, p => p.Title, _ => 5);
        Assert.Equal([Mix, Spotify], shelf.Pinned.Select(p => p.Id));
        Assert.Equal([a.Id, empty.Id], shelf.Folders.Select(f => f.Folder.Id));
        Assert.Equal([YouTube, Mix, Spotify], shelf.Folders[0].Playlists.Select(p => p.Id));
        Assert.Equal([rest], shelf.Rest.Select(p => p.Id));
        Assert.Equal([Spotify, YouTube], folders.Placed);
        folders.Delete(a.Id);
        Assert.Equal([rest, YouTube], folders.Arrange(all, p => p.Id, p => p.Title, _ => 5).Rest.Select(p => p.Id));
        Assert.Equal([Spotify], folders.Placed);
    }
}
