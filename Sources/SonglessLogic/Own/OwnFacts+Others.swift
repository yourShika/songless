import Foundation

/// WAV and AIFF: chunks one after the other.
extension OwnFacts {
    private static func chunks(_ bytes: OwnBytes, from start: Int, to end: Int, bigFirst: Bool, _ count: OwnCount, _ body: (String, Range<Int>) -> Void) {
        var at = start
        while at + 8 <= end, count.next() {
            let head = bytes.read(at, 8)
            guard head.count == 8 else { return }
            let size = min(Int(bigFirst ? head[4...].big : head[4...].little), end - at - 8)
            body(OwnText.latin(head[..<4]), at + 8..<at + 8 + size)
            at += 8 + size + size % 2
        }
    }

    private static func words(_ bytes: OwnBytes, _ content: Range<Int>) -> String {
        OwnText.untilZero(bytes.read(content.lowerBound, min(content.count, OwnTags.maxText)))
    }

    static func wav(_ bytes: OwnBytes) throws -> OwnFacts {
        var facts = OwnFacts(), perSecond = 0, id3: Int?
        let count = OwnCount()
        chunks(bytes, from: 12, to: bytes.length, bigFirst: false, count) { kind, content in
            let at = content.lowerBound
            switch kind {
            case "fmt ":
                let format = bytes.read(at, min(content.count, 16))
                guard format.count >= 14 else { return }
                facts.channels = Int(format[2..<4].little)
                facts.sampleRate = Int(format[4..<8].little)
                // PCM, floating point and the kind that says which in its extension have blocks of one size; the others are packed.
                let packed = Int(format[8..<12].little), blocks = Int(format[4..<8].little) * Int(format[12..<14].little)
                perSecond = [1, 3, 0xFFFE].contains(format[0..<2].little) && blocks > 0 || packed == 0 ? blocks : packed
            // A size of a recording that was never finished goes to the end of the file.
            case "data": if facts.sound.isEmpty { facts.sound = [content] }
            case "id3 ", "ID3 ": id3 = id3 ?? at
            case "LIST":
                guard bytes.text(at, 4) == "INFO", content.count >= 4 else { return }
                chunks(bytes, from: at + 4, to: content.upperBound, bigFirst: false, count) { kind, content in
                    switch kind {
                    case "INAM": facts.tags.take(title: words(bytes, content))
                    case "IART": facts.tags.take(artists: [words(bytes, content)])
                    case "IPRD": facts.tags.take(album: words(bytes, content))
                    case "ICRD": facts.tags.take(date: words(bytes, content))
                    case "ITRK": facts.tags.take(track: words(bytes, content))
                    default: break
                    }
                }
            default: break
            }
        }
        guard perSecond > 0, let sound = facts.sound.first else { throw Problem.damaged }
        if let id3, let block = OwnID3.block(bytes, at: id3), let tags = OwnID3.tags(bytes, block) { facts.tags.fill(from: tags) }
        facts.format = "wav"
        facts.seconds = Double(sound.count) / Double(perSecond)
        return facts
    }

    static func aiff(_ bytes: OwnBytes) throws -> OwnFacts {
        var facts = OwnFacts(), frames = 0.0, rate = 0.0, id3: Int?
        chunks(bytes, from: 12, to: bytes.length, bigFirst: true, OwnCount()) { kind, content in
            let at = content.lowerBound
            switch kind {
            case "COMM":
                let format = bytes.read(at, min(content.count, 18))
                guard format.count == 18 else { return }
                facts.channels = Int(format[0..<2].big)
                frames = Double(format[2..<6].big)
                // Ten bytes: 15 bits of exponent, then the number with its first bit written out.
                let exponent = Int(format[8..<10].big & 0x7FFF) - 16_383
                if (0..<32).contains(exponent) { rate = Double(format[10..<18].big) / Double(sign: .plus, exponent: 63 - exponent, significand: 1) }
            case "SSND": if facts.sound.isEmpty { facts.sound = [content] }
            case "NAME": facts.tags.take(title: words(bytes, content))
            case "AUTH": facts.tags.take(artists: [words(bytes, content)])
            case "ID3 ", "id3 ": id3 = id3 ?? at
            default: break
            }
        }
        guard rate >= 1 else { throw Problem.damaged }
        if let id3, let block = OwnID3.block(bytes, at: id3), let tags = OwnID3.tags(bytes, block) { facts.tags.fill(from: tags) }
        facts.format = "aiff"
        facts.sampleRate = Int(rate.rounded())
        facts.seconds = frames / rate
        return facts
    }
}

