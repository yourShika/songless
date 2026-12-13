import Foundation
import Testing
@testable import SonglessHubKit

/// Downloaded songs from device to device (hub/PROTOCOL.md 7d). The same cases as in
/// hub/tests/Songless.Hub.Tests/SongFileTests.cs.
@Suite struct SongFilesTests {
    /// A folder for one test, and what was asked in it.
    private final class Desk: @unchecked Sendable {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("songless-song-files-\(UUID().uuidString)")
        private let lock = NSLock()
        private var _asked: [Int64] = []
        private var _on = true
        private var _now: TimeInterval = 0
        private var _format = "m4a"

        init() throws { try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true) }
        deinit { try? FileManager.default.removeItem(at: folder) }

        var asked: [Int64] { lock.withLock { _asked } }
        /// Notes a question; returns how many there were before.
        func note(_ offset: Int64) -> Int { lock.withLock { _asked.append(offset); return _asked.count - 1 } }
        var on: Bool { get { lock.withLock { _on } } set { lock.withLock { _on = newValue } } }
        var now: TimeInterval { get { lock.withLock { _now } } set { lock.withLock { _now = newValue } } }
        var format: String { get { lock.withLock { _format } } set { lock.withLock { _format = newValue } } }

        func file(_ name: String) -> URL { folder.appendingPathComponent(name) }
        func write(_ bytes: Data, _ name: String = "song.m4a") throws { try bytes.write(to: file(name)) }

        func giver(source: HubTrack? = nil, durationMs: Int64? = nil, loudnessDb: Double? = nil) -> SongFileGiver {
            let file = file("song.m4a")
            return SongFileGiver(find: { [self] id in
                id == SongFilesTests.song ? GivenSong(file: file, format: format, source: source, durationMs: durationMs, loudnessDb: loudnessDb) : nil
            }, isOn: { [self] in on }, now: { [self] in now })
        }

