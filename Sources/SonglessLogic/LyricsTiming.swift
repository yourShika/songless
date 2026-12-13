import Foundation

// The listener's own timing of a song's lyrics and the version they chose. Port:
// windows/src/OpenMusic.Core/Support/LyricsTiming.cs, the same rules; both run Fixtures/lyrics.json.

/// Which lyrics a song shows when the listener chose them by hand; nil (no choice) is what Songless finds by itself.
public enum LyricsChoice: Hashable, Sendable {
    /// No lyrics for this song.
    case off
    /// This entry of LRCLIB.
    case lrclib(Int)

    private static let lrclibPrefix = "lrclib:"

    /// As saved (`LyricsRecord.choice`): `none` or `lrclib:<id>`. Nil for anything else: a kind only a newer Songless
    /// knows counts as no choice here.
    public init?(_ text: String?) {
        guard let text else { return nil }
        if text == "none" {
            self = .off
        } else if text.hasPrefix(Self.lrclibPrefix), let id = Int(text.dropFirst(Self.lrclibPrefix.count)), id > 0 {
            self = .lrclib(id)
        } else {
            return nil
        }
    }

    public var text: String {
        switch self {
        case .off: "none"
        case .lrclib(let id): Self.lrclibPrefix + String(id)
        }
    }
}

/// How far a song's lyrics are moved, in ms: positive is later, negative is earlier.
public enum LyricsOffset {
    /// A video with a long scene before the music needs minutes.
    public static let limit = 600_000
    /// The buttons' steps.
    public static let small = 100
    public static let large = 500
    /// "Sung now" is tapped after the line was heard starting.
    static let reaction: TimeInterval = 0.2

    /// Within `limit`, in tenths of a second.
    public static func clamped(_ ms: Int) -> Int {
        let held = min(limit, max(-limit, ms))
        return Int((Double(held) / Double(small)).rounded()) * small
    }

    public static func moved(_ ms: Int, by step: Int) -> Int { clamped(clamped(ms) + step) }

    /// The move that puts the line the lyrics time at `line` (as the source has it) where the song is now.
    public static func synced(line: TimeInterval, now: TimeInterval) -> Int {
        guard line.isFinite, now.isFinite else { return 0 }
        let seconds = min(Double(limit), max(-Double(limit), now - reaction - line))
        return clamped(Int((seconds * 1000).rounded()))
    }

    /// The same for a line as it is shown, with the lyrics moved by `offset` already.
    public static func synced(shown: TimeInterval, offset: Int, now: TimeInterval) -> Int {
        synced(line: shown - Double(offset) / 1000, now: now)
    }

    /// "+0.3", "−1.5", "0.0": always one decimal, with the sign a listener reads.
    public static func text(_ ms: Int, decimalSeparator: String = ".") -> String {
        let tenths = abs(clamped(ms)) / small
        return (ms == 0 || tenths == 0 ? "" : ms > 0 ? "+" : "−") + "\(tenths / 10)\(decimalSeparator)\(tenths % 10)"
    }
}

extension Lyrics {
    /// The same lyrics `ms` later (negative: earlier): lines, words and line ends alike. Lines moved to before the song
    /// keep their negative times, so each can be moved back.
    public func moved(ms: Int) -> Lyrics {
        guard ms != 0, isSynced else { return self }
        let shift = Double(ms) / 1000
        func at(_ time: TimeInterval) -> TimeInterval { time + shift }
        var copy = self
        copy.lines = lines.map { line in
            LyricLine(time: line.time.map(at), text: line.text, words: line.words?.map { LyricWord(time: at($0.time), text: $0.text) },
                      end: line.end.map(at))
        }
        return copy
    }
}
