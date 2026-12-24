import Foundation

/// The id of a file's sound (docs/own-files.md, "The id"): the same after its tags were edited, it was renamed or copied to
/// another device. Port: windows/src/OpenMusic.Core/Library/Own/OwnPrint.cs; both read Fixtures/own-prints.json.
public enum OwnPrint {
    static let piece = 65_536
    static let pieces = 5

    /// 40 hex digits; nil when the file can't be read any more.
    public static func of(_ bytes: OwnBytes, _ facts: OwnFacts) -> String? { of(bytes, sound: facts.sound) }

    static func of(_ bytes: OwnBytes, sound: [Range<Int>]) -> String? {
        let length = sound.reduce(0) { $0 + $1.count }
        var data = Data("songless-own-1\n".utf8)
        data.append(contentsOf: (0..<8).map { UInt8(truncatingIfNeeded: length >> (56 - 8 * $0)) })
        if length <= piece * pieces {
            append(&data, bytes, sound, 0, length)
        } else {
            for k in 0..<pieces { append(&data, bytes, sound, (length - piece) * k / (pieces - 1), piece) }
        }
        guard !bytes.failed, data.count == 23 + min(length, piece * pieces) else { return nil }
        return String(SHA256Hex.of(data).prefix(40))
    }

    /// `count` bytes of the sound from `start` on, as if its pieces were one.
    private static func append(_ data: inout Data, _ bytes: OwnBytes, _ sound: [Range<Int>], _ start: Int, _ count: Int) {
        var skip = start, left = count
        for part in sound where left > 0 {
            if skip >= part.count {
                skip -= part.count
                continue
            }
            let some = bytes.read(part.lowerBound + skip, min(left, part.count - skip))
            data.append(contentsOf: some)
            left -= some.count
            skip = 0
        }
    }
}
