import Foundation

/// Small tools for fragmented MP4 audio (YouTube's DASH itag 140, SoundCloud's HLS `init.mp4` + `.m4s` segments):
/// read a segment index, join segments into one playable file, and move a stretch's timestamps to start at 0.
public enum FragmentedMP4 {
    public struct Failure: LocalizedError {
        public let errorDescription: String?
        init(_ text: String) { errorDescription = text }
    }

    /// A `sidx` box: where each segment starts in time and how many bytes it takes.
    public struct Index: Sendable {
        public var earliest: TimeInterval
        public var firstOffset: Int
        public var references: [(size: Int, duration: TimeInterval)]
    }

    /// Reads the `sidx` box starting at `position` of `data`.
    public static func parseIndex(_ data: Data, at position: Int) throws -> Index {
        var r = Reader(data: data, position: position)
        let size = Int(try r.u32())
        guard try r.fourCC() == "sidx", size > 0 else { throw Failure("no sidx") }
        let version = try r.u8()
        try r.skip(3)  // flags
        try r.skip(4)  // reference_ID
        let timescale = Double(try r.u32())
        guard timescale > 0 else { throw Failure("bad sidx timescale") }
        let earliest = version == 0 ? Double(try r.u32()) : Double(try r.u64())
        let firstOffset = version == 0 ? Int(try r.u32()) : Int(try r.u64())
        try r.skip(2)
        let count = Int(try r.u16())
        var refs: [(size: Int, duration: TimeInterval)] = []
        for _ in 0..<count {
            let word = try r.u32()
            let duration = Double(try r.u32())
            try r.skip(4)
            refs.append((size: Int(word & 0x7FFF_FFFF), duration: duration / timescale))
        }
        return Index(earliest: earliest / timescale, firstOffset: firstOffset, references: refs)
    }

    /// Whether a file's sound lies in fragments, as YouTube hands it out, and not flat, as the PC keeps it. Reads only what its
    /// first boxes are.
    public static func isFragmented(_ file: URL) -> Bool {
        guard let handle = try? FileHandle(forReadingFrom: file) else { return false }
        defer { try? handle.close() }
        var at: UInt64 = 0
        for _ in 0..<32 {
            guard (try? handle.seek(toOffset: at)) != nil, let head = try? handle.read(upToCount: 16), head.count >= 8 else { return false }
            let type = fourCC(head, 4)
            if type == "moof" || type == "mdat" { return type == "moof" }
            var size = UInt64(readU32(head, 0))
            if size == 1, head.count == 16 { size = readU64(head, 8) }
            guard size >= 8, size < 1 << 40 else { return false }
            at += size
        }
        return false
    }

    /// The top-level boxes of `data` as (type, range). Nil when `data` isn't a sequence of MP4 boxes (an MP3).
    public static func boxes(_ data: Data) -> [(type: String, range: Range<Int>)]? {
        var out: [(String, Range<Int>)] = []
        var pos = 0
        while pos + 8 <= data.count {
            var size = Int(readU32(data, pos))
            if size == 1, pos + 16 <= data.count { size = Int(readU64(data, pos + 8)) }
            if size == 0 { size = data.count - pos }
            guard size >= 8, pos + size <= data.count else { return nil }
            out.append((fourCC(data, pos + 4), pos..<(pos + size)))
            pos += size
        }
        return pos == data.count ? out : nil
    }

    /// A segment without the boxes only a streaming client needs (`styp`, `sidx`), so segments joined after one
    /// `ftyp`+`moov` read as one ordinary fragmented MP4. Data that isn't MP4 boxes comes back unchanged.
    public static func strippingSegmentBoxes(_ data: Data) -> Data {
        guard let boxes = boxes(data), boxes.contains(where: { $0.type == "styp" || $0.type == "sidx" }) else { return data }
        var out = Data(capacity: data.count)
        for box in boxes where box.type != "styp" && box.type != "sidx" {
            out.append(data.subdata(in: (data.startIndex + box.range.lowerBound)..<(data.startIndex + box.range.upperBound)))
        }
        return out
    }

    /// Moves every fragment's decode time (`moof/traf/tfdt`) back by the first one's, so a stretch cut from the
    /// middle of a song starts at 0.
    public static func rebase(_ data: inout Data) throws {
        var base: UInt64?
        var pos = 0
        while pos + 8 <= data.count {
            let size = Int(readU32(data, pos))
            guard size >= 8, pos + size <= data.count else { break }
            if fourCC(data, pos + 4) == "moof" {
                var child = pos + 8
                while child + 8 <= pos + size {
                    let childSize = Int(readU32(data, child))
                    guard childSize >= 8 else { break }
                    if fourCC(data, child + 4) == "traf" {
                        var leaf = child + 8
                        while leaf + 8 <= child + childSize {
                            let leafSize = Int(readU32(data, leaf))
                            guard leafSize >= 8 else { break }
                            if fourCC(data, leaf + 4) == "tfdt" {
                                let version = data[data.startIndex + leaf + 8]
                                let at = leaf + 12
                                let value = version == 1 ? readU64(data, at) : UInt64(readU32(data, at))
                                if base == nil { base = value }
                                let moved = value >= base! ? value - base! : 0
                                if version == 1 { writeU64(&data, at, moved) } else { writeU32(&data, at, UInt32(truncatingIfNeeded: moved)) }
                            }
                            leaf += leafSize
                        }
                    }
                    child += childSize
                }
            }
            pos += size
        }
        guard base != nil else { throw Failure("no fragments") }
    }

    private struct Reader {
        let data: Data
        var position: Int
        mutating func u8() throws -> UInt8 {
            guard position + 1 <= data.count else { throw Failure("box cut short") }
            defer { position += 1 }
            return data[data.startIndex + position]
        }
        mutating func u16() throws -> UInt16 { UInt16(try u8()) << 8 | UInt16(try u8()) }
        mutating func u32() throws -> UInt32 { UInt32(try u16()) << 16 | UInt32(try u16()) }
        mutating func u64() throws -> UInt64 { UInt64(try u32()) << 32 | UInt64(try u32()) }
        mutating func fourCC() throws -> String { String(decoding: [try u8(), try u8(), try u8(), try u8()], as: UTF8.self) }
        mutating func skip(_ n: Int) throws {
            guard position + n <= data.count else { throw Failure("box cut short") }
            position += n
        }
    }

    private static func byte(_ d: Data, _ i: Int) -> UInt8 { d[d.startIndex + i] }
    static func readU32(_ d: Data, _ i: Int) -> UInt32 {
        UInt32(byte(d, i)) << 24 | UInt32(byte(d, i + 1)) << 16 | UInt32(byte(d, i + 2)) << 8 | UInt32(byte(d, i + 3))
    }
    static func readU64(_ d: Data, _ i: Int) -> UInt64 { UInt64(readU32(d, i)) << 32 | UInt64(readU32(d, i + 4)) }
    static func fourCC(_ d: Data, _ i: Int) -> String {
        String(decoding: [byte(d, i), byte(d, i + 1), byte(d, i + 2), byte(d, i + 3)], as: UTF8.self)
    }
    private static func writeU32(_ d: inout Data, _ i: Int, _ v: UInt32) {
        for k in 0..<4 { d[d.startIndex + i + k] = UInt8(truncatingIfNeeded: v >> (24 - 8 * UInt32(k))) }
    }
    private static func writeU64(_ d: inout Data, _ i: Int, _ v: UInt64) {
        writeU32(&d, i, UInt32(truncatingIfNeeded: v >> 32))
        writeU32(&d, i + 4, UInt32(truncatingIfNeeded: v))
    }
}