/// WMA (ASF): objects with a 16-byte name each.
extension OwnFacts {
    private static func guid(_ text: String) -> [UInt8] {
        let hex = Array(text.utf8.filter { $0 != UInt8(ascii: "-") })
        let b = stride(from: 0, to: 32, by: 2).map { UInt8(String(decoding: hex[$0..<$0 + 2], as: UTF8.self), radix: 16)! }
        return [b[3], b[2], b[1], b[0], b[5], b[4], b[7], b[6]] + b[8...]
    }

    private static let encryption = [guid("2211B3FB-BD23-11D2-B4B7-00A0C955FC6E"), guid("298AE614-2622-4C17-B935-DAE07EE9289C"),
                                     guid("43058533-6981-49E6-9B74-AD12CB86D58C")]
    private static let fileProperties = guid("8CABDCA1-A947-11CF-8EE4-00C00C205365")
    private static let streamProperties = guid("B7DC0791-A9B7-11CF-8EE6-00C00C205365")
    private static let sound = guid("F8699E40-5B4D-11CF-A8FD-00805F5C442B")
    private static let video = guid("BC19EFC0-5B4D-11CF-A8FD-00805F5C442B")
    private static let description = guid("75B22633-668E-11CF-A6D9-00AA0062CE6C")
    private static let moreDescription = guid("D2D0A440-E307-11D2-97F0-00A0C95EA850")

    static func wma(_ bytes: OwnBytes) throws -> OwnFacts {
        guard let size = bytes.little(16, 8), size <= UInt64(bytes.length), size >= 30 else { throw Problem.damaged }
        let end = Int(size), count = OwnCount()
        var facts = OwnFacts(), hasVideo = false, hasSound = false, at = 30
        func text(_ at: Int, _ size: Int) -> String {
            String(OwnText.utf16(bytes.read(at, min(size, OwnTags.maxLength * 32)), bigFirst: false).prefix { $0 != "\0" })
        }
        while at + 24 <= end, count.next(), let size = bytes.little(at + 16, 8) {
            let name = bytes.read(at, 16)
            if encryption.contains(name) { throw Problem.protected }
            guard size >= 24, size <= UInt64(end - at) else { break }
            let content = at + 24, next = at + Int(size)
            at = next
            switch name {
            case fileProperties:
                if content + 64 <= next, let length = bytes.little(content + 40, 8), let leadIn = bytes.little(content + 56, 8) {
                    facts.seconds = Double(length) / 1e7 - Double(leadIn) / 1000
                }
            case streamProperties:
                let kind = bytes.read(content, 16)
                if kind == video { hasVideo = true }
                if kind == sound, !hasSound, content + 62 <= next {
                    hasSound = true
                    facts.channels = bytes.little(content + 56, 2).map(Int.init)
                    facts.sampleRate = bytes.little(content + 58, 4).map(Int.init)
                }
            case description:
                let sizes = (0..<2).compactMap { bytes.little(content + $0 * 2, 2).map(Int.init) }
                guard sizes.count == 2, content + 10 + sizes[0] + sizes[1] <= next else { break }
                facts.tags.take(title: text(content + 10, sizes[0]))
                facts.tags.take(artists: [text(content + 10 + sizes[0], sizes[1])])
            case moreDescription:
                var one = content + 2
                for _ in 0..<(bytes.little(content, 2) ?? 0) {
                    guard let nameSize = bytes.little(one, 2).map(Int.init), let size = bytes.little(one + 2 + nameSize + 2, 2).map(Int.init) else { break }
                    let value = one + 2 + nameSize + 4
                    guard value + size <= next, count.next() else { break }
                    if bytes.little(value - 4, 2) == 0, text(one + 2, nameSize) == "WM/AlbumTitle" { facts.tags.take(album: text(value, size)) }
                    one = value + size
                }
            default: break
            }
        }
        if hasVideo { throw Problem.unsupported }
        guard hasSound else { throw Problem.damaged }
        facts.format = "wma"
        facts.sound = [0..<bytes.length]
        return facts
    }
}