        func fetch(_ ask: @Sendable (SongAsk) async throws -> SongPart) async throws -> FetchedSong {
            try await SongFileFetcher.fetch(from: "pc", song: SongFilesTests.song, formats: SongFilesTests.formats, to: file("got"), wait: { _ in }, ask: ask)
        }
    }

    static let song = "youtubeMusic:abc"
    static let formats = ["m4a", "mp3"]
    private static let part = Int64(SongFiles.partBytes)

    private static func bytes(_ count: Int, seed: UInt32 = 1) -> Data {
        var value = seed &* 2_654_435_761 | 1
        return Data((0..<count).map { _ -> UInt8 in
            value ^= value << 13
            value ^= value >> 17
            value ^= value << 5
            return UInt8(truncatingIfNeeded: value)
        })
    }

    /// The fetcher's question straight to a giver, as through the hub.
    private static func through(_ giver: SongFileGiver, _ ask: SongAsk) async throws -> SongPart {
        let part = await giver.answer(SongAsked(song: ask.song, formats: ask.formats, offset: ask.offset, hash: ask.hash))
        if let reason = part.reason { throw HubError(HubErrorCode.commandFailed, "no", reason: reason) }
        return part
    }

    @Test func aSongComesWholeInParts() async throws {
        let desk = try Desk()
        let bytes = Self.bytes(SongFiles.partBytes * 2 + 100)
        try desk.write(bytes)
        let giver = desk.giver(source: HubTrack(id: "xyz", provider: "youtubeMusic", title: "Copy"), durationMs: 201_500, loudnessDb: -7.5)
        let got = try await desk.fetch { ask in
            _ = desk.note(ask.offset)
            return try await Self.through(giver, ask)
        }
        #expect(got.format == "m4a")
        #expect(got.bytes == Int64(bytes.count))
        #expect(got.source?.id == "xyz")
        #expect(got.durationMs == 201_500)
        #expect(got.loudnessDb == -7.5)
        #expect(try Data(contentsOf: desk.file("got")) == bytes)
        #expect(desk.asked == [0, Self.part, Self.part * 2])
    }

    @Test func aLostConnectionGoesOnWhereItStopped() async throws {
        let desk = try Desk()
        let bytes = Self.bytes(SongFiles.partBytes * 3)
        try desk.write(bytes)
        let giver = desk.giver()
        let got = try await desk.fetch { ask in
            if [1, 2].contains(desk.note(ask.offset)) { throw HubError.disconnected }
            return try await Self.through(giver, ask)
        }
        #expect(desk.asked == [0, Self.part, Self.part, Self.part, Self.part * 2])
        #expect(got.bytes == Int64(bytes.count))

        // Not even the first part: at once the usual way.
        let other = try Desk()
        await #expect(throws: SongFileError(reason: HubErrorCode.targetOffline, message: "off")) {
            _ = try await other.fetch { ask in
                _ = other.note(ask.offset)
                throw HubError(HubErrorCode.targetOffline, "off")
            }
        }
        #expect(other.asked.count == 1)
    }

    /// The iPhone's app was left in the middle of a file, and the hub's connection let go: no waiting for it to come back, so
    /// the song can come from its service before iOS suspends the app.
    @Test func aSongGivenUpInTheMiddleEndsAtOnce() async throws {
        let desk = try Desk()
        try desk.write(Self.bytes(SongFiles.partBytes * 3))
        let giver = desk.giver()
        await #expect(throws: CancellationError.self) {
            _ = try await desk.fetch { ask in
                if desk.note(ask.offset) == 1 {
                    withUnsafeCurrentTask { $0?.cancel() }
                    throw HubError.disconnected
                }
                return try await Self.through(giver, ask)
            }
        }
        #expect(desk.asked == [0, Self.part])
        #expect(!FileManager.default.fileExists(atPath: desk.file("got").path))
    }

    @Test func whatIsntTheSongIsThrownAway() async throws {
        func fails(at: Int = 1, _ change: @escaping @Sendable (inout SongPart) -> Void) async throws {
            let desk = try Desk()
            try desk.write(Self.bytes(SongFiles.partBytes * 2))
            let giver = desk.giver()
            await #expect(throws: SongFileError.self) {
                _ = try await desk.fetch { ask in
                    var part = try await Self.through(giver, ask)
                    if desk.note(ask.offset) == at { change(&part) }
                    return part
                }
            }
            #expect(!FileManager.default.fileExists(atPath: desk.file("got").path))
        }
        try await fails { $0.offset = 0 }
        try await fails { $0.size += 1 }
        try await fails { $0.hash = String(repeating: "0", count: 64) }
        try await fails { $0.data = "%%%" }
        try await fails { $0.data = "" }
        try await fails { $0.data = Data(count: SongFiles.partBytes).base64EncodedString() }
        try await fails(at: 0) { $0.format = "webm" }
        try await fails(at: 0) { $0.size = SongFiles.maxBytes + 1 }
        try await fails(at: 0) { $0.hash = "" }
    }

    @Test func aDeviceGivesOnlyWhatItMay() async throws {
        let desk = try Desk()
        try desk.write(Self.bytes(100))
        desk.format = "webm"
        let giver = desk.giver()
        func reason(_ song: String = SongFilesTests.song, offset: Int64 = 0, hash: String? = nil) async -> String? {
            await giver.answer(SongAsked(song: song, formats: Self.formats, offset: offset, hash: hash)).reason
        }
        #expect(await reason() == SongFileReason.format)
        desk.format = "m4a"
        #expect(await reason() == nil)
        var hash = FileHash()
        hash.add(Self.bytes(100))
        #expect(await reason(hash: hash.text()) == nil)
        #expect(await reason(hash: String(repeating: "0", count: 64)) == SongFileReason.changed)
        #expect(await reason(offset: 100) == SongFileReason.changed)
        #expect(await reason("youtubeMusic:other") == SongFileReason.notThere)
        desk.on = false
        #expect(await reason() == SongFileReason.off)
        desk.on = true
        // Not faster than a home network takes it: the fetcher waits and gets the rest.
        var parts = 0.0
        while await reason() == nil { parts += 1 }
        #expect(parts <= SongFileGiver.burst)
        #expect(await reason() == SongFileReason.busy)
        desk.now += 1
        #expect(await reason() == nil)
    }

    @Test func aFileThatChangedMeanwhileStartsAgain() async throws {
        let desk = try Desk()
        try desk.write(Self.bytes(SongFiles.partBytes * 2))
        let giver = desk.giver()
        _ = try await desk.fetch { ask in
            if desk.note(ask.offset) == 1 { try desk.write(Self.bytes(SongFiles.partBytes + 7, seed: 2)) }
            return try await Self.through(giver, ask)
        }
        #expect(desk.asked == [0, Self.part, 0, Self.part])
        #expect(try Data(contentsOf: desk.file("got")) == Self.bytes(SongFiles.partBytes + 7, seed: 2))
    }

    @Test func theHashIsSHA256() {
        var hash = FileHash()
        hash.add(Data("a".utf8))
        hash.add(Data("bc".utf8))
        #expect(hash.text() == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
    }
}

