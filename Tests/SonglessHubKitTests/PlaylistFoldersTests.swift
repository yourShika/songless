import Foundation
import Testing
@testable import SonglessHubKit

/// Folders in Library and pinned service playlists (collections `folder` and `place`). C# twin: PlaylistFoldersTests.cs.
@MainActor
@Suite struct PlaylistFoldersTests {
    @MainActor final class Device {
        var now: Int64 = 1_773_518_400_000
        private(set) var store: SharedRecordStore!
        private(set) var folders: PlaylistFolders!

        init() {
            store = SharedRecordStore(directory: nil, now: { [weak self] in self?.now ?? 0 })
            folders = PlaylistFolders(store)
            store.adopt(hub: "hub", seen: 0)
        }

        /// Both get what the other has and they haven't.
        func meet(_ other: Device) {
            let mine = store.pending(hubNow: now, limit: .max), theirs = other.store.pending(hubNow: now, limit: .max)
            other.store.apply(mine)
            store.apply(theirs)
            store.sent(mine)
            other.store.sent(theirs)
        }
    }

    private let mix = PlaylistRef.mix(UUID(uuidString: "6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162")!)
    private let spotify = PlaylistRef.service("spotify", "37i9dQ:x")
    private let youtube = PlaylistRef.service("youtubeMusic", "PL123")

    @Test func aPlaylistsIdNamesItsService() {
        #expect(mix.id == "mix:6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162")
        #expect(mix.mixID != nil && mix.service == nil)
        #expect(spotify.id == "spotify:37i9dQ:x")
        #expect(spotify.service?.provider == "spotify" && spotify.service?.playlistID == "37i9dQ:x")
        #expect(PlaylistRef(id: "spotify:").service == nil && PlaylistRef(id: "x").service == nil)
    }

    @Test func foldersAreMadeRenamedAndOrdered() throws {
        let device = Device(), folders = device.folders!
        #expect(folders.create("  ") == nil)
        let a = try #require(folders.create(" A ")), b = try #require(folders.create("B"))
        device.now += 60_000
        let c = try #require(folders.create("C"))
        #expect(folders.folders.map(\.name) == ["A", "B", "C"])
        #expect(folders.rename(b.id, to: "Bee") && !folders.rename(b.id, to: "") && !folders.rename("gone", to: "x"))

        #expect(folders.move(c.id, to: 0))
        #expect(folders.folders.map(\.name) == ["C", "A", "Bee"])
        #expect(folders.move(c.id, to: 2))
        #expect(folders.folders.map(\.name) == ["A", "Bee", "C"])
        // Between two often enough that the room between them is used up.
        for i in 0..<60 {
            let last = folders.folders[2]
            #expect(folders.move(last.id, to: 1), "\(i)")
            #expect(folders.folders[1].id == last.id, "\(i)")
        }
        // A new one still comes last, also after a folder from a clock that is ahead.
        _ = folders.create("New")
        #expect(folders.folders.last?.name == "New")
        device.store[.folder].set(FolderRecord(name: "Future", created: device.now + 900_000), for: "F")
        _ = folders.create("Newer")
        #expect(folders.folders.suffix(2).map(\.name) == ["Future", "Newer"])
        _ = a
    }

    /// From a tampered backup, or another device.
    @Test func numbersThatCantBeTrueDontCountAndDontCrash() throws {
        let device = Device(), folders = device.folders!
        let backup = try JSONDecoder().decode(HubJSON.self, from: Data("""
            {"folder": {"A": {"name": "A", "created": 1000, "order": 1e19}, "B": {"name": "B", "created": 9223372036854775807},
                        "C": {"name": "C", "created": 2000, "order": -1e300}, "D": {"name": "D", "created": "x", "order": 3000.5}, "E": {"created": 1}},
             "place": {"spotify:1": {"pinned": 9223372036854775807}, "spotify:2": {"pinned": 1e19, "folder": "A"}, "spotify:3": {"pinned": 5}}}
            """.utf8))
        #expect(device.store.restore(backup) == 8)
        #expect(folders.folders.map(\.name) == ["B", "A", "C", "D"])
        #expect(folders.create("New") != nil && folders.folders.last?.name == "New")
        #expect(folders.move("A", to: 4) && folders.move("B", to: 2) && folders.rename("A", to: "Aa"))
        #expect(folders.folders.map(\.name) == ["C", "D", "B", "New", "Aa"])
        #expect(folders.pinned.map(\.id) == ["spotify:3"] && folders.folder(of: PlaylistRef(id: "spotify:2")) == "A")
        #expect(folders.setPinned(spotify, true) && folders.setPinned(PlaylistRef(id: "spotify:1"), true))
        #expect(folders.pinned.map(\.id) == ["spotify:3", spotify.id, "spotify:1"])
    }

