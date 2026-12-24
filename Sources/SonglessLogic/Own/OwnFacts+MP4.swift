import Foundation

/// M4A and MP4: boxes in boxes.
extension OwnFacts {
    private struct Boxes {
        let bytes: OwnBytes
        let count = OwnCount()

        /// Each box in `range`, in order. One that is larger than what it stands in ends it.
        func each(_ range: Range<Int>, depth: Int, _ body: (_ kind: String, _ content: Range<Int>) throws -> Void) rethrows {
            guard depth <= 16 else { return }
            var at = range.lowerBound
            while at + 8 <= range.upperBound {
                let head = bytes.read(at, 16)
                guard head.count >= 8 else { return }
                let kind = OwnText.latin(head[4..<8])
                var size = head[..<4].big, headSize = 8
                if size == 1 {
                    guard head.count == 16 else { return }
                    (size, headSize) = (head[8...].big, 16)
                } else if size == 0 {
                    size = UInt64(range.upperBound - at)
                }
                let left = UInt64(range.upperBound - at)
                // Sound that was cut off is still sound.
                if size > left, depth == 1, kind == "mdat" { size = left }
                guard size >= headSize, size <= left, count.next() else { return }
                let end = at + Int(size)
                try body(kind, at + headSize..<end)
                at = end
            }
        }
    }

    private struct Track {
        var id: UInt64?
        var kind = ""
        var scale: UInt64 = 0
        var entry: (kind: String, content: Range<Int>)?
    }

    static func mp4(_ bytes: OwnBytes) throws -> OwnFacts {
        var facts = OwnFacts()
        let boxes = Boxes(bytes: bytes)
        var length: (scale: UInt64, units: UInt64)?
        var tracks: [Track] = [], defaults: [UInt64: UInt64] = [:], fragments: [(track: UInt64?, samples: Double)] = []
        var list: Range<Int>?

        try boxes.each(0..<bytes.length, depth: 1) { kind, content in
            switch kind {
            case "mdat": if !content.isEmpty { facts.sound.append(content) }
            case "moov":
                try boxes.each(content, depth: 2) { kind, content in
                    let at = content.lowerBound
                    switch kind {
                    case "mvhd":
                        let isLong = bytes[at] == 1
                        guard let scale = bytes.big(at + (isLong ? 20 : 12), 4), let units = bytes.big(at + (isLong ? 24 : 16), isLong ? 8 : 4) else { return }
                        // All ones: not known.
                        length = (scale, units == (isLong ? .max : 0xFFFF_FFFF) ? 0 : units)
                    case "mvex":
                        boxes.each(content, depth: 3) { kind, content in
                            if kind == "trex", let id = bytes.big(content.lowerBound + 4, 4) { defaults[id] = bytes.big(content.lowerBound + 12, 4) }
                        }
                    case "trak": tracks.append(try track(boxes, content))
                    case "udta":
                        boxes.each(content, depth: 3) { kind, content in
                            guard kind == "meta" else { return }
                            // QuickTime's has no version in front.
                            let isBare = bytes.text(content.lowerBound + 4, 4) == "hdlr"
                            boxes.each(min(content.lowerBound + (isBare ? 0 : 4), content.upperBound)..<content.upperBound, depth: 4) { kind, content in
                                if kind == "ilst", list == nil { list = content }
                            }
                        }
                    default: break
                    }
                }
            case "moof":
                boxes.each(content, depth: 2) { kind, content in
                    if kind == "traf" { fragments += samples(boxes, content, defaults) }
                }
            default: break
            }
        }
        // A cover (chapters' pictures too) isn't a video.
        if tracks.contains(where: { $0.kind == "vide" && !["jpeg", "png ", "mjpa", "mjpb"].contains($0.entry?.kind ?? "") }) { throw Problem.unsupported }
        guard let sound = tracks.first(where: { $0.kind == "soun" }), let entry = sound.entry, let length else { throw Problem.damaged }
        if length.units > 0, length.scale > 0 {
            facts.seconds = Double(length.units) / Double(length.scale)
        } else {
            let units = fragments.reduce(0) { $0 + ($1.track == nil || sound.id == nil || $1.track == sound.id ? $1.samples : 0) }
            facts.seconds = sound.scale > 0 ? units / Double(sound.scale) : 0
        }
        let at = entry.content.lowerBound
        facts.format = entry.kind == "alac" ? "alac" : "m4a"
        facts.channels = bytes.big(at + 16, 2).map(Int.init)
        facts.sampleRate = bytes.big(at + 24, 2).map(Int.init)
        // More than 65535 don't fit there.
        if facts.sampleRate ?? 0 == 0 { facts.sampleRate = Int(sound.scale) }
        if let list, list.count <= OwnTags.maxBytes { facts.tags = tags(boxes, list) }
        return facts
    }

