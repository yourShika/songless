import Foundation
import SonglessLogic
#if canImport(CryptoKit)
import CryptoKit
#endif

// Song files from device to device (hub/PROTOCOL.md 7d): a device asks another one of the same hub for a song that is
// downloaded there, part by part; the hub only passes the parts on. Windows: hub/src/Songless.Hub.Protocol/SongFiles.cs and
// hub/src/Songless.Hub.Client/SongFileTransfer.cs.

/// What the parts of a song file are made of, on every device.
public enum SongFiles {
    /// The word in `HubDeviceView.commands` of a device that gives its downloaded songs.
    public static let gives = "songFile"
    /// One part's bytes, so that it fits into a message as base64.
    public static let partBytes = 384 * 1024
    /// A longer file isn't asked for and isn't given (an hour of music at 256 kbit/s is 115 MB).
    public static let maxBytes: Int64 = 120 * 1024 * 1024
}

/// Why a song isn't given (`reason`). Anything else counts as `failed`.
public enum SongFileReason {
    /// The song isn't downloaded there (or its file is damaged).
    public static let notThere = "notThere"
    /// The listener turned it off there, or that device isn't on the local network.
    public static let off = "off"
    /// Its file has a format the asking device doesn't play.
    public static let format = "format"
    public static let tooLarge = "tooLarge"
    /// The file isn't the one the asking device began with: from the start.
    public static let changed = "changed"
    /// Too many parts at once: ask again a moment later.
    public static let busy = "busy"
    public static let failed = "failed"
}

/// `song.ask`: one part of a song's file.
public struct SongAsk: Codable, Sendable, Hashable {
    /// The device that has it.
    public var target: String
    /// `provider:trackId`, the song as the listener chose it.
    public var song: String
    /// File extensions the asking device plays, for example `m4a`.
    public var formats: [String]
    /// The part's first byte.
    public var offset: Int64
    /// The file's hash, once known: the part must be from the same file.
    public var hash: String?

    public init(target: String, song: String, formats: [String], offset: Int64 = 0, hash: String? = nil) {
        self.target = target
        self.song = song
        self.formats = formats
        self.offset = offset
        self.hash = hash
    }
}

/// `song.asked`: the hub passes a `SongAsk` on.
public struct SongAsked: Codable, Sendable, Hashable {
    public var askId: String
    public var from: String
    public var song: String
    public var formats: [String]
    public var offset: Int64
    public var hash: String?
    /// Hub time after which nobody waits for the part any more.
    public var expiresAt: Int64?

    public init(askId: String = "", from: String = "", song: String, formats: [String], offset: Int64 = 0, hash: String? = nil) {
        self.askId = askId
        self.from = from
        self.song = song
        self.formats = formats
        self.offset = offset
        self.hash = hash
    }
}

/// `song.part`, and the hub's reply to `song.ask`.
public struct SongPart: Codable, Sendable, Hashable {
    public var askId = ""
    /// Set when there is no part (`SongFileReason`).
    public var reason: String?
    public var offset: Int64 = 0
    /// The whole file's bytes.
    public var size: Int64 = 0
    /// The whole file's SHA-256, hexadecimal, lower case.
    public var hash = ""
    /// The file's extension.
    public var format = ""
    /// The bytes, base64.
    public var data = ""
    /// With the first part: the song whose audio it is, when that isn't the song asked for (a Spotify song's copy on YouTube
    /// Music).
    public var source: HubTrack?
    public var durationMs: Int64?
    public var loudnessDb: Double?

    public init(askId: String = "", reason: String? = nil) {
        self.askId = askId
        self.reason = reason
    }

    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        askId = try c.decodeIfPresent(String.self, forKey: .askId) ?? ""
        reason = try c.decodeIfPresent(String.self, forKey: .reason)
        offset = try c.decodeIfPresent(Int64.self, forKey: .offset) ?? 0
        size = try c.decodeIfPresent(Int64.self, forKey: .size) ?? 0
        hash = try c.decodeIfPresent(String.self, forKey: .hash) ?? ""
        format = try c.decodeIfPresent(String.self, forKey: .format) ?? ""
        data = try c.decodeIfPresent(String.self, forKey: .data) ?? ""
        // What only goes with the song isn't worth losing it.
        source = (try? c.decodeIfPresent(HubTrack.self, forKey: .source)) ?? nil
        durationMs = (try? c.decodeIfPresent(Int64.self, forKey: .durationMs)) ?? nil
        loudnessDb = (try? c.decodeIfPresent(Double.self, forKey: .loudnessDb)) ?? nil
    }
}

/// A downloaded song another device may have.
public struct GivenSong: Sendable {
    public var file: URL
    public var format: String
    public var source: HubTrack?
    public var durationMs: Int64?
    public var loudnessDb: Double?

