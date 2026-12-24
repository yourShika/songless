import Foundation

/// MP3 and AAC in ADTS: frames one after the other, with tags at both ends.
extension OwnFacts {
    private struct Frame {
        var isAAC: Bool
        var version: UInt8
        var size: Int
        var samples: Int
        var rate: Int
        var channels: Int?
        /// The sound a file ends up with has one kind of frame.
        func isLike(_ other: Frame) -> Bool { isAAC == other.isAAC && version == other.version && rate == other.rate }
    }

    /// Bytes looked at for a first frame: a file without one in there has none.
    private static let maxSearch = 32 * 1024 * 1024

    static func mpeg(_ bytes: OwnBytes, from start: Int) throws -> OwnFacts {
        var facts = OwnFacts(), hasTags = false
        let blocks = OwnCount()
        var at = 0
        while at < start, blocks.next(), let block = OwnID3.block(bytes, at: at) {
            if let tags = OwnID3.tags(bytes, block) {
                facts.tags.fill(from: tags)
                hasTags = true
            }
            at = block.end
        }
        let (end, old) = soundEnd(bytes, from: start)
        if !hasTags, let old { facts.tags = old }

        at = start
        var first: Frame?, frames = 0, promised: Int?
        while at < end {
            guard let frame = frame(bytes, at, end), first.map(frame.isLike) ?? true, at + frame.size <= end,
                  at + frame.size == end || self.frame(bytes, at + frame.size, end) != nil else {
                // Not a frame, or the start of one by chance: on to the next byte that could begin one.
                at = nextMark(bytes, at + 1, first == nil ? min(end, start + maxSearch) : end) ?? end
                continue
            }
            var counts = true
            if first == nil {
                first = frame
                if !frame.isAAC, let (isHeader, count) = header(bytes, at, frame), isHeader {
                    counts = false
                    promised = count
                    if promised != nil { break }
                }
            }
            if counts { frames += 1 }
            at += frame.size
        }
        guard let first else { throw Problem.damaged }
        facts.format = first.isAAC ? "aac" : "mp3"
        facts.seconds = Double(promised ?? frames) * Double(first.samples) / Double(first.rate)
        facts.sampleRate = first.rate
        facts.channels = first.channels
        facts.sound = [start..<end]
        return facts
    }

    private static func nextMark(_ bytes: OwnBytes, _ start: Int, _ end: Int) -> Int? {
        var at = start
        while at < end {
            let some = bytes.read(at, min(16 * 1024, end - at))
            if let i = some.firstIndex(of: 0xFF) { return at + i }
            guard !some.isEmpty else { return nil }
            at += some.count
        }
        return nil
    }

    private static let rates = [44_100, 48_000, 32_000]
    private static let rates1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320]
    private static let rates2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160]
    private static let ratesAAC = [96_000, 88_200, 64_000, 48_000, 44_100, 32_000, 24_000, 22_050, 16_000, 12_000, 11_025, 8000, 7350]

    private static func frame(_ bytes: OwnBytes, _ at: Int, _ end: Int) -> Frame? {
        guard at + 7 <= end, bytes[at] == 0xFF else { return nil }
        let h = bytes.read(at, 7)
        guard h.count == 7, h[1] & 0xE0 == 0xE0 else { return nil }
        if h[1] & 0xF6 == 0xF0 {
            let size = Int(h[3] & 3) << 11 | Int(h[4]) << 3 | Int(h[5] >> 5), rate = Int(h[2] >> 2 & 15), channels = Int(h[2] & 1) << 2 | Int(h[3] >> 6)
            guard size > 7, ratesAAC.indices.contains(rate) else { return nil }
            return Frame(isAAC: true, version: 0, size: size, samples: 1024, rate: ratesAAC[rate], channels: channels == 7 ? 8 : channels == 0 ? nil : channels)
        }
        // Layer III of MPEG 1, 2 or 2.5.
        let version = h[1] >> 3 & 3, bits = Int(h[2] >> 4), rate = Int(h[2] >> 2 & 3)
        guard h[1] & 6 == 2, version != 1, (1...14).contains(bits), rate < 3 else { return nil }
        let hertz = rates[rate] >> (version == 3 ? 0 : version == 2 ? 1 : 2)
        let size = (version == 3 ? 144 : 72) * (version == 3 ? rates1 : rates2)[bits] * 1000 / hertz + Int(h[2] >> 1 & 1)
        return Frame(isAAC: false, version: version, size: size, samples: version == 3 ? 1152 : 576, rate: hertz, channels: h[3] >> 6 == 3 ? 1 : 2)
    }

    /// An encoder's own frame at the front: it holds no sound, and mostly the number of the frames.
    private static func header(_ bytes: OwnBytes, _ at: Int, _ frame: Frame) -> (Bool, Int?)? {
        let side = frame.version == 3 ? (frame.channels == 1 ? 17 : 32) : (frame.channels == 1 ? 9 : 17)
        let head = bytes.read(at, min(frame.size, 64))
        func number(_ at: Int) -> Int? { head.part(at, 4).flatMap { $0.big > 0 ? Int($0.big) : nil } }
        if let name = head.part(4 + side, 4), name.elementsEqual("Xing".utf8) || name.elementsEqual("Info".utf8) {
            let hasFrames = head.part(8 + side, 4).map { $0.big & 1 == 1 } ?? false
            return (true, hasFrames ? number(12 + side) : nil)
        }
        if head.part(36, 4)?.elementsEqual("VBRI".utf8) == true { return (true, number(50)) }
        return nil
    }

    /// Before the tags at the end: ID3v1 is the last, APE and Lyrics3 stand before it.
    private static func soundEnd(_ bytes: OwnBytes, from start: Int) -> (Int, OwnTags?) {
        var end = bytes.length
        let old = end - 128 >= start ? OwnID3.old(bytes, end: end) : nil
        if old != nil { end -= 128 }
        let count = OwnCount(100)
        while count.next() {
            let tail = bytes.read(end - 32, 32)
            guard end - 32 >= start, tail.count == 32 else { break }
            var size: Int?
            if tail.starts(with: "APETAGEX".utf8) {
                size = Int(tail[12..<16].little) + (tail[23] & 0x80 != 0 ? 32 : 0)
            } else if tail[23...].elementsEqual("LYRICS200".utf8) {
                size = Int(String(decoding: tail[17..<23], as: UTF8.self)).map { $0 + 15 }
                // Nine letters by chance are no tag: it has to begin where it says.
                if let there = size, there < 26 || there > end - start || !bytes.read(end - there, 11).elementsEqual("LYRICSBEGIN".utf8) { size = nil }
            }
            guard let size, size >= 15, size <= end - start else { break }
            end -= size
        }
        return (end, old)
    }
}
