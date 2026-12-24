import Foundation

/// FLAC and Ogg (Vorbis, Opus), with the comments they share.
extension OwnFacts {
    static func flac(_ bytes: OwnBytes, _ start: Int) throws -> OwnFacts {
        var facts = OwnFacts(), pictures: [(kind: Int, picture: OwnTags.Picture)] = []
        var at = start + 4, isLast = false
        let count = OwnCount()
        while !isLast {
            let head = bytes.read(at, 4)
            guard head.count == 4, count.next() else { throw Problem.damaged }
            let size = Int(head[1...].big), content = at + 4
            guard content + size <= bytes.length else { throw Problem.damaged }
            switch head[0] & 0x7F {
            case 0:
                guard let info = bytes.big(content + 10, 8), size >= 18, info >> 44 > 0 else { throw Problem.damaged }
                facts.sampleRate = Int(info >> 44)
                facts.channels = Int(info >> 41 & 7) + 1
                facts.seconds = Double(info & 0xF_FFFF_FFFF) / Double(info >> 44)
            case 4: if let (tags, more) = comments(bytes.read(content, size)) {
                facts.tags.fill(from: tags)
                pictures += more
            }
            case 6: if let picture = picture(bytes, content, content + size, isFile: true) { pictures.append(picture) }
            default: break
            }
            at = content + size
            isLast = head[0] & 0x80 != 0
        }
        facts.format = "flac"
        facts.tags.take(pictures)
        facts.sound = [at..<bytes.length]
        return facts
    }

    /// A FLAC picture block, also the one Vorbis comments hold as Base64.
    private static func picture(_ bytes: OwnBytes, _ start: Int, _ end: Int, isFile: Bool) -> (kind: Int, picture: OwnTags.Picture)? {
        guard let kind = bytes.big(start, 4), let mime = bytes.big(start + 4, 4), mime < 1000, bytes.text(start + 8, Int(mime)) != "-->" else { return nil }
        let named = start + 8 + Int(mime)
        guard let name = bytes.big(named, 4), name <= UInt64(end - start) else { return nil }
        let at = named + 4 + Int(name) + 16
        guard let size = bytes.big(at, 4), size > 0, size <= UInt64(OwnTags.maxPicture), at + 4 + Int(size) <= end else { return nil }
        return (Int(kind), isFile ? .init(offset: at + 4, length: Int(size)) : .init(made: bytes.read(at + 4, Int(size))))
    }

    /// Vorbis comments: "NAME=text", the names in any case. Nil when a size in them can't be.
    private static func comments(_ block: [UInt8]) -> (OwnTags, [(kind: Int, picture: OwnTags.Picture)])? {
        func number(_ at: Int) -> Int? { block.part(at, 4).map { Int($0.little) } }
        guard let maker = number(0), let total = number(4 + maker) else { return nil }
        var at = 8 + maker, tags = OwnTags(), artists: [String] = [], pictures: [(kind: Int, picture: OwnTags.Picture)] = []
        for _ in 0..<min(total, maxPieces) {
            guard let size = number(at), let comment = block.part(at + 4, size) else { return nil }
            at += 4 + size
            guard let equals = comment.prefix(100).firstIndex(of: UInt8(ascii: "=")) else { continue }
            let name = String(decoding: comment[..<equals], as: UTF8.self).uppercased(), value = comment[(equals + 1)...]
            if name == "METADATA_BLOCK_PICTURE" {
                guard value.count <= (OwnTags.maxPicture + 70_000) * 4 / 3, let data = Data(base64Encoded: Data(value), options: .ignoreUnknownCharacters) else { continue }
                if let picture = picture(OwnBytes(data), 0, data.count, isFile: false) { pictures.append(picture) }
                continue
            }
            guard value.count <= OwnTags.maxText * 2 else { continue }
            let text = String(decoding: value, as: UTF8.self)
            switch name {
            case "TITLE": tags.take(title: text)
            case "ARTIST": artists.append(text)
            case "ALBUM": tags.take(album: text)
            case "ALBUMARTIST": tags.take(albumArtist: text)
            case "TRACKNUMBER": tags.take(track: text)
            case "DISCNUMBER": tags.take(disc: text)
            case "DATE": tags.take(date: text)
            case "ISRC": tags.take(isrc: text)
            case "LYRICS", "UNSYNCEDLYRICS", "SYNCEDLYRICS": tags.take(words: text)
            default: break
            }
        }
        tags.take(artists: artists)
        return (tags, pictures)
    }