    @Test func playlistsOfAnyServiceGoIntoAFolder() throws {
        let device = Device(), folders = device.folders!
        let a = try #require(folders.create("A")), b = try #require(folders.create("B"))
        #expect(folders.put([mix, spotify, youtube], into: a.id,
                            about: [spotify: ("Zzz", "https://i.scdn.co/x"), youtube: ("abc", "data:image/png;base64,xx")]))
        #expect(folders.playlists(in: a.id) == [mix, youtube, spotify])
        #expect(folders.place(of: spotify)?.title == "Zzz" && folders.place(of: spotify)?.cover == "https://i.scdn.co/x")
        #expect(folders.place(of: youtube)?.cover == nil)
        // In one folder at a time; out of it, nothing is kept.
        #expect(folders.put(mix, into: b.id))
        #expect(folders.folder(of: mix) == b.id && folders.playlists(in: a.id) == [youtube, spotify])
        #expect(folders.put(mix, into: nil) && folders.place(of: mix) == nil)
        #expect(!folders.put(mix, into: "gone") && folders.folder(of: mix) == nil)
    }

    @Test func servicePlaylistsArePinnedInOrder() throws {
        let device = Device(), folders = device.folders!
        let a = try #require(folders.create("A"))
        #expect(folders.setPinned(youtube, true, title: "Y") && folders.setPinned(spotify, true))
        #expect(folders.pinned == [youtube, spotify])
        #expect(!folders.setPinned(mix, true))  // a Songless playlist's pin is its own
        // A pin and a folder are kept apart.
        #expect(folders.put(youtube, into: a.id))
        #expect(folders.setPinned(youtube, false) && folders.pinned == [spotify] && folders.folder(of: youtube) == a.id)
        #expect(folders.pinnedAt(youtube) == nil && folders.pinnedAt(spotify) != nil)
        #expect(folders.place(of: youtube)?.title == "Y")
    }

    @Test func aFolderDeletedOnAnotherDevice() throws {
        let a = Device(), b = Device()
        let folder = try #require(a.folders.create("Road"))
        a.folders.put([mix, spotify], into: folder.id)
        a.meet(b)
        #expect(b.folders.playlists(in: folder.id).count == 2)

        // Deleted on one, a playlist put into it on the other meanwhile: no folder, and the playlists are in none.
        a.now += 1000
        let deleted = try #require(a.folders.delete(folder.id))
        b.now += 2000
        b.folders.put(youtube, into: folder.id)
        a.meet(b)
        for device in [a, b] {
            #expect(device.folders.folders.isEmpty && device.folders.folder(of: youtube) == nil && device.folders.folder(of: mix) == nil)
            #expect(device.folders.playlists(in: folder.id).isEmpty)
        }

        // Undo: everything is in it again, on both.
        a.now += 5000
        #expect(a.folders.restore(deleted))
        a.meet(b)
        #expect(b.folders.folders.map(\.name) == ["Road"])
        #expect(Set(b.folders.playlists(in: folder.id)) == [mix, spotify, youtube])

        // Deleted on one, renamed later on the other: it stays, with what is in it.
        a.now += 1000
        b.now = a.now + 1000
        a.folders.delete(folder.id)
        b.folders.rename(folder.id, to: "Road Trip")
        a.meet(b)
        #expect(a.folders.folders.map(\.name) == ["Road Trip"] && a.folders.playlists(in: folder.id).count == 3)
    }

    @Test func aFullListMakesRoomFromDeletedFolders() throws {
        let device = Device(), folders = device.folders!
        let gone = try #require(folders.create("Gone")), kept = try #require(folders.create("Kept"))
        let many = (0..<SharedSpec<PlaceRecord>.place.cap).map { PlaylistRef.service("spotify", "\($0)") }
        #expect(folders.put(many, into: gone.id))
        #expect(!folders.put(youtube, into: kept.id))
        folders.setPinned(many[7], true)
        folders.delete(gone.id)
        #expect(folders.put(youtube, into: kept.id))
        #expect(folders.playlists(in: kept.id) == [youtube] && folders.pinned == [many[7]])
        #expect(device.store[.place].count == 2)

        for i in 0..<600 { folders.create("\(i)") }
        #expect(folders.folders.count == 500 && !folders.canCreate && folders.create("one more") == nil)
    }

    @Test func anAlbumCanBePinnedButIsNoPlaylist() {
        let device = Device(), folders = device.folders!
        let album = PlaylistRef.album("spotify", "4x:y")
        #expect(album.id == "spotify:album:4x:y")
        #expect(album.service == nil && album.mixID == nil && album.album?.provider == "spotify" && album.album?.albumID == "4x:y")
        #expect(PlaylistRef(id: "spotify:album:").album == nil && spotify.album == nil && mix.album == nil)
        #expect(folders.setPinned(spotify, true) && folders.setPinned(album, true, title: "Album", cover: "https://example.com/a.jpg"))
        #expect(folders.pinned == [spotify, album] && folders.place(of: album)?.title == "Album")
        // Behind a Songless playlist that was pinned by a clock that is ahead.
        #expect(folders.setPinned(youtube, true, after: device.now + 90_000))
        #expect(folders.pinnedAt(youtube) == device.now + 90_001)
    }

    @Test func pinsAreMovedByHand() {
        let now: Int64 = 100_000_000
        let a = PlaylistRef(id: "a:1"), b = PlaylistRef(id: "b:1"), c = PlaylistRef(id: "c:1")
        let pins = [(id: a, at: Int64(50_000)), (id: b, at: Int64(60_500)), (id: c, at: Int64(61_000))]
        #expect(PlaylistFolders.pinOrder(pins, moving: 1, to: 1, now: now).isEmpty)
        #expect(PlaylistFolders.pinOrder(pins, moving: 7, to: 1, now: now).isEmpty)
        #expect(PlaylistFolders.pinOrder(pins, moving: 2, to: 1, now: now) == [c: 51_000])
        #expect(PlaylistFolders.pinOrder(pins, moving: 2, to: 0, now: now) == [c: 49_000])
        #expect(PlaylistFolders.pinOrder(pins, moving: 0, to: 9, now: now) == [a: 62_000])
        // No whole second between the two: all anew, before now.
        #expect(PlaylistFolders.pinOrder(pins, moving: 0, to: 1, now: now) == [b: 99_997_000, a: 99_998_000, c: 99_999_000])

        let device = Device(), folders = device.folders!
        folders.setPinned(spotify, true)
        folders.setPinned(youtube, true)
        folders.setPinTimes([youtube: 5000, mix: 6000, PlaylistRef(id: "spotify:new"): 7000])
        #expect(folders.pinned == [youtube, spotify] && device.store[.place].count == 2)
    }

    @Test func playlistsAreShownWhereTheyBelong() throws {
        let device = Device(), folders = device.folders!
        let a = try #require(folders.create("A")), empty = try #require(folders.create("B"))
        let rest = PlaylistRef.service("soundcloud", "9")
        folders.put([mix, youtube, spotify], into: a.id)
        folders.setPinned(spotify, true)
        let all = [(id: rest, title: "Z"), (id: mix, title: "b 10"), (id: youtube, title: "a"), (id: spotify, title: "C")]
        var shelf = folders.arrange(all, id: \.id, title: \.title, mixPin: { _ in 5 })
        #expect(shelf.pinned.map(\.id) == [mix, spotify])
        #expect(shelf.folders.map(\.folder.id) == [a.id, empty.id])
        #expect(shelf.folders[0].playlists.map(\.id) == [youtube, mix, spotify])
        #expect(shelf.rest.map(\.id) == [rest])
        #expect(folders.placed == [spotify, youtube])
        folders.delete(a.id)
        shelf = folders.arrange(all, id: \.id, title: \.title, mixPin: { _ in 5 })
        #expect(shelf.rest.map(\.id) == [rest, youtube])
        #expect(folders.placed == [spotify])
    }
}
