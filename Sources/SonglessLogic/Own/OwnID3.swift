import Foundation

/// ID3v2 blocks (2.2, 2.3 and 2.4) and the ID3v1 at a file's end.
enum OwnID3 {
    struct Block {
        var version: UInt8
        var flags: UInt8
        /// Its frames, and where what comes behind it begins.
        var body: Range<Int>
        var end: Int
    }

    /// The block that begins here. A size beyond the end of the file is none.
    static func block(_ bytes: OwnBytes, at start: Int) -> Block? {
        let head = bytes.read(start, 10)
        guard head.count == 10, head.starts(with: [0x49, 0x44, 0x33]), (2...4).contains(head[3]) else { return nil }
        let size = sevenBits(head[6...])
        let end = start + 10 + size + (head[3] == 4 && head[5] & 0x10 != 0 ? 10 : 0)
        return end <= bytes.length ? Block(version: head[3], flags: head[5], body: start + 10..<start + 10 + size, end: end) : nil
    }

    /// Behind all blocks from here on.
    static func skip(_ bytes: OwnBytes, from start: Int) throws -> Int {
        var at = start
        let count = OwnCount()
        while let block = block(bytes, at: at) {
            guard count.next() else { throw OwnFacts.Problem.damaged }
            at = block.end
        }
        return at
    }

    private static func sevenBits(_ bytes: some Collection<UInt8>) -> Int { bytes.prefix(4).reduce(0) { $0 << 7 | Int($1 & 0x7F) } }

    /// "FF 00" stands for FF.
    private static func undone(_ bytes: [UInt8]) -> [UInt8] {
        var out: [UInt8] = []
        out.reserveCapacity(bytes.count)
        var last: UInt8 = 0
        for byte in bytes {
            if last == 0xFF, byte == 0 {
                last = 0
                continue
            }
            out.append(byte)
            last = byte
        }
        return out
    }

    /// The three letters of 2.2.
    private static let old = ["TT2": "TIT2", "TP1": "TPE1", "TP2": "TPE2", "TAL": "TALB", "TRK": "TRCK", "TPA": "TPOS", "TYE": "TYER", "TRC": "TSRC",
                              "PIC": "APIC", "ULT": "USLT", "SLT": "SYLT"]
    private static let wanted: Set<String> = Set(old.values).union(["TDRC"])

    /// What the block says; nil when it isn't read (too large, packed as a whole).
    static func tags(_ file: OwnBytes, _ block: Block) -> OwnTags? {
        let version = block.version
        guard block.body.count <= OwnTags.maxBytes, !(version == 2 && block.flags & 0x40 != 0) else { return nil }
        var bytes = file, at = block.body.lowerBound, end = block.body.upperBound
        if version < 4, block.flags & 0x80 != 0 {
            bytes = OwnBytes(undone(file.read(at, end - at)))
            (at, end) = (0, bytes.length)
        }
        if version > 2, block.flags & 0x40 != 0 {
            let size = bytes.read(at, 4)
            guard size.count == 4 else { return OwnTags() }
            at += version == 3 ? 4 + Int(size.big) : sevenBits(size)
        }
        let headSize = version == 2 ? 6 : 10
        func name(_ at: Int) -> String? {
            guard at + headSize <= end else { return nil }
            let letters = bytes.read(at, version == 2 ? 3 : 4)
            return letters.allSatisfy { (65...90).contains($0) || (48...57).contains($0) } ? String(decoding: letters, as: UTF8.self) : nil
        }
        /// Another frame, padding or the end.
        func isBorder(_ at: Int) -> Bool { at == end || at < end && (bytes[at] == 0 || name(at) != nil) }

        var tags = OwnTags(), pictures: [(kind: Int, picture: OwnTags.Picture)] = [], timed: String?
        let count = OwnCount()
        while count.next(), let raw = name(at) {
            let head = bytes.read(at, headSize)
            var size = version == 2 ? Int(head[3...].big) : Int(head[4..<8].big)
            if version == 4 {
                // An old iTunes wrote plain numbers.
                let seven = sevenBits(head[4..<8])
                if isBorder(at + headSize + seven) || !isBorder(at + headSize + size) { size = seven }
            }
            var start = at + headSize
            guard size <= end - start else { break }
            let stop = start + size
            at = stop
            let kind = old[raw] ?? raw, flags = version == 2 ? 0 : head[9]
            guard wanted.contains(kind) else { continue }
            var isUndone = false
            if version == 3 {
                if flags & 0xC0 != 0 { continue }
                if flags & 0x20 != 0 { start += 1 }
            } else if version == 4 {
                if flags & 0x0C != 0 { continue }
                if flags & 0x40 != 0 { start += 1 }
                if flags & 0x01 != 0 { start += 4 }
                isUndone = flags & 0x02 != 0 || block.flags & 0x80 != 0
            }
            guard start < stop else { continue }
            let isPicture = kind == "APIC"
            // The largest text would still be too large.
            guard isPicture || stop - start <= OwnTags.maxText * 4 else { continue }
            var frame = bytes, from = start, to = stop
            if isUndone {
                guard stop - start <= OwnTags.maxPicture * 2 else { continue }
                frame = OwnBytes(undone(bytes.read(start, stop - start)))
                (from, to) = (0, frame.length)
            }
            if isPicture {
                if let picture = picture(frame, from, to, version, isFile: frame === file) { pictures.append(picture) }
                continue
            }
            let content = frame.read(from, to - from)
            guard let encoding = content.first else { continue }
            switch kind {
            case "USLT":
                // Language, a name, the words.
                if let named = content.part(4, max(0, content.count - 4)) { tags.take(words: strings(rest(named, encoding), encoding).first ?? "") }
            case "SYLT":
                if timed == nil { timed = lines(content, encoding) }
            default:
                let texts = strings(content.dropFirst(), encoding), one = texts.first ?? ""
                switch kind {
                case "TIT2": tags.take(title: one)
                case "TPE1": tags.take(artists: version == 4 ? texts : [one])
                case "TPE2": tags.take(albumArtist: one)
                case "TALB": tags.take(album: one)
                case "TRCK": tags.take(track: one)
                case "TPOS": tags.take(disc: one)
                case "TYER", "TDRC": tags.take(date: one)
                case "TSRC": tags.take(isrc: one)
                default: break
                }
            }
        }
        if let timed { tags.timedText = timed }
        tags.take(pictures)
        return tags
    }