    public init(file: URL, format: String, source: HubTrack? = nil, durationMs: Int64? = nil, loudnessDb: Double? = nil) {
        self.file = file
        self.format = format
        self.source = source
        self.durationMs = durationMs
        self.loudnessDb = loudnessDb
    }
}

/// Gives downloaded songs to the listener's other devices, part by part.
public actor SongFileGiver {
    /// At most so many parts a second (5 MB), so playing and everything else on the hub go on beside it; a few more at the
    /// start.
    public static let partsPerSecond = 13.0, burst = 26.0

    private struct FileKey: Hashable {
        var path: String
        var size: Int64
        var changed: Date?
    }

    private let find: @Sendable (_ song: String) async -> GivenSong?
    private let isOn: @Sendable () async -> Bool
    private let now: @Sendable () -> TimeInterval
    private var tokens = SongFileGiver.burst
    private var refilled: TimeInterval?
    /// Hashes of the last files, by path, size and time of change: each part says it.
    private var hashes: [FileKey: String] = [:]

    /// - Parameters:
    ///   - find: the song's file, by the song's id; nil when it isn't downloaded.
    ///   - isOn: the listener allows it, and this device reaches the hub over the local network and encrypted.
    ///   - now: a clock in seconds (tests move it).
    public init(find: @escaping @Sendable (String) async -> GivenSong?, isOn: @escaping @Sendable () async -> Bool,
                now: @escaping @Sendable () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }) {
        self.find = find
        self.isOn = isOn
        self.now = now
    }

    public func answer(_ ask: SongAsked) async -> SongPart {
        func no(_ reason: String) -> SongPart { SongPart(askId: ask.askId, reason: reason) }
        guard await isOn() else { return no(SongFileReason.off) }
        guard take() else { return no(SongFileReason.busy) }
        guard let song = await find(ask.song), let file = Self.key(song.file), file.size > 0 else { return no(SongFileReason.notThere) }
        let format = song.format.lowercased()
        guard ask.formats.contains(where: { $0.lowercased() == format }) else { return no(SongFileReason.format) }
        guard file.size <= SongFiles.maxBytes else { return no(SongFileReason.tooLarge) }
        guard let hash = hash(of: song.file, file) else { return no(SongFileReason.failed) }
        guard ask.hash == nil || ask.hash == hash, ask.offset >= 0, ask.offset < file.size else { return no(SongFileReason.changed) }
        let count = Int(min(Int64(SongFiles.partBytes), file.size - ask.offset))
        guard let bytes = Self.read(song.file, at: ask.offset, count), bytes.count == count else { return no(SongFileReason.failed) }
        var part = SongPart(askId: ask.askId)
        part.offset = ask.offset
        part.size = file.size
        part.hash = hash
        part.format = format
        part.data = bytes.base64EncodedString()
        if ask.offset == 0 {
            part.source = song.source
            part.durationMs = song.durationMs
            part.loudnessDb = song.loudnessDb
        }
        return part
    }

    private func take() -> Bool {
        let now = now()
        tokens = min(Self.burst, tokens + max(0, now - (refilled ?? now)) * Self.partsPerSecond)
        refilled = now
        guard tokens >= 1 else { return false }
        tokens -= 1
        return true
    }

    private static func key(_ file: URL) -> FileKey? {
        guard let about = try? FileManager.default.attributesOfItem(atPath: file.path), let size = about[.size] as? NSNumber else { return nil }
        return FileKey(path: file.path, size: size.int64Value, changed: about[.modificationDate] as? Date)
    }

    private static func read(_ file: URL, at offset: Int64, _ count: Int) -> Data? {
        guard let handle = try? FileHandle(forReadingFrom: file) else { return nil }
        defer { try? handle.close() }
        guard (try? handle.seek(toOffset: UInt64(offset))) != nil else { return nil }
        return try? handle.read(upToCount: count)
    }

    private func hash(of file: URL, _ key: FileKey) -> String? {
        if let known = hashes[key] { return known }
        guard let handle = try? FileHandle(forReadingFrom: file) else { return nil }
        defer { try? handle.close() }
        var hash = FileHash()
        var size: Int64 = 0
        do {
            while let bytes = try handle.read(upToCount: 1 << 20), !bytes.isEmpty {
                hash.add(bytes)
                size += Int64(bytes.count)
            }
        } catch { return nil }
        guard size == key.size else { return nil }
        if hashes.count > 50 { hashes = [:] }
        let text = hash.text()
        hashes[key] = text
        return text
    }
}

/// A file's SHA-256 while its bytes come in.
struct FileHash {
    #if canImport(CryptoKit)
    private var hash = SHA256()
    mutating func add(_ data: Data) { hash.update(data: data) }
    func text() -> String { Self.hex(Data(hash.finalize())) }
    #else
    private var all = Data()
    mutating func add(_ data: Data) { all.append(data) }
    func text() -> String { Self.hex(SHA256Fallback.hash(all)) }
    #endif