    private static func track(_ boxes: Boxes, _ content: Range<Int>) throws -> Track {
        let bytes = boxes.bytes
        var track = Track()
        try boxes.each(content, depth: 3) { kind, content in
            // No track may have the number 0.
            if kind == "tkhd" { track.id = bytes.big(content.lowerBound + (bytes[content.lowerBound] == 1 ? 20 : 12), 4).flatMap { $0 > 0 ? $0 : nil } }
            guard kind == "mdia" else { return }
            try boxes.each(content, depth: 4) { kind, content in
                if kind == "hdlr" { track.kind = bytes.text(content.lowerBound + 8, 4) }
                if kind == "mdhd" { track.scale = bytes.big(content.lowerBound + (bytes[content.lowerBound] == 1 ? 20 : 12), 4) ?? 0 }
                guard kind == "minf" else { return }
                try boxes.each(content, depth: 5) { kind, content in
                    guard kind == "stbl" else { return }
                    try boxes.each(content, depth: 6) { kind, content in
                        guard kind == "stsd", content.count >= 8 else { return }
                        try boxes.each(content.lowerBound + 8..<content.upperBound, depth: 7) { kind, content in
                            if ["drms", "drmi", "enca", "encv"].contains(kind) { throw Problem.protected }
                            if track.entry == nil { track.entry = (kind, content) }
                            // What is behind an entry's own fields: a sound's are 28 bytes (more in QuickTime's versions 1 and 2), a picture's 78.
                            let version = bytes.big(content.lowerBound + 8, 2) ?? 0
                            for fields in [28 + (version == 1 ? 16 : version == 2 ? 36 : 0), 78] where content.count > fields {
                                try boxes.each(content.lowerBound + fields..<content.upperBound, depth: 8) { kind, _ in
                                    if kind == "sinf" { throw Problem.protected }
                                }
                            }
                        }
                    }
                }
            }
        }
        return track
    }

    /// The length of a fragment's samples: each has its own, or the fragment's, or the track's.
    private static func samples(_ boxes: Boxes, _ content: Range<Int>, _ defaults: [UInt64: UInt64]) -> [(track: UInt64?, samples: Double)] {
        let bytes = boxes.bytes
        var id: UInt64?, each: UInt64 = defaults.count == 1 ? defaults.first!.value : 0, sum = 0.0
        boxes.each(content, depth: 3) { kind, content in
            let at = content.lowerBound
            guard let flags = bytes.big(at + 1, 3) else { return }
            if kind == "tfhd" {
                id = bytes.big(at + 4, 4)
                if let id, let usual = defaults[id] { each = usual }
                if flags & 8 != 0 { each = bytes.big(at + 8 + (flags & 1 != 0 ? 8 : 0) + (flags & 2 != 0 ? 4 : 0), 4) ?? each }
            }
            guard kind == "trun", let count = bytes.big(at + 4, 4) else { return }
            guard flags & 0x100 != 0 else { return sum += Double(count) * Double(each) }
            let start = at + 8 + (flags & 1 != 0 ? 4 : 0) + (flags & 4 != 0 ? 4 : 0), step = 4 * (flags & 0xF00).nonzeroBitCount
            guard start < content.upperBound else { return }
            for i in 0..<min(Int(count), (content.upperBound - start) / step) { sum += Double(bytes.big(start + i * step, 4) ?? 0) }
        }
        return [(id, sum)]
    }

    private static func tags(_ boxes: Boxes, _ list: Range<Int>) -> OwnTags {
        let bytes = boxes.bytes
        var tags = OwnTags()
        boxes.each(list, depth: 5) { kind, content in
            var values: [(type: UInt64, content: Range<Int>)] = []
            guard ["©nam", "©ART", "aART", "©alb", "trkn", "disk", "©day", "covr", "©lyr"].contains(kind) else { return }
            boxes.each(content, depth: 6) { kind, content in
                if kind == "data", content.count >= 8 { values.append((bytes.big(content.lowerBound, 4) ?? 0, content.lowerBound + 8..<content.upperBound)) }
            }
            guard let first = values.first else { return }
            if kind == "covr" { return tags.take([(3, .init(offset: first.content.lowerBound, length: first.content.count))]) }
            let texts = values.prefix(100).map { type, content -> String in
                guard content.count <= OwnTags.maxText * 2 else { return "" }
                let text = bytes.read(content.lowerBound, content.count)
                return type == 2 ? OwnText.utf16(text, bigFirst: true) : OwnText.latin(text)
            }
            let number = bytes.big(first.content.lowerBound + 2, 2).flatMap { first.content.count >= 4 && $0 > 0 ? Int($0) : nil }
            switch kind {
            case "©nam": tags.take(title: texts[0])
            case "©ART": tags.take(artists: texts)
            case "aART": tags.take(albumArtist: texts[0])
            case "©alb": tags.take(album: texts[0])
            case "©day": tags.take(date: texts[0])
            case "©lyr": tags.take(words: texts[0])
            case "trkn": tags.track = tags.track ?? number
            case "disk": tags.disc = tags.disc ?? number
            default: break
            }
        }
        return tags
    }
}
