import Foundation

// What the listener set for a song's lyrics (collection `lyrics`) and lines translated on one of their iPhones
// (`translation`), hub/PROTOCOL.md 7a. Port: windows/src/OpenMusic.Core/Library/LyricsRecords.cs.

/// How a song's lyrics are shown; its id is the song that plays, `<provider>:<trackId>`. Lyrics shown as they are found
/// have no record.
public struct LyricsRecord: Codable, Sendable, Hashable {
    /// Later by this many ms, earlier when negative. Nil: as the source times them.
    public var offsetMs: Int?
    /// Which lyrics: `lrclib:<id>`, or `none` for none at all. Nil: what Songless finds.
    public var choice: String?

    public init(offsetMs: Int? = nil, choice: String? = nil) {
        self.offsetMs = offsetMs == 0 ? nil : offsetMs
        self.choice = choice
    }

    /// An offset that can't be one counts as none; the choice is still there.
    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        let offset = container.sharedNumber(forKey: .offsetMs).flatMap { abs($0) <= 3_600_000 ? Int($0.rounded()) : nil }
        self.init(offsetMs: offset, choice: try container.decodeIfPresent(String.self, forKey: .choice))
    }

    public var isEmpty: Bool { offsetMs == nil && choice == nil }
}

/// A song's lines in another language; its id is `<language>:<provider>:<trackId>`. Only an iPhone makes them, on the
/// iPhone itself.
public struct TranslationRecord: Codable, Sendable, Hashable {
    /// The language they were sung in.
    public var from: String?
    /// The translated text by the line's key (`LyricsTranslation.key`).
    public var lines: [String: String]

    public init(from: String? = nil, lines: [String: String]) {
        self.from = from
        self.lines = lines
    }

    public static func id(language: String, song: String) -> String { "\(language):\(song)" }
}

extension SharedSpec where Value == LyricsRecord {
    public static var lyrics: SharedSpec<LyricsRecord> { SharedSpec("lyrics", cap: 5000, whenFull: .refuse) }
}

extension SharedSpec where Value == TranslationRecord {
    /// Made again when needed, so not in the backup; about 3 KB a song.
    public static var translation: SharedSpec<TranslationRecord> {
        SharedSpec("translation", cap: 400, isAutomatic: true, isInBackup: false)
    }
}