    init() {}

    private static func hex(_ data: Data) -> String {
        data.map { ($0 < 16 ? "0" : "") + String($0, radix: 16) }.joined()
    }
}

/// A song file that came from another device, whole and checked.
public struct FetchedSong: Sendable {
    public var format: String
    public var bytes: Int64
    public var source: HubTrack?
    public var durationMs: Int64?
    public var loudnessDb: Double?
}

/// The song didn't come from the other device; the caller goes the usual way.
public struct SongFileError: Error, Equatable {
    /// `SongFileReason`, or the hub's error code.
    public var reason: String
    public var message: String
}

/// Fetches a song from another device into a file: one part after the other, each checked to be the next one of the same
/// file. A lost connection is waited for a moment and the file goes on where it stopped; at the end its hash has to be right.
public enum SongFileFetcher {
    private static let maxTries = 5, maxBusy = 40

    /// - Parameters:
    ///   - file: where the bytes go. Deleted again when it doesn't work out.
    ///   - wait: between tries, in seconds (tests don't wait).
    ///   - ask: one `song.ask` (`HubClient.askSong`).
    public static func fetch(from target: String, song: String, formats: [String], to file: URL,
                             progress: @Sendable (Double) async -> Void = { _ in },
                             wait: @Sendable (TimeInterval) async throws -> Void = { try await Task.sleep(nanoseconds: UInt64($0 * 1_000_000_000)) },
                             ask: @Sendable (SongAsk) async throws -> SongPart) async throws -> FetchedSong {
        func wrong(_ what: String) -> SongFileError { SongFileError(reason: SongFileReason.failed, message: what) }
        var finished = false
        defer { if !finished { try? FileManager.default.removeItem(at: file) } }
        guard FileManager.default.createFile(atPath: file.path, contents: nil) else { throw wrong("no file to write to") }
        let out = try FileHandle(forWritingTo: file)
        defer { try? out.close() }

        var first: SongPart?
        var offset: Int64 = 0
        var failed = 0, busy = 0, changed = 0
        var hash = FileHash()
        while first.map({ offset < $0.size }) ?? true {
            try Task.checkCancellation()
            let part: SongPart
            do {
                part = try await ask(SongAsk(target: target, song: song, formats: formats, offset: offset, hash: first?.hash))
            } catch let error as HubError {
                // Given up meanwhile (the iPhone's app was left): no waiting for a connection that was let go.
                try Task.checkCancellation()
                if error.reason == SongFileReason.busy, busy < maxBusy {
                    busy += 1
                    try await wait(0.5)
                    continue
                }
                if error.reason == SongFileReason.changed, changed < 1 {
                    // Downloaded again there meanwhile: the new file from the start.
                    changed += 1
                    first = nil
                    offset = 0
                    try out.truncate(atOffset: 0)
                    hash = FileHash()
                    continue
                }
                // Only a file that has begun is worth waiting for.
                if first != nil, [HubErrorCode.disconnected, HubErrorCode.timeout, HubErrorCode.targetOffline].contains(error.code), failed + 1 < maxTries {
                    failed += 1
                    try await wait(Double(failed) * 2)
                    continue
                }
                throw SongFileError(reason: error.reason ?? error.code, message: error.message ?? "")
            }
            guard part.data.utf8.count <= SongFiles.partBytes / 3 * 4 + 4, let bytes = Data(base64Encoded: part.data), !bytes.isEmpty,
                  bytes.count <= SongFiles.partBytes else { throw wrong("a part can't be read") }
            guard part.offset == offset else { throw wrong("a part is out of order") }
            let whole: SongPart
            if let first {
                guard part.size == first.size, part.hash == first.hash else { throw wrong("a part is from another file") }
                whole = first
            } else {
                guard part.size > 0, part.size <= SongFiles.maxBytes else { throw SongFileError(reason: SongFileReason.tooLarge, message: "the file is too large") }
                guard formats.contains(part.format) else { throw SongFileError(reason: SongFileReason.format, message: "the file has another format") }
                guard part.hash.utf8.count == 64 else { throw wrong("the file has no hash") }
                whole = part
                first = part
                first?.data = ""
            }
            guard offset + Int64(bytes.count) <= whole.size else { throw wrong("there is more than the whole file") }
            try out.write(contentsOf: bytes)
            hash.add(bytes)
            offset += Int64(bytes.count)
            failed = 0
            busy = 0
            await progress(Double(offset) / Double(whole.size))
        }
        guard let first, hash.text() == first.hash else { throw wrong("the file isn't what it should be") }
        finished = true
        return FetchedSong(format: first.format, bytes: first.size, source: first.source, durationMs: first.durationMs, loudnessDb: first.loudnessDb)
    }
}
