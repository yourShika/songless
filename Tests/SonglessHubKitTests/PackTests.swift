import Foundation
import SonglessLogic
import Testing
@testable import SonglessHubKit

/// What the listener's devices give each other before a service is asked (hub/PROTOCOL.md 7e). The same cases as in
/// windows/tests/OpenMusic.Core.Tests/PackTests.cs, without a hub between the two devices.
@Suite struct PackTests {
    private final class Box<T>: @unchecked Sendable {
        private let lock = NSLock()
        private var held: T
        init(_ value: T) { held = value }
        var value: T { get { lock.withLock { held } } set { lock.withLock { held = newValue } } }
        func change(_ work: (inout T) -> Void) { lock.withLock { work(&held) } }
    }

    /// One device with its stores, put together as the app does it.
    private final class Device: @unchecked Sendable {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("songless-packs-\(UUID().uuidString)")
        let lyrics: LyricsLibrary
        let played: PlayedSongs
        let other = Box<Device?>(nil)
        let isPrivate = Box(false)
        let asked = Box<[String]>([])
        let said = Box<[String]>([])
        let now = Box(Date())
        let canvas = Box<SavedCanvas?>(nil)
        /// Seconds the other device takes for an answer.
        let delay = Box<TimeInterval>(0)
        private(set) var packs: PackExchange!
        private(set) var pages: KeptPages!
        private(set) var elsewhere: PlayedElsewhere!
        private var giver: SongFileGiver!

        init() {
            lyrics = LyricsLibrary(directory: folder.appendingPathComponent("lyrics"))
            played = PlayedSongs(folder: folder.appendingPathComponent("played"), limit: 10 * PlayedSongs.megabyte, freeSpace: { _ in nil })
            packs = PackExchange(folder: folder.appendingPathComponent("packs"), givers: { [isPrivate] _ in isPrivate.value ? [] : [.init(id: "other", kind: "pc")] },
                                 ask: { [other, delay] ask in
                if delay.value > 0 { try await Task.sleep(nanoseconds: UInt64(delay.value * 1_000_000_000)) }
                guard let other = other.value else { throw HubError.disconnected }
                let part = await other.giver.answer(SongAsked(song: ask.song, formats: ask.formats, offset: ask.offset, hash: ask.hash))
                if let reason = part.reason { throw HubError(HubErrorCode.commandFailed, "no", reason: reason) }
                return part
            }, find: { [weak self] key in await self?.find(key) }, log: { [said] text in said.change { $0.append(text) } })
            pages = KeptPages(folder: folder.appendingPathComponent("pages"), packs: packs, now: { [now] in now.value })
            elsewhere = PlayedElsewhere(songs: played, packs: packs, formats: ["m4a"])
            giver = SongFileGiver(find: { [weak self] id in
                guard let self else { return nil }
                return PackExchange.isPack(id) ? await packs.give(id) : SongPacks.played(played, id)
            }, isOn: { true })
        }

        deinit { try? FileManager.default.removeItem(at: folder) }

        private func find(_ key: String) async -> SongPack? {
            guard !isPrivate.value else { return nil }
            asked.change { $0.append(key) }
            let parts = key.split(separator: ":", maxSplits: 1).map(String.init)
            switch parts[0] {
            case "lyrics": return await SongPacks.lyrics(lyrics, parts[1])
            case "canvas": return SongPacks.canvas(canvas.value, parts[1])
            default: return pages.give(key, account: "me")
            }
        }
    }

    private static func pair() -> (pc: Device, phone: Device) {
        let pc = Device(), phone = Device()
        phone.other.value = pc
        return (pc, phone)
    }

    private static func song(_ id: String) -> Track {
        Track(providerID: id, provider: .youtubeMusic, title: "Song " + id, artists: [ArtistRef(id: nil, name: "Artist")], duration: 200)
    }

    private static func lines(_ time: Double? = 1, words: [LyricWord]? = nil) -> Lyrics {
        Lyrics(lines: [LyricLine(time: time, text: "First test line", words: words), LyricLine(time: time.map { $0 + 4 }, text: "Second test line")], source: "LRCLIB")
    }

