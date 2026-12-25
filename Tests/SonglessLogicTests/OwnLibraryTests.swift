import Foundation
import Testing
@testable import SonglessLogic

/// `own-files.json`, checking folders and the songs made from both. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/OwnLibraryTests.cs; both read Fixtures/own-files.json and own-scan.json.
@Suite struct OwnLibraryTests {
    private struct Files: Decodable {
        struct Read: Decodable {
            struct Expect: Decodable {
                var roots: [String], songs: [String], states: [String: String], hidden: [String], refused: [[String]], skipped: Int
            }
            var name: String, expect: Expect
        }
        struct Made: Decodable { var song: String, expect: Track }
        struct Received: Decodable { var name: String, id: String, images: [URL], expect: [URL] }
        struct Web: Decodable {
            struct Image: Decodable {
                var url: URL, width: Int?
                init(from decoder: any Decoder) throws {
                    var c = try decoder.unkeyedContainer()
                    url = try c.decode(URL.self)
                    width = try c.decodeIfPresent(Int.self)
                }
            }
            var name: String, images: [Image], minPixels: Int, expect: URL?
        }
        struct StandIn: Decodable {
            struct Shared: Decodable { var id: String, title: String, artwork: URL? }
            var song: String, standIn: Track?, shared: Shared?
        }
        var reads: [Read], tracks: [Made], received: [Received], web: [Web], standIns: [StandIn], canvases: [Canvas]
        struct Canvas: Decodable {
            var name: String, isChosen: Bool, hasArtist: Bool, isRemoved: Bool, looksUp: Bool, isPrivate: Bool, expect: String
        }
    }

    private let files: Files
    private let raw: [String: Any]
    private let golden: Data

