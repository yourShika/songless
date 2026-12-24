import Foundation

/// What a music file's name says when its tags don't, and which tags say nothing (docs/own-files.md, "Names from the file").
/// Port: windows/src/OpenMusic.Core/Library/Own/OwnNames.cs; both read Fixtures/own-names.json.
public enum OwnNames {
    public enum Field: Sendable { case title, artist, album }

    public struct Guess: Equatable, Sendable {
        public var title: String
        public var artist: String?
        public var track: Int?
        public var disc: Int?
    }

    /// The music files of one folder: a number without a separator is a track's only when others there begin the same way.
    public struct Folder: Sendable {
        private let numbered: Int

        public init(_ files: some Sequence<String>) { numbered = files.count { OwnNames.beginsWithNumber(OwnNames.bare($0)) } }

        /// For one of its files.
        public func guess(_ file: String) -> Guess { OwnNames.guess(file, isNumbered: numbered >= 3) }
    }

    /// - Parameter others: the other music files in its folder.
    public static func guess(_ file: String, others: [String] = []) -> Guess {
        guess(file, isNumbered: others.count { beginsWithNumber(bare($0)) } >= 2)
    }

    private static func guess(_ file: String, isNumbered: Bool) -> Guess {
        let name = bare(file)
        var (rest, track, disc) = number(name, isNumbered: isNumbered)
        if rest.isEmpty { (rest, track, disc) = (name, nil, nil) }
        let (artist, title) = PlaylistFiles.splitName(rest)
        return Guess(title: title, artist: artist.isEmpty ? nil : artist, track: track.flatMap { $0 > 0 ? $0 : nil }, disc: disc.flatMap { $0 > 0 ? $0 : nil })
    }

    /// The folder's name as the album: only when no file in it has one (`albums`: what their tags say), and not for the folder
    /// the listener chose (`isRoot`) or one that is only a disc.
    public static func album(folder: String, isRoot: Bool, albums: some Sequence<String?>) -> String? {
        let name = spaced(folder)
        guard !isRoot, !name.isEmpty, !albums.contains(where: { $0 != nil }) else { return nil }
        return !isDisc(name) && says(name, .album) ? name : nil
    }

    /// "CD 1", "Disc2".
    static func isDisc(_ folder: String) -> Bool {
        let lower = folder.lowercased()
        return ["cd", "disc", "disk"].contains { disc in
            guard lower.hasPrefix(disc) else { return false }
            let number = lower.dropFirst(disc.count).trimmingCharacters(in: .whitespaces)
            return !number.isEmpty && number.allSatisfy(isDigit)
        }
    }

    private static func isDigit(_ c: Character) -> Bool { c.isASCII && c.isNumber }
    private static func isDigit(_ c: Unicode.Scalar) -> Bool { ("0"..."9").contains(c) }

    // Names are taken apart by their scalars, as on Windows: a mark behind a separator leaves it one.

    /// Without the ending.
    private static func bare(_ file: String) -> String {
        guard let dot = file.unicodeScalars.lastIndex(of: "."), dot > file.startIndex else { return spaced(file) }
        return spaced(String(file.unicodeScalars[..<dot]))
    }

    private static func spaced(_ name: String) -> String {
        name.precomposedStringWithCanonicalMapping.unicodeScalars.split { $0 == "_" || $0.properties.isWhitespace }
            .map { String($0) }.joined(separator: " ").replacingOccurrences(of: "\u{FFFE}", with: "\u{FFFD}")
    }

    /// Two digits, a space and something that is no hyphen.
    private static func beginsWithNumber(_ name: String) -> Bool {
        let name = name.unicodeScalars
        let digits = name.prefix(while: isDigit), rest = name.dropFirst(digits.count)
        return digits.count == 2 && rest.first == " " && rest.dropFirst().first.map { $0 != "-" } == true
    }

    private static func number(_ name: String, isNumbered: Bool) -> (rest: String, track: Int?, disc: Int?) {
        let digits = name.unicodeScalars.prefix(while: isDigit), rest = name.unicodeScalars.dropFirst(digits.count)
        guard (1...3).contains(digits.count), let first = rest.first else { return (name, nil, nil) }
        func without(_ rest: Substring.UnicodeScalarView) -> String { OwnText.trimmed(String(rest)) }
        func Int(_ digits: Substring.UnicodeScalarView) -> Swift.Int? { Swift.Int(String(digits)) }
        if digits.count < 3, first == "-" {
            let second = rest.dropFirst().prefix(while: isDigit)
            if second.count == 2, rest.dropFirst(3).first == " " { return (without(rest.dropFirst(4)), Int(second), Int(digits)) }
        }
        if first == "." || first == ")", rest.dropFirst().first.map(isDigit) != true { return (without(rest.dropFirst()), Int(digits), nil) }
        let hyphen = rest.drop { $0 == " " }
        if digits.count < 3, hyphen.first == "-", hyphen.dropFirst().first.map(isDigit) != true { return (without(hyphen.dropFirst()), Int(digits), nil) }
        if isNumbered, beginsWithNumber(name) { return (without(rest), Int(digits), nil) }
        return (name, nil, nil)
    }

    // MARK: Tags that say nothing

    private static let nothing: [Field: Set<String>] = [
        .title: ["-", "track", "audio track", "audiotrack", "untitled", "unbenannt"],
        .artist: ["unknown artist", "unknown", "unbekannter interpret", "unbekannter künstler", "nieznany wykonawca", "<unknown>", "artist"],
        .album: ["unknown album", "unbekanntes album", "nieznany album", "unknown", "<unknown>"],
    ]
    /// With a number of up to three digits behind them.
    private static let numbered = ["audio track", "audiotrack", "track", "titel", "ścieżka", "utwór"]

    /// Whether a tag is a name at all; "Track 01" and "Unknown Artist" aren't.
    public static func says(_ text: String, _ field: Field) -> Bool {
        let text = OwnText.trimmed(text).precomposedStringWithCanonicalMapping.lowercased()
        guard !text.isEmpty, nothing[field]?.contains(text) != true else { return false }
        guard field == .title else { return true }
        return !numbered.contains { word in
            guard text.hasPrefix(word) else { return false }
            let number = OwnText.trimmed(String(text.dropFirst(word.count)))
            return (1...3).contains(number.count) && number.allSatisfy(isDigit)
        }
    }
}