    // MARK: Texts in frames

    private static func isWide(_ encoding: UInt8) -> Bool { encoding == 1 || encoding == 2 }

    /// The place of the zero that ends a text, a pair of them in UTF-16; the count when there is none.
    private static func zero(_ bytes: some RandomAccessCollection<UInt8>, _ encoding: UInt8) -> Int {
        guard isWide(encoding) else { return bytes.firstIndex(of: 0).map { bytes.distance(from: bytes.startIndex, to: $0) } ?? bytes.count }
        var i = bytes.startIndex, n = 0
        while n + 1 < bytes.count {
            let next = bytes.index(after: i)
            if bytes[i] == 0, bytes[next] == 0 { return n }
            i = bytes.index(after: next)
            n += 2
        }
        return bytes.count
    }

    /// Behind the first text.
    private static func rest(_ bytes: ArraySlice<UInt8>, _ encoding: UInt8) -> ArraySlice<UInt8> {
        bytes.dropFirst(zero(bytes, encoding) + (isWide(encoding) ? 2 : 1))
    }

    private static func strings(_ bytes: ArraySlice<UInt8>, _ encoding: UInt8) -> [String] {
        var out: [String] = [], left = bytes, bigFirst = encoding == 2
        while !left.isEmpty, out.count < 100 {
            let one = left.prefix(zero(left, encoding))
            switch encoding {
            case 1, 2:
                let hasMark = one.starts(with: [0xFE, 0xFF]) || one.starts(with: [0xFF, 0xFE])
                if hasMark { bigFirst = one.first == 0xFE }
                out.append(OwnText.utf16(hasMark ? one.dropFirst(2) : one, bigFirst: bigFirst))
            case 3: out.append(String(decoding: one, as: UTF8.self))
            default: out.append(OwnText.latin(one))
            }
            left = rest(left, encoding)
        }
        return out
    }

    /// `SYLT`: pieces with a time each. A line begins at the first piece and at each that starts with a line break.
    private static func lines(_ content: [UInt8], _ encoding: UInt8) -> String? {
        // Language, 2 for milliseconds, what it is, a name.
        guard let named = content.part(6, max(0, content.count - 6)), content[4] == 2 else { return nil }
        var left = rest(named, encoding), lines: [(at: UInt64, words: String)] = []
        let count = OwnCount()
        while !left.isEmpty, count.next() {
            let words = strings(left.prefix(zero(left, encoding)), encoding).first ?? ""
            left = rest(left, encoding)
            guard left.count >= 4 else { break }
            let at = left.prefix(4).big
            left = left.dropFirst(4)
            if lines.isEmpty || words.first?.isNewline == true {
                lines.append((at, String(words.drop { $0.isNewline })))
            } else {
                lines[lines.count - 1].words += words
            }
        }
        func two(_ n: UInt64) -> String { n < 10 ? "0\(n)" : "\(n)" }
        let text = lines.map { line in
            let words = line.words.split(whereSeparator: \.isNewline).joined(separator: " ")
            return "[\(two(line.at / 60_000)):\(two(line.at / 1000 % 60)).\(two(line.at % 1000 / 10))]\(words)"
        }.joined(separator: "\n")
        return lines.contains { $0.words.contains { !$0.isWhitespace } } && text.utf8.count <= OwnTags.maxText ? text : nil
    }

    /// `isFile`: a place in `bytes` is the file's.
    private static func picture(_ bytes: OwnBytes, _ start: Int, _ end: Int, _ version: UInt8, isFile: Bool) -> (kind: Int, picture: OwnTags.Picture)? {
        let head = bytes.read(start, min(end - start, 64 * 1024))
        guard let encoding = head.first else { return nil }
        var left = head.dropFirst(), kind: ArraySlice<UInt8>
        if version == 2 {
            kind = left.prefix(3)
            left = left.dropFirst(3)
        } else {
            kind = left.prefix { $0 != 0 }
            left = left.dropFirst(kind.count + 1)
        }
        guard !kind.elementsEqual("-->".utf8), let what = left.first else { return nil }
        left = rest(left.dropFirst(), encoding)
        let at = start + head.count - left.count
        guard !left.isEmpty, end - at <= OwnTags.maxPicture else { return nil }
        return (Int(what), isFile ? .init(offset: at, length: end - at) : .init(made: bytes.read(at, end - at)))
    }

    // MARK: ID3v1

    /// The 128 bytes before `end`; nil when there are none.
    static func old(_ bytes: OwnBytes, end: Int) -> OwnTags? {
        let tag = bytes.read(end - 128, 128)
        guard tag.count == 128, tag.starts(with: "TAG".utf8) else { return nil }
        var tags = OwnTags()
        tags.take(title: OwnText.untilZero(tag[3..<33]))
        tags.take(artists: [OwnText.untilZero(tag[33..<63])])
        tags.take(album: OwnText.untilZero(tag[63..<93]))
        tags.take(date: OwnText.untilZero(tag[93..<97]))
        if tag[125] == 0, tag[126] != 0 { tags.track = Int(tag[126]) }
        return tags
    }
}