    init() throws {
        let data = try fixture("own-files")
        files = try JSONDecoder().decode(Files.self, from: data)
        raw = try #require(try JSONSerialization.jsonObject(with: data) as? [String: Any])
        golden = try JSONSerialization.data(withJSONObject: #require(raw["golden"]))
    }

    private static func same(_ a: Data, _ b: Data) throws -> Bool {
        try #require(try JSONSerialization.jsonObject(with: a) as? NSDictionary) == #require(try JSONSerialization.jsonObject(with: b) as? NSDictionary)
    }

    @Test func readAndWrittenAgainItIsTheSame() throws {
        let read = try OwnLibrary.decode(golden)
        #expect(read.skipped == 0)
        let written = try read.value.encoded()
        #expect(try Self.same(written, golden))
        #expect(try OwnLibrary.decode(written).value.encoded() == written)
        // Whole numbers without a fraction, keys sorted, addresses as they are.
        let text = String(decoding: written, as: UTF8.self)
        #expect(text.hasPrefix("{\"hidden\":[") && text.hasSuffix(",\"version\":1}"))
        #expect(text.contains("\"seconds\":60,\"state\"") && text.contains("\"https://i.ytimg.com/vi/yt1/hqdefault.jpg\""))
    }

    @Test func whatCantBeReadCostsOnlyItself() throws {
        let entries = try #require(raw["reads"] as? [[String: Any]])
        for (c, entry) in zip(files.reads, entries) {
            guard let file = entry["file"] else {
                #expect(throws: (any Error).self, "\(c.name)") { try OwnLibrary.decode(Data((entry["raw"] as? String ?? "").utf8)) }
                continue
            }
            let (library, skipped) = try OwnLibrary.decode(JSONSerialization.data(withJSONObject: file))
            #expect(library.roots.map(\.id) == c.expect.roots, "\(c.name)")
            #expect(library.songs.all.map(\.id) == c.expect.songs, "\(c.name)")
            let states = library.songs.all.filter { $0.state != .ok }.map { ($0.id, $0.state.rawValue) }
            #expect(Dictionary(uniqueKeysWithValues: states) == c.expect.states, "\(c.name)")
            #expect(library.songs.hidden.sorted() == c.expect.hidden.sorted(), "\(c.name)")
            #expect(library.songs.refused.map { [$0.place.path, $0.why.rawValue] } == c.expect.refused, "\(c.name)")
            #expect(skipped == c.expect.skipped, "\(c.name)")
        }
        // A kind of folder from a later version is written as it was.
        let later = try OwnLibrary.decode(Data(#"{"roots":[{"id":"R-9","kind":"satellite","name":"X"}]}"#.utf8)).value
        #expect(String(decoding: try later.encoded(), as: UTF8.self).contains("\"kind\":\"satellite\""))
    }

    @Test func aSongIsWhatPlaylistsHold() throws {
        let library = try OwnLibrary.decode(golden).value
        for c in files.tracks { #expect(library.track(c.song) == c.expect, "\(c.song)") }
        #expect(library.track("local:unknown") == nil)
        for c in files.standIns {
            let song = try #require(library.song(c.song))
            #expect(OwnShare.standIn(song.track, song.link) == c.standIn, "\(c.song)")
            // It has a match, not versions: Now Playing doesn't offer to look for some.
            #expect(!StandInMatch.hasVersions(OwnShare.standIn(song.track, song.link)), "\(c.song)")
            let shared = OwnShare.shared(song.link)
            #expect(shared?.id == c.shared?.id && shared?.title == c.shared?.title && shared?.artwork?.webURL(minPixels: 600) == c.shared?.artwork, "\(c.song)")
        }
    }

    @Test func aCanvasIsLookedForOnlyWhenTheListenerAllowsIt() {
        #expect(files.canvases.count == 13)
        for c in files.canvases {
            let from = OwnShare.canvas(isChosen: c.isChosen, hasArtist: c.hasArtist, isRemoved: c.isRemoved, looksUp: c.looksUp, isPrivate: c.isPrivate)
            #expect(from.rawValue == c.expect, "\(c.name)")
        }
    }

    @MainActor @Test func aLookupEndsWhenNobodyMayBeAskedAnyMore() async throws {
        // Songs from services: nothing is set, nothing ends.
        try await OwnLookup.check()
        try await OwnLookup.$mayAsk.withValue({ true }) { try await OwnLookup.check() }
        await #expect(throws: OwnLookup.Ended.self) {
            // Also in a task of its own, as lyrics are asked for.
            try await OwnLookup.$mayAsk.withValue({ false }) { try await Task { try await OwnLookup.check() }.value }
        }
    }

    @Test func aSongFromElsewhereGetsItsOwnAddress() {
        for c in files.received {
            let track = Track(id: c.id, images: c.images)
            #expect(OwnCover.received(track).artwork?.images.map(\.url) == c.expect, "\(c.name)")
            #expect(OwnCover.received(OwnCover.received(track)) == OwnCover.received(track))
        }
        for c in files.web {
            #expect(Artwork(images: c.images.map { ArtworkImage(url: $0.url, width: $0.width) }).webURL(minPixels: c.minPixels) == c.expect, "\(c.name)")
        }
        // The match's picture says how wide it is, the own cover can't: it goes first all the same.
        var own = Track(id: "local:3f0a", images: [])
        own.artwork = Artwork(images: [ArtworkImage(url: URL(fileURLWithPath: "/x.jpg")), ArtworkImage(url: URL(string: "https://i.scdn.co/image/1")!, width: 640)])
        let received = OwnCover.received(own).artwork
        #expect(received?.url(minPixels: 100) == OwnCover.address("3f0a") && received?.webURL(minPixels: 100)?.host == "i.scdn.co")
        #expect(OwnCover.song(of: OwnCover.address("3f0a")) == "3f0a")
        #expect(OwnCover.song(of: URL(string: "https://cover/3f0a")) == nil && OwnCover.song(of: nil) == nil)
    }

    @Test func whatASongBroughtAlongIsEnoughToStandIn() throws {
        let golden = try #require(try OwnLibrary.decode(golden).value.track(files.tracks[0].song))
        let match = OwnShare.brought(golden)
        #expect(match?.song?.id == "youtubeMusic:yt1" && match?.song?.title == golden.title && match?.byHand == false)
        #expect(OwnShare.standIn(golden, match)?.extra["substituteFor"] == golden.id)
        var song = golden
        for link in ["", "youtubeMusic:", "tidal:1", "local:a", "nonsense"] {
            song.extra[OwnShare.linkKey] = link
            #expect(OwnShare.brought(song) == nil, "\(link)")
        }
        #expect(OwnShare.brought(try #require(OwnShare.shared(match))) == nil)
    }

    // MARK: Checking folders

    private struct Scans: Decodable {
        struct Song: Decodable {
            var id: String, print: String, state: OwnSong.State, places: [OwnPlace]
            var title: String?, format: String?, seconds: Double?, guessed: Bool?, hidden: Bool?
        }
        struct Where: Decodable, Equatable {
            var root: String, path: String
            init(_ place: OwnPlace) { (root, path) = (place.root, place.path) }
        }
        struct Listed: Decodable { var path: String, size: Int64, changed: Int64, cloud: Bool? }
        struct Found: Decodable { var root: String, reachable: Bool, files: [Listed]? }
        struct Plan: Decodable {
            struct Expect: Decodable { var read: [Where], gone: [Where], missing: [String], back: [String], unreachable: [String] }
            var name: String, known: [Song], refused: [OwnRefused], found: [Found], again: Bool?, expect: Expect
        }
        struct File: Decodable {
            var root: String, path: String, size: Int64, changed: Int64, print: String, format: String, seconds: Double, title: String?
        }
        struct Join: Decodable {
            struct Expect: Decodable { var outcome: String, id: String, songs: [Song] }
            var name: String, songs: [Song], file: File, byHand: Bool?, expect: Expect
        }
        struct Settled: Decodable { var name: String, songs: [Song], gone: [Where], expect: [Song] }
        struct Removed: Decodable {
            struct Expect: Decodable { var songs: [Song], refused: [OwnRefused] }
            var name: String, songs: [Song], refused: [OwnRefused], root: String, expect: Expect
        }
        var plans: [Plan], joins: [Join], settled: [Settled], removed: [Removed]
    }

    private func scans() throws -> Scans { try JSONDecoder().decode(Scans.self, from: fixture("own-scan")) }

    private func songs(_ entries: [Scans.Song], refused: [OwnRefused] = []) -> OwnSongs {
        var songs = OwnSongs()
        for entry in entries {
            var song = OwnSong(id: entry.id, print: entry.print, title: entry.title ?? "")
            (song.state, song.places, song.format) = (entry.state, entry.places, entry.format ?? "mp3")
            (song.seconds, song.isGuessed) = (entry.seconds ?? 12, entry.guessed ?? false)
            songs.put(song)
            if entry.hidden == true { songs.hide(entry.id) }
        }
        for refused in refused { songs.refuse(refused) }
        return songs
    }

    private func expect(_ songs: OwnSongs, _ expected: [Scans.Song], _ name: String, _ location: SourceLocation = #_sourceLocation) {
        #expect(songs.all.map(\.id) == expected.map(\.id), "\(name)", sourceLocation: location)
        for (song, want) in zip(songs.all, expected) {
            #expect(song.print == want.print && song.state == want.state, "\(name): \(song.id)", sourceLocation: location)
            #expect(song.places == want.places, "\(name): \(song.id)", sourceLocation: location)
            #expect(songs.isHidden(song.id) == (want.hidden ?? false), "\(name): \(song.id)", sourceLocation: location)
            for place in song.places { #expect(songs.at(place)?.id == song.id, "\(name)", sourceLocation: location) }
        }
    }

    private func found(_ found: [Scans.Found]) -> [OwnFound] {
        found.map { root in
            OwnFound(root: root.root, isReachable: root.reachable,
                     files: (root.files ?? []).map { OwnListed(path: $0.path, size: $0.size, changed: $0.changed, isCloud: $0.cloud ?? false) })
        }
    }

    @Test func aCheckOpensOnlyWhatChanged() throws {
        let cases = try scans().plans
        #expect(cases.count >= 20)
        for c in cases {
            let plan = OwnScan.plan(songs(c.known, refused: c.refused), found(c.found), again: c.again ?? false)
            #expect(plan.read.map(Scans.Where.init) == c.expect.read, "\(c.name)")
            #expect(plan.gone.map(Scans.Where.init) == c.expect.gone, "\(c.name)")
            #expect(plan.missing == c.expect.missing, "\(c.name)")
            #expect(plan.back == c.expect.back, "\(c.name)")
            #expect(plan.unreachable == c.expect.unreachable, "\(c.name)")
        }
    }

    @Test func aFileFindsItsSong() throws {
        for c in try scans().joins {
            var songs = songs(c.songs)
            let place = OwnPlace(root: c.file.root, path: c.file.path, size: c.file.size, changed: c.file.changed)
            let result = OwnScan.join(&songs, place, print: c.file.print, format: c.file.format, seconds: c.file.seconds, title: c.file.title, byHand: c.byHand ?? false)
            #expect(result.outcome.rawValue == c.expect.outcome && result.id == c.expect.id, "\(c.name)")
            expect(songs, c.expect.songs, c.name)
        }
    }

    @Test func whatIsGoneLeavesItsSongs() throws {
        for c in try scans().settled {
            var songs = songs(c.songs)
            OwnScan.settle(&songs, gone: c.gone.map { OwnPlace(root: $0.root, path: $0.path, size: 0, changed: 0) })
            expect(songs, c.expect, c.name)
        }
        for c in try scans().removed {
            var songs = songs(c.songs, refused: c.refused)
            OwnScan.remove(&songs, root: c.root)
            expect(songs, c.expect.songs, c.name)
            #expect(songs.refused == c.expect.refused, "\(c.name)")
        }
    }

    // MARK: A folder over several checks

    private static func file(_ path: String, print: String, title: String? = nil, artists: [String]? = ["Testkünstler"], album: String? = nil,
                             size: Int64 = 1, problem: OwnFacts.Problem? = nil, root: String = "R") -> OwnFile {
        var facts = OwnFacts()
        (facts.format, facts.seconds, facts.problem) = ("mp3", 12, problem)
        (facts.tags.title, facts.tags.artists, facts.tags.album) = (title, artists, album)
        return OwnFile(place: OwnPlace(root: root, path: path, size: size, changed: 1), facts: facts, print: problem == nil ? print : nil, names: OwnNames.guess(path))
    }

    private static func listed(_ paths: String..., size: Int64 = 1) -> [OwnFound] {
        [OwnFound(root: "R", files: paths.map { OwnListed(path: $0, size: size, changed: 1) })]
    }

    @Test func aSongKeepsWhatWasLookedUpWhereverItsFileGoes() throws {
        var library = OwnLibrary()
        library.addRoot(OwnRoot(id: "R", kind: .folder, name: "Musik", key: "/Test/Musik"))
        #expect(library.check(Self.listed("1.mp3", "liesmich.txt")).read.map(\.path) == ["1.mp3"])
        #expect(library.add(Self.file("1.mp3", print: "a", title: "Testton 1"), now: 5)! == (.new, "local:a"))
        let match = OwnMatch(song: Track(id: "youtubeMusic:1", images: []), byHand: true, at: 6)
        library.setLink("local:a", match)
        library.setLoudness("local:a", -9)
        library.setNames("local:a", OwnSong.Names(title: "Testton", artists: ["Testduo"]))

        // Renamed: the new name first, then the old one goes.
        var plan = library.check(Self.listed("neu.mp3"))
        #expect(plan.missing == ["local:a"])
        #expect(library.add(Self.file("neu.mp3", print: "a", title: "Testton 1"), now: 7)! == (.known, "local:a"))
        library.settle(plan)
        #expect(library.song("local:a")?.places.map(\.path) == ["neu.mp3"] && library.song("local:a")?.isHere == true)

        // Gone, and back as it was: nothing is read again.
        plan = library.check(Self.listed())
        library.settle(plan)
        #expect(library.song("local:a")?.state == .missing && library.shown.count == 1)
        plan = library.check(Self.listed("neu.mp3"))
        #expect(plan.read.isEmpty && library.song("local:a")?.state == .ok)

        // The folder goes and comes again.
        library.removeRoot("R")
        #expect(library.shown.isEmpty && library.roots.isEmpty)
        library.add(Self.file("neu.mp3", print: "a", title: "Testton 2"), now: 8)
        let song = try #require(library.song("local:a"))
        #expect(song.link == match && song.loudness == -9 && song.added == 5 && song.title == "Testton 2" && song.shownTitle == "Testton")
        #expect(song.track.artistLine == "Testduo")

        // It was still being read when its folder went: nothing would ever look for it there.
        library.addRoot(OwnRoot(id: "S", kind: .folder, name: "Second"))
        library.add(Self.file("neu.mp3", print: "b", title: "Testton 3", root: "S"), now: 9)
        library.dropLost()
        #expect(library.shown.map(\.id) == ["local:b"] && library.song("local:a")?.link == match)
    }

    @Test func aRemovedSongStaysOutUntilItIsAddedByHand() {
        var library = OwnLibrary()
        library.add(Self.file("1.mp3", print: "a"), now: 1)
        library.hide(["local:a"])
        #expect(library.shown.isEmpty && library.hidden.map(\.id) == ["local:a"])
        #expect(library.add(Self.file("2.mp3", print: "a"), now: 2)! == (.hidden, "local:a"))
        #expect(library.add(Self.file("2.mp3", print: "a"), byHand: true, now: 2)! == (.known, "local:a"))
        #expect(library.shown.map(\.id) == ["local:a"])
    }

    @Test func aRefusedFileIsNoSong() {
        var library = OwnLibrary()
        #expect(library.add(Self.file("1.m4p", print: "", problem: .protected), now: 1) == nil)
        #expect(library.songs.refused.map(\.why) == [.protected] && library.shown.isEmpty)
        #expect(library.check(Self.listed("1.m4p"), again: true).read.isEmpty)
        // A song whose file broke says so itself; one that can't be opened now stays as it is.
        library.add(Self.file("2.mp3", print: "b"), now: 1)
        library.refuse(OwnPlace(root: "R", path: "2.mp3", size: 1, changed: 1), .noAccess)
        #expect(library.song("local:b")?.state == .ok)
        library.add(Self.file("2.mp3", print: "", size: 2, problem: .damaged), now: 1)
        #expect(library.song("local:b")?.state == .damaged && library.song("local:b")?.places.map(\.size) == [2])
        // Not read again as it is, but gone from the list with its file.
        #expect(library.check(Self.listed("2.mp3", size: 2)).read.isEmpty)
        #expect(library.songs.refused.isEmpty)
        // Only in the cloud: on the list, never opened.
        let cloud = OwnFound(root: "R", files: [OwnListed(path: "3.mp3", size: 1, changed: 1, isCloud: true)])
        #expect(library.check([cloud], again: true).read.isEmpty)
        #expect(library.songs.refused.map(\.why) == [.cloud])
    }

    @Test func aFileThatIsReadIsASongOrSaysWhy() throws {
        let folder = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("Fixtures/own-audio")
        let names = try FileManager.default.contentsOfDirectory(atPath: folder.path).filter(OwnScan.isMusic).sorted()
        #expect(names.count > 50)
        var library = OwnLibrary()
        let others = OwnNames.Folder(names)
        for name in names {
            let bytes = try #require(OwnBytes(folder.appendingPathComponent(name)))
            let file = try #require(OwnFile(bytes, place: OwnPlace(root: "R", path: name, size: 1, changed: 1), fileName: name, folder: others))
            library.add(file, now: 1)
        }
        #expect(!library.shown.isEmpty && !library.songs.refused.isEmpty)
        #expect(library.shown.reduce(0) { $0 + $1.places.count } + library.songs.refused.count == names.count)
        for song in library.shown { #expect(song.key == song.print && song.key.count == 40 && song.seconds > 0 && !song.title.isEmpty, "\(song)") }
        #expect(try Self.same(OwnLibrary.decode(library.encoded()).value.encoded(), library.encoded()))
    }

    @Test func aFolderNamesTheAlbumOfFilesWithoutOne() {
        var library = OwnLibrary()
        library.add(Self.file("Testalbum/1.mp3", print: "a"), now: 1)
        library.add(Self.file("Testalbum/2.mp3", print: "b"), now: 1)
        library.nameAlbum(folder: "Testalbum", isRoot: true, songs: ["local:a", "local:b"])
        #expect(library.song("local:a")?.album == nil)
        library.nameAlbum(folder: "Testalbum", isRoot: false, songs: ["local:a", "local:b"])
        #expect(library.shown.map(\.album) == ["Testalbum", "Testalbum"])
        library.add(Self.file("Mix/1.mp3", print: "c", album: "Zweites Album"), now: 1)
        library.add(Self.file("Mix/2.mp3", print: "d"), now: 1)
        library.nameAlbum(folder: "Mix", isRoot: false, songs: ["local:c", "local:d"])
        #expect(library.song("local:d")?.album == nil)
    }

    @Test func anAlbumSharesItsPicture() throws {
        var library = OwnLibrary()
        for print in ["a", "b", "c"] { library.add(Self.file("\(print).mp3", print: print, album: print == "c" ? "Anderes" : "Testalbum"), now: 1) }
        #expect(library.picture(of: "local:a") == nil)
        let web = try #require(URL(string: "https://i.ytimg.com/vi/1/hqdefault.jpg"))
        library.setLink("local:b", OwnMatch(song: Track(id: "youtubeMusic:1", images: [web]), byHand: false, at: 1))
        #expect(library.picture(of: "local:a") == .web(web) && library.picture(of: "local:c") == nil)
        library.setCover("local:b", "b.jpg")
        #expect(library.picture(of: "local:a") == .file("b.jpg"))
        library.add(Self.file("b.mp3", print: "b", album: "Drittes", size: 2), now: 1)
        #expect(library.picture(of: "local:a") == nil && library.picture(of: "local:b") == .file("b.jpg"))
    }

    @Test func aFullLibraryPushesNothingOut() {
        var songs = OwnSongs()
        for i in 0..<OwnLibrary.maxSongs { songs.put(OwnSong(id: "local:\(i)", print: "\(i)")) }
        let place = OwnPlace(root: "R", path: "neu.mp3", size: 1, changed: 1)
        #expect(OwnScan.join(&songs, place, print: "neu", format: "mp3", seconds: 1, title: nil).outcome == .full)
        #expect(songs.all.count == OwnLibrary.maxSongs && songs.at(place) == nil)
        #expect(OwnScan.join(&songs, place, print: "5", format: "mp3", seconds: 1, title: nil).outcome == .known)
    }

    // MARK: Nothing tells where a file is

    /// Path, file, folder and artist from the file's name: only on this device.
    @Test func whatLeavesTheDeviceNamesNoFile() throws {
        var library = OwnLibrary()
        library.addRoot(OwnRoot(id: "WURZEL", kind: .folder, name: "Geheimordner", key: "/Test/Geheimordner"))
        var facts = OwnFacts()
        (facts.format, facts.seconds, facts.tags.title, facts.tags.artists) = ("mp3", 12, "Testton 1", ["Testkünstler"])
        let place = OwnPlace(root: "WURZEL", path: "Unterordner/Geheimdatei.mp3", size: 4711, changed: 1)
        library.add(OwnFile(place: place, facts: facts, print: "a", names: OwnNames.guess("Geheimdatei.mp3")), now: 1)
        library.setCover("local:a", "Geheimbild.jpg")
        library.setLink("local:a", OwnMatch(song: Track(id: "youtubeMusic:yt1", images: []), byHand: false, at: 1))
        let song = try #require(library.song("local:a")), track = song.track
        let mix = Mix(title: "Testliste", tracks: [track])
        let encoder = JSONEncoder()
        encoder.outputFormatting = .withoutEscapingSlashes
        let entry = PlaylistFileEntry(track, match: OwnShare.shared(song.link)), bare = PlaylistFileEntry(track)
        let texts = [
            String(decoding: try encoder.encode(track), as: UTF8.self),
            String(decoding: try encoder.encode(ServiceSong(track)), as: UTF8.self),
            String(decoding: try encoder.encode(#require(OwnShare.standIn(track, song.link))), as: UTF8.self),
            String(decoding: try SharedPlaylist(mix, flow: true, songs: [:], pairs: [:], match: { _ in OwnShare.shared(song.link) }).encoded(), as: UTF8.self),
            PlaylistFiles.writeCSV([entry, bare]), PlaylistFiles.writeM3U8(name: "Testliste", entries: [entry, bare]),
        ]
        for text in texts {
            for secret in ["WURZEL", "Geheim", "Unterordner", "4711", ".mp3"] { #expect(!text.contains(secret), "\(secret) in \(text)") }
        }
        // The hub's form of it leaves the address of the cover here too.
        #expect(!texts[1].contains(OwnCover.scheme))
        #expect(entry.link.contains("yt1") && entry.service == "YouTube Music")
        #expect(bare.link.isEmpty && bare.service.isEmpty && bare.title == "Testton 1" && bare.linkedService == nil)
    }
}

extension Track {
    /// `<provider>:<id>` as the cases write it.
    init(id: String, images: [URL]) {
        let parts = id.split(separator: ":", maxSplits: 1).map(String.init)
        self.init(providerID: parts[1], provider: ProviderID(rawValue: parts[0])!, title: "Testton", artwork: images.isEmpty ? nil : Artwork(images: images.map { ArtworkImage(url: $0) }))
    }
}