    // MARK: Lyrics

    @Test func lyricsComeFromTheOtherDeviceWithTheirDate() async {
        let (pc, phone) = Self.pair()
        let at = Date(timeIntervalSinceNow: -12 * 86_400)
        await pc.lyrics.keep(Self.song("a"), lyrics: Self.lines(), at: at)
        let found = await SongPacks.askLyrics(phone.packs, "youtubeMusic:a", choice: nil)
        #expect(found?.lyrics == Self.lines())
        #expect(abs((found?.at ?? .distantPast).timeIntervalSince(at)) < 1)
        #expect(phone.said.value.contains { $0.contains("a pack (lyrics) came") })
        // A version chosen by hand is another matter, and so are lyrics nobody has.
        #expect(await SongPacks.askLyrics(phone.packs, "youtubeMusic:a", choice: "lrclib:5") == nil)
        #expect(await SongPacks.askLyrics(phone.packs, "youtubeMusic:b", choice: nil) == nil)
    }

    @Test func onlyLyricsThatWouldDoIfTheyWereKeptHereAreTaken() async {
        let (pc, phone) = Self.pair()
        await pc.lyrics.keep(Self.song("old"), lyrics: Self.lines(), at: Date(timeIntervalSinceNow: -40 * 86_400))
        await pc.lyrics.keep(Self.song("plain"), lyrics: Self.lines(nil))
        await pc.lyrics.keep(Self.song("chosen"), lyrics: Self.lines(nil), choice: "lrclib:5", at: Date(timeIntervalSinceNow: -400 * 86_400))
        for id in ["old", "plain", "chosen"] { #expect(await SongPacks.askLyrics(phone.packs, "youtubeMusic:" + id, choice: nil) == nil) }
        #expect(await SongPacks.askLyrics(phone.packs, "youtubeMusic:chosen", choice: "lrclib:5") != nil)
        // Word times: for another iPhone, and marked for the devices that don't read them.
        let timed = Self.lines(words: [LyricWord(time: 1, text: "First test line")])
        await pc.lyrics.keep(Self.song("words"), lyrics: timed)
        #expect(await SongPacks.askLyrics(phone.packs, "youtubeMusic:words", choice: nil)?.lyrics == timed)
        #expect(await SongPacks.lyrics(pc.lyrics, "youtubeMusic:words")?.items[0].info == ["words": "1"])
    }

    @Test func nothingGoesOrComesInAPrivateSession() async {
        let (pc, phone) = Self.pair()
        await pc.lyrics.keep(Self.song("a"), lyrics: Self.lines())
        phone.isPrivate.value = true
        #expect(await SongPacks.askLyrics(phone.packs, "youtubeMusic:a", choice: nil) == nil)
        phone.isPrivate.value = false
        pc.isPrivate.value = true
        #expect(await SongPacks.askLyrics(phone.packs, "youtubeMusic:a", choice: nil) == nil)
        #expect(pc.asked.value.isEmpty)
    }

    // MARK: Canvas

    private static func clip(_ size: Int, _ fill: UInt8) -> Data { Data([0, 0, 0, 24]) + Data("ftypisom".utf8) + Data(repeating: fill, count: size - 12) }

    @Test func aCanvasComesFromTheOtherDevice() async throws {
        let (pc, phone) = Self.pair()
        try FileManager.default.createDirectory(at: pc.folder, withIntermediateDirectories: true)
        let file = pc.folder.appendingPathComponent("clip.mp4"), clip = Self.clip(900_000, 7)
        try clip.write(to: file)
        pc.canvas.value = SavedCanvas(file: file, videoID: "abcdefghijk")
        let found = await SongPacks.askCanvas(phone.packs, "youtubeMusic:a", choice: nil)
        #expect(found?.video == clip)
        #expect(found?.videoID == "abcdefghijk" && found?.isCropped == false && found?.start == nil)
        // The automatic one isn't the chosen one.
        #expect(await SongPacks.askCanvas(phone.packs, "youtubeMusic:a", choice: "abcdefghijk-120-80-50") == nil)
    }

    @Test func whatIsNoClipIsNotTaken() {
        func read(_ bytes: Data, _ info: [String: String]) -> CanvasPiece? {
            SongPacks.readCanvas(SongPack(key: "canvas:a", items: [PackItem(kind: PackKind.canvas, bytes: bytes, info: info)]), choice: info["choice"])
        }
        #expect(read(Self.clip(5000, 1), ["video": "../../evil00"]) == nil)
        #expect(read(Self.clip(20, 1), ["video": "abcdefghijk"]) == nil)
        #expect(read(Data(count: 5000), ["video": "abcdefghijk"]) == nil)
        let piece = read(Self.clip(5000, 1), ["video": "abcdefghijk", "choice": "x", "start": "1.5", "length": "8", "cropped": "1"])
        #expect(piece?.start == 1.5 && piece?.length == 8 && piece?.isCropped == true)
    }

    // MARK: Playlists and albums

    private static let playlist = Playlist(providerID: "PLabc", provider: .youtubeMusic, title: "Mix")
    private static func songs(_ range: Range<Int>) -> [Track] { range.map { song("s\($0)") } }

    @Test func aPlaylistComesFromDiskThenFromTheOtherDeviceThenFromTheService() async throws {
        let (pc, phone) = Self.pair()
        let asks = Box(0)
        func first(_ device: Device, fresh: Bool = false) async throws -> PlaylistDetail {
            try await device.pages.playlist(.youtubeMusic, "PLabc", account: "me", fresh: fresh) {
                asks.change { $0 += 1 }
                return PlaylistDetail(playlist: Self.playlist, tracks: Self.songs(0..<3), continuation: "more")
            }
        }
        let key = KeptPages.playlistKey(.youtubeMusic, "PLabc")
        _ = try await first(pc)
        // Not whole yet: the other device doesn't get it.
        #expect(pc.pages.give(key, account: "me") == nil)
        _ = try await pc.pages.tracks("more") { Page(items: Self.songs(3..<5)) }
        let again = try await first(pc)
        #expect(asks.value == 1)
        #expect(again.tracks == Self.songs(0..<5) && again.continuation == nil && again.entryCount == 5)
        #expect(again.playlist == Self.playlist)

        let there = try await first(phone)
        #expect(asks.value == 1)
        #expect(there.tracks == Self.songs(0..<5))
        // Another account's playlist isn't this one's.
        _ = try await phone.pages.playlist(.youtubeMusic, "PLabc", account: "else") { PlaylistDetail(playlist: Self.playlist, tracks: Self.songs(0..<1)) }
        #expect(phone.pages.give(key, account: "else")?.items.count == 2)
        // As it is now: the service.
        #expect(try await first(phone, fresh: true).tracks.count == 3)
        #expect(asks.value == 2)
    }

    @Test func aPlaylistThatWasChangedOrIsOldIsAskedForAgain() async throws {
        let pc = Device()
        let asks = Box(0)
        func load(_ account: String? = "me") async throws {
            _ = try await pc.pages.playlist(.youtubeMusic, "PLabc", account: account) {
                asks.change { $0 += 1 }
                return PlaylistDetail(playlist: Self.playlist, tracks: Self.songs(0..<3))
            }
        }
        try await load()
        try await load()
        #expect(asks.value == 1)
        pc.pages.forget(KeptPages.playlistKey(.youtubeMusic, "PLabc"), account: "me")
        try await load()
        #expect(asks.value == 2)
        pc.now.value += KeptPages.playlistAge
        try await load()
        #expect(asks.value == 3)
        // Nobody knows whose it would be.
        try await load(nil)
        #expect(asks.value == 4)
    }

    @Test func anAlbumStaysTheSame() async throws {
        let (pc, phone) = Self.pair()
        let detail = AlbumDetail(album: Album(providerID: "MPREb_abc", provider: .youtubeMusic, title: "Album"), tracks: Self.songs(0..<4), summary: "About it",
                                 footnote: "4 songs", moreByArtist: [Album(providerID: "MPREb_def", provider: .youtubeMusic, title: "Another")])
        _ = try await pc.pages.album(.youtubeMusic, "MPREb_abc") { detail }
        let there = try await phone.pages.album(.youtubeMusic, "MPREb_abc") { throw HubError.disconnected }
        #expect(there == detail)
    }

    @Test func ownListsAndMixesAreNotKept() {
        for id in ["LM", "LL", "SE", "RDCLAK5uy", "VLRDAMVMabc", "spotify:user:x:collection", ""] { #expect(!KeptPages.isLasting(id), "\(id)") }
        for id in ["VLPLabc", "PLabc", "37i9dQZF1DX", "OLAK5uy_abc", "MPREb_abc"] { #expect(KeptPages.isLasting(id), "\(id)") }
        #expect(KeptPages.service(of: "playlist:spotify:a:b") == .spotify)
    }

    // MARK: Songs

    private static func keep(_ songs: PlayedSongs, _ id: String, _ size: Int) async -> Bool {
        await songs.keep(song(id)) { folder in
            try Data((0..<size).map { UInt8(truncatingIfNeeded: $0) }).write(to: folder.appendingPathComponent(id + ".m4a"))
            return .init(file: id + ".m4a", bytes: Int64(size), duration: 201.5, loudnessDB: -9.5)
        }
    }

    @Test func aSongPlayedTherePlaysHereWithoutItsService() async throws {
        let (pc, phone) = Self.pair()
        #expect(await Self.keep(pc.played, "a", 700_000))
        // Several ask at once: it comes once.
        async let one = phone.elsewhere.fetch(Self.song("a"), patience: 5)
        async let two = phone.elsewhere.fetch(Self.song("a"))
        #expect(await one)
        #expect(await two)
        let kept = try #require(phone.played.song(Self.song("a")))
        #expect(kept.entry.duration == 201.5 && kept.entry.loudnessDB == -9.5)
        #expect(try Data(contentsOf: kept.url) == Data(contentsOf: pc.played.folder.appendingPathComponent("a.m4a")))
        #expect(phone.said.value.count == 1)
        #expect(await !phone.elsewhere.fetch(Self.song("b")))
        // Nobody had it, and its service may still be asked.
        #expect(phone.played.wants(Self.song("b")))
        #expect(await Self.keep(phone.played, "b", 100))
        #expect(phone.played.count == 2)
    }

    @Test func thePlayerDoesNotWaitForeverAndASleepingDeviceIsLeftAlone() async {
        let (pc, phone) = Self.pair()
        #expect(await Self.keep(pc.played, "a", 1000))
        phone.delay.value = 0.4
        #expect(await !phone.elsewhere.fetch(Self.song("a"), patience: 0.05))
        // It came all the same.
        #expect(await phone.elsewhere.fetch(Self.song("a")) || phone.played.has(Self.song("a")))
        phone.delay.value = 3
        let slow: Int? = await phone.packs.ask("lyrics:x", first: 0.1, whole: 1) { _ in 1 }
        #expect(slow == nil)
        #expect(await !phone.packs.hasGivers(SongPack.gives))
    }

    // MARK: The other language

    /// A playlist's and an album's pack as the C# apps write them (PackTests.cs has Swift's).
    @Test func packsOfTheOtherAppsAreRead() throws {
        let playlist = try #require(Data(base64Encoded: Self.playlistFromCSharp).flatMap { SongPack($0) }.flatMap { KeptPages.playlist($0) })
        #expect(playlist.playlist.title == "Mix" && playlist.playlist.isEditable && playlist.playlist.trackCount == 2)
        #expect(playlist.tracks.map(\.id) == ["youtubeMusic:a", "youtubeMusic:b"])
        #expect(playlist.tracks[0].artists == [ArtistRef(id: "UC1", name: "Artist")] && playlist.tracks[0].duration == 200.5 && playlist.tracks[0].extra == ["k": "v"])
        #expect(playlist.continuation == "more" && playlist.entryCount == 2)
        let lyrics = try #require(Data(base64Encoded: Self.lyricsFromCSharp).flatMap { SongPack($0) }.flatMap { SongPacks.readLyrics($0, choice: "lrclib:5", now: Date()) })
        #expect(lyrics.lyrics == Lyrics(lines: [LyricLine(time: 1.5, text: "First test line"), LyricLine(text: "Plain line")], source: "LRCLIB"))
        #expect(lyrics.at.timeIntervalSince1970 == 1_700_000_000.5)
    }

    private static let playlistFromCSharp = "U0xQMbMAAAB7ImtleSI6InBsYXlsaXN0OnlvdXR1YmVNdXNpYzpQTDEiLCJpdGVtcyI6W3sia2luZCI6InBsYXlsaXN0Iiwic2l6ZSI6MTA0LCJhdCI6MTcwMDAwMDAwMDUwMCwiaW5mbyI6eyJjb250aW51YXRpb24iOiJtb3JlIiwiZW50cmllcyI6IjIiLCJvd24iOiIxIn19LHsia2luZCI6InRyYWNrcyIsInNpemUiOjMyNn1dfXsicHJvdmlkZXJJRCI6IlBMMSIsInByb3ZpZGVyIjoieW91dHViZU11c2ljIiwidGl0bGUiOiJNaXgiLCJ0cmFja0NvdW50IjoyLCJpc0VkaXRhYmxlIjp0cnVlLCJleHRyYSI6e319W3sicHJvdmlkZXJJRCI6ImEiLCJwcm92aWRlciI6InlvdXR1YmVNdXNpYyIsInRpdGxlIjoiQSIsImFydGlzdHMiOlt7ImlkIjoiVUMxIiwibmFtZSI6IkFydGlzdCJ9XSwiZHVyYXRpb24iOjIwMC41LCJpc0V4cGxpY2l0IjpmYWxzZSwiaXNQbGF5YWJsZSI6dHJ1ZSwiZXh0cmEiOnsiayI6InYifX0seyJwcm92aWRlcklEIjoiYiIsInByb3ZpZGVyIjoieW91dHViZU11c2ljIiwidGl0bGUiOiJTb25nIGIiLCJhcnRpc3RzIjpbeyJuYW1lIjoiQXJ0aXN0In1dLCJkdXJhdGlvbiI6MjAwLCJpc0V4cGxpY2l0IjpmYWxzZSwiaXNQbGF5YWJsZSI6dHJ1ZSwiZXh0cmEiOnt9fV0="
    private static let lyricsFromCSharp = "U0xQMXUAAAB7ImtleSI6Imx5cmljczp5b3V0dWJlTXVzaWM6YSIsIml0ZW1zIjpbeyJraW5kIjoibHlyaWNzIiwic2l6ZSI6ODksImF0IjoxNzAwMDAwMDAwNTAwLCJpbmZvIjp7ImNob2ljZSI6ImxyY2xpYjo1In19XX17ImxpbmVzIjpbeyJ0aW1lIjoxLjUsInRleHQiOiJGaXJzdCB0ZXN0IGxpbmUifSx7InRleHQiOiJQbGFpbiBsaW5lIn1dLCJzb3VyY2UiOiJMUkNMSUIifQ=="

    /// What PackTests.cs reads.
    @Test func packsForTheOtherApps() throws {
        let track = Track(providerID: "a", provider: .youtubeMusic, title: "A", artists: [ArtistRef(id: "UC1", name: "Artist")], duration: 200.5, extra: ["k": "v"])
        let detail = PlaylistDetail(playlist: Playlist(providerID: "PL1", provider: .youtubeMusic, title: "Mix", trackCount: 1, isEditable: true), tracks: [track], continuation: "more")
        let pack = try #require(KeptPages.pack("playlist:youtubeMusic:PL1", detail, at: Date(timeIntervalSince1970: 1_700_000_000.5)))
        let read = try #require(SongPack(try pack.data()).flatMap { KeptPages.playlist($0) })
        #expect(read == detail)
    }
}
