import Foundation
import OpenMusicCore

/// Saves a few seconds of a YouTube DASH video (fragmented MP4) by downloading only what is needed: the header,
/// the segment index, and the segments that cover the wanted stretch. The segments' timestamps are moved to start
/// at 0, so the result is a small, ordinary fragmented MP4 that plays from its first frame. Reliable where
/// `AVAssetExportSession` over the network is not (slow, and stopped by iOS when the app leaves the foreground).
enum CanvasSegments {
    struct Failure: LocalizedError {
        let errorDescription: String?
        init(_ text: String) { errorDescription = text }
    }

    /// Writes the clip to `file` and returns how many seconds it holds (at least `length` when the video is long enough),
    /// and where in it `start` falls (the clip begins at the segment that holds `start`).
    static func save(_ url: URL, userAgent: String, initRange: ClosedRange<Int>, indexRange: ClosedRange<Int>,
                     start: TimeInterval, length: TimeInterval, to file: URL) async throws -> (covered: TimeInterval, offset: TimeInterval) {
        let head = try await fetch(url, userAgent: userAgent, bytes: 0...indexRange.upperBound)
        guard head.count > indexRange.upperBound else { throw Failure("short header") }
        let sidx = try parseIndex(head, at: indexRange.lowerBound)
        // Segments covering [start, start + length].
        var time = sidx.earliest
        var offset = indexRange.upperBound + 1 + sidx.firstOffset
        var first: Int?
        var firstTime: TimeInterval = 0
        var end = offset
        var covered: TimeInterval = 0
        for ref in sidx.references {
            let segStart = time, segEnd = time + ref.duration
            if first == nil, segEnd > start {
                first = offset
                firstTime = segStart
            }
            if first != nil {
                end = offset + ref.size
                covered = segEnd - firstTime
                if segEnd >= start + length { break }
            }
            time = segEnd
            offset += ref.size
        }
        guard let first, covered > 1 else { throw Failure("no segments at \(Int(start)) s") }
        var body = try await fetch(url, userAgent: userAgent, bytes: first...(end - 1))
        guard body.count == end - first else { throw Failure("short segments") }
        try rebase(&body)
        var out = Data(head.prefix(initRange.upperBound + 1))
        out.append(body)
        try out.write(to: file, options: .atomic)
        return (covered, max(0, start - firstTime))
    }

    private static func fetch(_ url: URL, userAgent: String, bytes: ClosedRange<Int>) async throws -> Data {
        var request = URLRequest(url: url, timeoutInterval: 30)
        request.setValue("bytes=\(bytes.lowerBound)-\(bytes.upperBound)", forHTTPHeaderField: "Range")
        request.setValue(userAgent, forHTTPHeaderField: "User-Agent")
        let (data, response) = try await URLSession.shared.data(for: request)
        guard let http = response as? HTTPURLResponse, http.statusCode == 206 || http.statusCode == 200 else {
            throw Failure("HTTP \((response as? HTTPURLResponse)?.statusCode ?? 0)")
        }
        // A server that ignored the range sent the whole file: take the part asked for.
        if http.statusCode == 200, data.count > bytes.upperBound { return data.subdata(in: bytes.lowerBound..<(bytes.upperBound + 1)) }
        return data
    }

    struct Index {
        var earliest: TimeInterval
        var firstOffset: Int
        var references: [(size: Int, duration: TimeInterval)]
    }

    static func parseIndex(_ data: Data, at position: Int) throws -> Index {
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
        var refs: [(Int, TimeInterval)] = []
        for _ in 0..<count {
            let word = try r.u32()
            let duration = Double(try r.u32())
            try r.skip(4)
            refs.append((Int(word & 0x7FFF_FFFF), duration / timescale))
        }
        return Index(earliest: earliest / timescale, firstOffset: firstOffset, references: refs.map { (size: $0.0, duration: $0.1) })
    }

    /// Moves every fragment's decode time (`moof/traf/tfdt`) back by the first one's, so the clip starts at 0.
    static func rebase(_ data: inout Data) throws {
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
            guard position + 1 <= data.count else { throw Failure("sidx cut short") }
            defer { position += 1 }
            return data[data.startIndex + position]
        }
        mutating func u16() throws -> UInt16 { UInt16(try u8()) << 8 | UInt16(try u8()) }
        mutating func u32() throws -> UInt32 { UInt32(try u16()) << 16 | UInt32(try u16()) }
        mutating func u64() throws -> UInt64 { UInt64(try u32()) << 32 | UInt64(try u32()) }
        mutating func fourCC() throws -> String { String(decoding: [try u8(), try u8(), try u8(), try u8()], as: UTF8.self) }
        mutating func skip(_ n: Int) throws {
            guard position + n <= data.count else { throw Failure("sidx cut short") }
            position += n
        }
    }

    private static func byte(_ d: Data, _ i: Int) -> UInt8 { d[d.startIndex + i] }
    private static func readU32(_ d: Data, _ i: Int) -> UInt32 {
        UInt32(byte(d, i)) << 24 | UInt32(byte(d, i + 1)) << 16 | UInt32(byte(d, i + 2)) << 8 | UInt32(byte(d, i + 3))
    }
    private static func readU64(_ d: Data, _ i: Int) -> UInt64 { UInt64(readU32(d, i)) << 32 | UInt64(readU32(d, i + 4)) }
    private static func fourCC(_ d: Data, _ i: Int) -> String {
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