/// WebM and Matroska: elements in elements, their names and sizes numbers of 1 to 8 bytes. Their tags aren't read.
extension OwnFacts {
    static func matroska(_ bytes: OwnBytes) throws -> OwnFacts {
        let count = OwnCount()
        /// Each element in `range`; `body` says whether to go on.
        func each(_ range: Range<Int>, _ body: (_ name: UInt64, _ content: Range<Int>) -> Bool) {
            var at = range.lowerBound
            while at < range.upperBound, count.next(), let first = bytes[at] {
                let nameSize = first.leadingZeroBitCount + 1
                guard nameSize <= 4, let name = bytes.big(at, nameSize), let second = bytes[at + nameSize] else { return }
                let sizeSize = second.leadingZeroBitCount + 1
                guard sizeSize <= 8, let raw = bytes.big(at + nameSize, sizeSize) else { return }
                let content = at + nameSize + sizeSize, most = UInt64(1) << UInt64(7 * sizeSize) - 1, size = raw & most
                guard content <= range.upperBound else { return }
                // All ones: not known when it was written. What is larger than what it stands in ends with that.
                let end = size == most || size > UInt64(range.upperBound - content) ? range.upperBound : content + Int(size)
                guard body(name, content..<end) else { return }
                at = end
            }
        }
        func decimal(_ content: Range<Int>) -> Double? {
            guard let bits = bytes.big(content.lowerBound, content.count) else { return nil }
            return content.count == 8 ? Double(bitPattern: bits) : content.count == 4 ? Double(Float(bitPattern: UInt32(bits))) : nil
        }
        func number(_ content: Range<Int>) -> UInt64? { (1...8).contains(content.count) ? bytes.big(content.lowerBound, content.count) : nil }

        var facts = OwnFacts(), type = "", scale = 1_000_000.0, length = 0.0, hasTracks = false, hasVideo = false, hasSound = false
        each(0..<bytes.length) { name, content in
            if name == 0x1A45DFA3 {
                each(content) { name, content in
                    if name == 0x4282 { type = String(bytes.text(content.lowerBound, min(content.count, 20)).prefix { $0 != "\0" }) }
                    return true
                }
            }
            guard name == 0x18538067 else { return true }
            each(content) { name, content in
                if name == 0x1549A966 {
                    each(content) { name, content in
                        if name == 0x2AD7B1, let value = number(content) { scale = Double(value) }
                        if name == 0x4489, let value = decimal(content) { length = value }
                        return true
                    }
                } else if name == 0x1654AE6B {
                    hasTracks = true
                    each(content) { name, content in
                        guard name == 0xAE else { return true }
                        var kind: UInt64 = 0, rate = 8000.0, channels = 1
                        each(content) { name, content in
                            if name == 0x83 { kind = number(content) ?? 0 }
                            guard name == 0xE1 else { return true }
                            each(content) { name, content in
                                if name == 0xB5, let value = decimal(content), (1...1e7).contains(value) { rate = value }
                                if name == 0x9F, let value = number(content), value < 256 { channels = Int(value) }
                                return true
                            }
                            return true
                        }
                        if kind == 1 { hasVideo = true }
                        if kind == 2, !hasSound {
                            hasSound = true
                            facts.sampleRate = Int(rate.rounded())
                            facts.channels = channels
                        }
                        return true
                    }
                }
                // Behind these two there is only sound.
                return !(hasTracks && length > 0)
            }
            return false
        }
        if hasVideo { throw Problem.unsupported }
        guard hasSound else { throw Problem.damaged }
        facts.format = type == "webm" ? "webm" : "mka"
        facts.seconds = length * scale / 1e9
        facts.sound = [0..<bytes.length]
        return facts
    }
}