    // MARK: Ogg

    private struct Page {
        var granule: UInt64
        var laces: [UInt8]
        var content: Int
        var end: Int
    }

    /// The page that begins here, when it is whole.
    private static func page(_ bytes: OwnBytes, _ at: Int) -> Page? {
        let head = bytes.read(at, 27)
        guard head.count == 27, head.starts(with: "OggS".utf8), head[4] == 0 else { return nil }
        let laces = bytes.read(at + 27, Int(head[26])), content = at + 27 + laces.count
        let end = content + laces.reduce(0) { $0 + Int($1) }
        return laces.count == Int(head[26]) && end <= bytes.length ? Page(granule: head[6..<14].little, laces: laces, content: content, end: end) : nil
    }

    static func ogg(_ bytes: OwnBytes) throws -> OwnFacts {
        // The first two packets say what it is and hold the tags.
        var packets: [[UInt8]] = [], open: [UInt8] = [], at = 0
        let count = OwnCount()
        pages: while count.next(), let page = page(bytes, at) {
            var from = page.content
            for lace in page.laces {
                open += bytes.read(from, Int(lace))
                from += Int(lace)
                if lace < 255 {
                    packets.append(open)
                    open = []
                    if packets.count == 2 { break pages }
                }
            }
            guard open.count <= OwnTags.maxBytes else { break }
            at = page.end
        }
        guard let head = packets.first else { throw Problem.damaged }
        var facts = OwnFacts(), skipped: UInt64 = 0, tagsAt = 7
        if head.starts(with: [1] + Array("vorbis".utf8)) {
            guard head.count >= 16 else { throw Problem.damaged }
            facts.format = "ogg"
            facts.sampleRate = Int(head[12..<16].little)
            facts.channels = Int(head[11])
        } else if head.starts(with: "OpusHead".utf8) {
            guard head.count >= 12 else { throw Problem.damaged }
            facts.format = "opus"
            // Always, whatever it was made from.
            facts.sampleRate = 48_000
            facts.channels = Int(head[9])
            skipped = head[10..<12].little
            tagsAt = 8
        } else {
            throw Problem.unsupported
        }
        guard let last = lastGranule(bytes), let rate = facts.sampleRate, rate > 0, last > skipped else { throw Problem.damaged }
        facts.seconds = Double(last - skipped) / Double(rate)
        if packets.count == 2, let (tags, pictures) = comments(Array(packets[1].dropFirst(tagsAt))) {
            facts.tags = tags
            facts.tags.take(pictures)
        }
        facts.sound = [0..<bytes.length]
        return facts
    }

    /// Where the last whole page ends in time. Looked for from the end, or every page of an hour would be read.
    private static func lastGranule(_ bytes: OwnBytes) -> UInt64? {
        let step = 64 * 1024
        var end = bytes.length
        while end > 0, bytes.length - end < 64 * step {
            let start = max(0, end - step), some = bytes.read(start, min(step + 3, bytes.length - start))
            var i = min(some.count - 4, end - start - 1)
            while i >= 0 {
                // All ones: no packet ends on that page.
                if some[i] == 0x4F, some[i + 1] == 0x67, let page = page(bytes, start + i), page.granule <= UInt64(Int64.max) { return page.granule }
                i -= 1
            }
            end = start
        }
        return nil
    }
}