extension HubClientTests {
    @Test func songPartsGoBothWays() async throws {
        let transport = FakeHubTransport()
        let client = client(transport)
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("songless-\(UUID().uuidString).m4a")
        try Data("music".utf8).write(to: file)
        defer { try? FileManager.default.removeItem(at: file) }
        let giver = SongFileGiver(find: { _ in GivenSong(file: file, format: "m4a") }, isOn: { true })
        client.songHandler = { await giver.answer($0) }
        client.start()
        #expect(await eventually { transport.sockets.count == 1 })
        let socket = transport.sockets[0]
        socket.open()
        // A hub that doesn't know song files: nobody is asked.
        socket.hubSends(welcomeText())
        #expect(await eventually { client.connectionState == .connected })
        #expect(!client.hasSongFiles)

        // Asked for a song: the part goes back.
        socket.hubSends(#"{"type":"song.asked","data":{"askId":"s1","from":"pc","song":"youtubeMusic:abc","formats":["m4a"],"offset":0,"expiresAt":9}}"#)
        #expect(await eventually { socket.sent(HubMessageType.songPart).count == 1 })
        let part = try #require(socket.sent(HubMessageType.songPart).first?.data(as: SongPart.self))
        #expect(part.askId == "s1")
        #expect(part.size == 5)
        #expect(part.data == Data("music".utf8).base64EncodedString())

        // Asking: the reply is the part, or why not.
        let ask = SongAsk(target: "pc", song: "youtubeMusic:abc", formats: ["m4a"], offset: 7, hash: "h")
        let answer = Task { try await client.askSong(ask) }
        #expect(await eventually { socket.sent(HubMessageType.songAsk).count == 1 })
        let sent = try #require(socket.sent(HubMessageType.songAsk).first)
        #expect(sent.data(as: SongAsk.self) == ask)
        socket.hubSends(#"{"type":"ok","re":"\#(sent.id ?? "")","data":{"askId":"s2","offset":7,"size":9,"hash":"h","format":"m4a","data":"AAAA","source":5}}"#)
        let got = try await answer.value
        #expect(got.offset == 7)
        #expect(got.data == "AAAA")
        #expect(got.source == nil)

        // Given up: it doesn't wait for the answer, and a late one harms nothing.
        let given = Task { try await client.askSong(ask) }
        #expect(await eventually { socket.sent(HubMessageType.songAsk).count == 2 })
        given.cancel()
        await #expect(throws: CancellationError.self) { _ = try await given.value }
        let late = try #require(socket.sent(HubMessageType.songAsk).last)
        socket.hubSends(#"{"type":"ok","re":"\#(late.id ?? "")","data":{"askId":"s3","offset":7,"size":9,"hash":"h","format":"m4a","data":"AAAA"}}"#)
        #expect(client.connectionState == .connected)
        client.stop()
    }
}
