import Foundation

/// Walks through a JSON list of flat entries and hands out the few values `ListeningImport` needs, without making
/// anything of the rest: listening histories are hundreds of megabytes at times, far too much for a decoder that
/// builds the whole tree on a phone. Windows does the same with Utf8JsonReader.
struct JSONEntries {
    private struct Damaged: Error {}

    private let bytes: UnsafeBufferPointer<UInt8>
    private var i = 0

    /// Calls `body` with each object of the list until it returns false. Returns whether the list was read to its end;
    /// what came before damage has been handed out.
    static func read(_ data: Data, _ body: (ListeningImport.Entry) -> Bool) -> Bool {
        data.withUnsafeBytes { raw in
            var reader = JSONEntries(bytes: raw.bindMemory(to: UInt8.self))
            do { return try reader.list(body) } catch { return false }
        }
    }

    private init(bytes: UnsafeBufferPointer<UInt8>) {
        self.bytes = bytes
        if bytes.count >= 3, bytes[0] == 0xEF, bytes[1] == 0xBB, bytes[2] == 0xBF { i = 3 }
    }

    /// The next byte that isn't white space, without taking it.
    private mutating func peek() throws -> UInt8 {
        while i < bytes.count {
            let c = bytes[i]
            if c != 32, c != 10, c != 13, c != 9 { return c }
            i += 1
        }
        throw Damaged()
    }

    private mutating func take(_ c: Character) throws {
        guard try peek() == c.asciiValue else { throw Damaged() }
        i += 1
    }

    private mutating func list(_ body: (ListeningImport.Entry) -> Bool) throws -> Bool {
        try take("[")
        if try peek() == UInt8(ascii: "]") { return true }
        while true {
            if try peek() == UInt8(ascii: "{") {
                if !body(try entry()) { return false }
            } else {
                try skip()
            }
            if try peek() == UInt8(ascii: "]") { return true }
            try take(",")
        }
    }

    /// Calls `body` with each key of an object; it must take the value.
    private mutating func object(_ body: (inout JSONEntries, String) throws -> Void) throws {
        try take("{")
        if try peek() == UInt8(ascii: "}") { i += 1; return }
        while true {
            let key = try string()
            try take(":")
            try body(&self, key)
            if try peek() == UInt8(ascii: "}") { i += 1; return }
            try take(",")
        }
    }

    private mutating func entry() throws -> ListeningImport.Entry {
        var e = ListeningImport.Entry()
        try object { reader, key in
            switch key {
            case "ts": e.ts = try reader.text()
            case "ms_played": e.ms = try reader.number()
            case "master_metadata_track_name": e.track = try reader.text()
            case "master_metadata_album_artist_name": e.artist = try reader.text()
            case "master_metadata_album_album_name": e.album = try reader.text()
            case "spotify_track_uri": e.uri = try reader.text()
            case "incognito_mode":
                e.incognito = try reader.peek() == UInt8(ascii: "t")
                try reader.skip()
            case "endTime": e.endTime = try reader.text()
            case "msPlayed": e.msPlayed = try reader.number()
            case "artistName": e.artistName = try reader.text()
            case "trackName": e.trackName = try reader.text()
            case "header": e.header = try reader.text()
            case "title": e.title = try reader.text()
            case "titleUrl": e.titleUrl = try reader.text()
            case "time": e.time = try reader.text()
            case "subtitles": e.channel = try reader.firstName()
            default: try reader.skip()
            }
        }
        return e
    }

    /// The `name` of the first object in a list (Takeout's channel).
    private mutating func firstName() throws -> String? {
        guard try peek() == UInt8(ascii: "[") else { try skip(); return nil }
        let start = i
        i += 1
        var name: String?
        if try peek() == UInt8(ascii: "{") {
            try object { reader, key in
                if key == "name" { name = try reader.text() } else { try reader.skip() }
            }
        }
        i = start
        try skip()
        return name
    }

    /// A text, or nil for another kind of value (which is skipped).
    private mutating func text() throws -> String? {
        guard try peek() == UInt8(ascii: "\"") else { try skip(); return nil }
        return try string()
    }

    private mutating func number() throws -> Double? {
        let first = try peek()
        guard first == 45 || (48...57).contains(first) else { try skip(); return nil }
        let start = i
        try skip()
        return Double(String(decoding: bytes[start..<i], as: UTF8.self)).flatMap { $0.isFinite ? $0 : nil }
    }

    private mutating func string() throws -> String {
        let start = try stringEnd()
        let slice = UnsafeBufferPointer(rebasing: bytes[(start + 1)..<(i - 1)])
        guard slice.contains(UInt8(ascii: "\\")) else { return String(decoding: slice, as: UTF8.self) }
        // Rare: the characters written as é and the like are Foundation's job.
        guard let value = try? JSONDecoder().decode([String].self, from: Data("[\"".utf8) + Data(slice) + Data("\"]".utf8)) else { throw Damaged() }
        return value[0]
    }

    /// Goes behind the text that starts here; returns where it started.
    private mutating func stringEnd() throws -> Int {
        guard try peek() == UInt8(ascii: "\"") else { throw Damaged() }
        let start = i
        i += 1
        while i < bytes.count {
            switch bytes[i] {
            case UInt8(ascii: "\""):
                i += 1
                return start
            case UInt8(ascii: "\\"): i += 2
            default: i += 1
            }
        }
        throw Damaged()
    }

    /// Goes behind whatever value is here.
    private mutating func skip() throws {
        var depth = 0
        repeat {
            switch try peek() {
            case UInt8(ascii: "\""): _ = try stringEnd()
            case UInt8(ascii: "{"), UInt8(ascii: "["):
                depth += 1
                i += 1
            case UInt8(ascii: "}"), UInt8(ascii: "]"):
                guard depth > 0 else { throw Damaged() }
                depth -= 1
                i += 1
            case UInt8(ascii: ","), UInt8(ascii: ":"):
                guard depth > 0 else { throw Damaged() }
                i += 1
            default:
                // A number, true, false or null.
                while i < bytes.count, ![44, 58, 93, 125, 32, 10, 13, 9].contains(bytes[i]) { i += 1 }
            }
        } while depth > 0
    }
}
