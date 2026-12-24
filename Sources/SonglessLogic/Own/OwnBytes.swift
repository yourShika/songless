import Foundation

/// A music file as bytes to look at: its length and "read n bytes at x", never anything that writes. What is asked for beyond
/// the end isn't there, so a size in a broken file never leads to a read or an allocation larger than the file.
/// Not for several threads at once.
public final class OwnBytes {
    public let length: Int
    /// The file couldn't be read any more (the drive is gone, no permission): what was found in it counts for nothing.
    public private(set) var failed = false

    private let handle: FileHandle?
    /// What was read last; the whole of it without a file.
    private var window: [UInt8]
    private var windowStart = 0
    private static let windowSize = 64 * 1024

    public init(_ data: some Sequence<UInt8>) {
        window = Array(data)
        length = window.count
        handle = nil
    }

    /// Nil when the file can't be opened.
    public init?(_ file: URL) {
        guard file.isFileURL, let handle = try? FileHandle(forReadingFrom: file), let end = try? handle.seekToEnd(), let length = Int(exactly: end) else { return nil }
        self.handle = handle
        self.length = length
        window = []
    }

    deinit { try? handle?.close() }

    /// The bytes from `start` on, fewer than `count` only at the end of the file.
    public func read(_ start: Int, _ count: Int) -> [UInt8] {
        guard start >= 0, count > 0, start < length, !failed else { return [] }
        let end = start + min(count, length - start)
        if start >= windowStart, end <= windowStart + window.count { return Array(window[start - windowStart..<end - windowStart]) }
        guard end - start < Self.windowSize else { return load(start, end - start) }
        window = load(start, min(Self.windowSize, length - start))
        windowStart = start
        return Array(window.prefix(end - start))
    }

    private func load(_ start: Int, _ count: Int) -> [UInt8] {
        guard let handle else { return [] }
        do {
            try handle.seek(toOffset: UInt64(start))
            var bytes: [UInt8] = []
            while bytes.count < count, let more = try handle.read(upToCount: count - bytes.count), !more.isEmpty { bytes.append(contentsOf: more) }
            if bytes.count == count { return bytes }
        } catch {}
        failed = true
        return []
    }

    subscript(_ at: Int) -> UInt8? {
        if at >= windowStart, at < windowStart + window.count { return window[at - windowStart] }
        return read(at, 1).first
    }

    /// The highest byte first; nil beyond the end.
    func big(_ at: Int, _ count: Int) -> UInt64? {
        let bytes = read(at, count)
        return bytes.count == count ? bytes.big : nil
    }

    /// The lowest byte first; nil beyond the end.
    func little(_ at: Int, _ count: Int) -> UInt64? {
        let bytes = read(at, count)
        return bytes.count == count ? bytes.little : nil
    }

    func text(_ at: Int, _ count: Int) -> String { String(decoding: read(at, count), as: UTF8.self) }
}

extension Sequence<UInt8> {
    /// At most eight bytes as a number, the highest first.
    var big: UInt64 { reduce(0) { $0 << 8 | UInt64($1) } }
}

extension BidirectionalCollection<UInt8> {
    var little: UInt64 { reversed().big }
}

extension RandomAccessCollection<UInt8> where Index == Int {
    /// `count` bytes `at` places from the start; nil when they aren't there.
    func part(_ at: Int, _ count: Int) -> SubSequence? {
        guard at >= 0, count >= 0, at <= self.count, count <= self.count - at else { return nil }
        return self[startIndex + at..<startIndex + at + count]
    }
}

/// Counts what a file is made of, so that a broken or hostile one ends.
final class OwnCount {
    private var left: Int
    init(_ most: Int = OwnFacts.maxPieces) { left = most }
    /// False: enough of them.
    func next() -> Bool {
        left -= 1
        return left >= 0
    }
}
