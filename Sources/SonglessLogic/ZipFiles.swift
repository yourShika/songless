import Foundation

/// The files in a .zip, read one at a time from wherever it lies: a data export is a zip of many gigabytes at times, and
/// only its listening history is wanted. Stored and deflated entries, also in zip64; nothing else.
public struct ZipFiles: Sendable {
    public struct Entry: Sendable, Hashable {
        public var name: String
        public var size: Int
        var packed: Int
        var method: Int
        var offset: Int
    }

    public enum ReadError: Error { case notAZip, damaged, unsupported, tooLarge }

    public let entries: [Entry]
    /// The whole file's.
    private let size: Int
    /// Bytes at an offset, at most that many (fewer at the end).
    private let bytes: @Sendable (_ offset: Int, _ count: Int) throws -> Data
    /// Raw deflate, into at most `size` bytes.
    private let inflate: @Sendable (_ data: Data, _ size: Int) -> Data?

    static let maxEntries = 100_000

    public init(size: Int, bytes: @escaping @Sendable (_ offset: Int, _ count: Int) throws -> Data,
                inflate: @escaping @Sendable (_ data: Data, _ size: Int) -> Data?) throws {
        self.size = size
        self.bytes = bytes
        self.inflate = inflate
        // The end record is the last thing in the file, before a comment of at most 64 KB.
        let tailCount = min(size, 22 + 65_535 + 20)
        let tailStart = size - tailCount
        let tail = [UInt8](try bytes(tailStart, tailCount))
        guard tail.count == tailCount, tail.count >= 22, let end = stride(from: tail.count - 22, through: 0, by: -1).first(where: {
            Self.number(tail, $0, 4) == 0x0605_4B50
        }) else { throw ReadError.notAZip }
        var count = Self.number(tail, end + 10, 2), length = Self.number(tail, end + 12, 4), start = Self.number(tail, end + 16, 4)
        if count == 0xFFFF || length == 0xFFFF_FFFF || start == 0xFFFF_FFFF, end >= 20, Self.number(tail, end - 20, 4) == 0x0706_4B50 {
            let record = [UInt8](try bytes(Self.number(tail, end - 12, 8), 56))
            guard record.count == 56, Self.number(record, 0, 4) == 0x0606_4B50 else { throw ReadError.damaged }
            (count, length, start) = (Self.number(record, 32, 8), Self.number(record, 40, 8), Self.number(record, 48, 8))
        }
        guard count <= Self.maxEntries, length >= 0, start >= 0, length <= min(size, 64 * 1024 * 1024), start <= size - length else { throw ReadError.damaged }
        let list = [UInt8](try bytes(start, length))
        guard list.count == length else { throw ReadError.damaged }

        var entries: [Entry] = []
        var i = 0
        while i + 46 <= list.count, Self.number(list, i, 4) == 0x0201_4B50 {
            let name = Self.number(list, i + 28, 2), extra = Self.number(list, i + 30, 2), comment = Self.number(list, i + 32, 2)
            let next = i + 46 + name + extra + comment
            guard next <= list.count else { throw ReadError.damaged }
            var entry = Entry(name: String(decoding: list[(i + 46)..<(i + 46 + name)], as: UTF8.self), size: Self.number(list, i + 24, 4),
                              packed: Self.number(list, i + 20, 4), method: Self.number(list, i + 10, 2), offset: Self.number(list, i + 42, 4))
            // Zip64: the values that don't fit are in an extra field, in this order.
            var x = i + 46 + name
            let extraEnd = x + extra
            while x + 4 <= extraEnd {
                let id = Self.number(list, x, 2), count = Self.number(list, x + 2, 2)
                x += 4
                guard x + count <= extraEnd else { break }
                if id == 1 {
                    var at = x
                    func wide(_ value: inout Int) {
                        guard value == 0xFFFF_FFFF, at + 8 <= x + count else { return }
                        value = Self.number(list, at, 8)
                        at += 8
                    }
                    wide(&entry.size)
                    wide(&entry.packed)
                    wide(&entry.offset)
                }
                x += count
            }
            // Encrypted entries can't be read; folders hold nothing.
            if Self.number(list, i + 8, 2) & 1 == 0, !entry.name.hasSuffix("/") { entries.append(entry) }
            i = next
        }
        // Cut off at the front, the list isn't where the end says it is.
        guard i > 0 || count == 0 else { throw ReadError.damaged }
        self.entries = entries
    }

    /// A little-endian number; a value too large for Int becomes -1.
    private static func number(_ bytes: [UInt8], _ at: Int, _ count: Int) -> Int {
        var value: UInt64 = 0
        for i in 0..<count { value |= UInt64(bytes[at + i]) << UInt64(8 * i) }
        return Int(exactly: value) ?? -1
    }

    /// An entry's content, when it isn't larger than `limit`.
    public func data(_ entry: Entry, limit: Int) throws -> Data {
        guard entry.size >= 0, entry.packed >= 0, entry.offset >= 0 else { throw ReadError.damaged }
        guard entry.size <= limit, entry.packed <= limit else { throw ReadError.tooLarge }
        guard entry.packed <= size, entry.offset <= size - entry.packed else { throw ReadError.damaged }
        let header = [UInt8](try bytes(entry.offset, 30))
        guard header.count == 30, Self.number(header, 0, 4) == 0x0403_4B50 else { throw ReadError.damaged }
        let start = entry.offset + 30 + Self.number(header, 26, 2) + Self.number(header, 28, 2)
        let packed = try bytes(start, entry.packed)
        guard packed.count == entry.packed else { throw ReadError.damaged }
        switch entry.method {
        case 0: return packed
        case 8:
            guard let data = inflate(packed, entry.size), data.count == entry.size else { throw ReadError.damaged }
            return data
        default: throw ReadError.unsupported
        }
    }

    public var histories: [Entry] { Self.histories(entries, name: \.name, size: \.size) }

    /// The files of `all` that can be a listening history, by name: what Spotify and Takeout call them in English, German
    /// and Polish. When none is called like that, every .json and .html that isn't too large.
    public static func histories<File>(_ all: [File], name: (File) -> String, size: (File) -> Int) -> [File] {
        let readable = all.filter { file in
            let name = name(file).lowercased()
            return (name.hasSuffix(".json") || name.hasSuffix(".html")) && !name.contains("__macosx")
        }
        let named = readable.filter { file in
            let last = name(file).lowercased().split(separator: "/").last.map(String.init) ?? ""
            return ["streaminghistory", "streaming_history", "endsong", "watch-history", "wiedergabeverlauf", "historia-ogl", "historia ogl"]
                .contains { last.hasPrefix($0) }
        }
        let chosen = named.isEmpty ? Array(readable.filter { size($0) <= 50 * 1024 * 1024 }) : named
        return Array(chosen.sorted { Array(name($0).utf8).lexicographicallyPrecedes(Array(name($1).utf8)) }.prefix(named.isEmpty ? 200 : 5000))
    }
}
