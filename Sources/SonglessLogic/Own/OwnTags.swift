import Foundation

/// What a music file says about its song (docs/own-files.md, "Reading files"). What isn't in it, can't be read or says
/// nothing ("Track 01") is nil.
public struct OwnTags: Sendable, Equatable {
    /// Where the cover is. Tags can hold it in one piece, or so that it has to be put together first.
    public struct Picture: Sendable, Equatable {
        public var offset: Int?
        public var length: Int
        /// Only without an `offset`.
        var made: [UInt8]?

        init(offset: Int, length: Int) { (self.offset, self.length) = (offset, length) }
        init(made: [UInt8]) { (length, self.made) = (made.count, made) }

        /// The picture's file; nil when it can't be read any more.
        public func data(from bytes: OwnBytes) -> Data? {
            if let made { return Data(made) }
            guard let offset else { return nil }
            let data = bytes.read(offset, length)
            return data.count == length ? Data(data) : nil
        }
    }

    public var title: String?
    public var artists: [String]?
    public var album: String?
    public var albumArtist: String?
    public var track: Int?
    public var disc: Int?
    public var year: Int?
    public var isrc: String?
    /// The words without times.
    public var text: String?
    /// The words as LRC.
    public var timedText: String?
    public var picture: Picture?

    public static let maxBytes = 32 * 1024 * 1024
    public static let maxPicture = 12 * 1024 * 1024
    public static let maxText = 512 * 1024
    public static let maxLength = 500

    public init() {}

    /// Only what isn't known yet.
    mutating func fill(from other: OwnTags) {
        title = title ?? other.title
        artists = artists ?? other.artists
        album = album ?? other.album
        albumArtist = albumArtist ?? other.albumArtist
        track = track ?? other.track
        disc = disc ?? other.disc
        year = year ?? other.year
        isrc = isrc ?? other.isrc
        text = text ?? other.text
        timedText = timedText ?? other.timedText
        picture = picture ?? other.picture
    }

    // MARK: Taking a field: the first one that says something counts

    mutating func take(title value: String) { title = title ?? Self.name(value, .title) }
    mutating func take(album value: String) { album = album ?? Self.name(value, .album) }
    mutating func take(albumArtist value: String) { albumArtist = albumArtist ?? Self.name(value, .artist) }

    mutating func take(artists values: [String]) {
        guard artists == nil else { return }
        var names: [String] = []
        for name in values.prefix(100).compactMap({ Self.name($0, .artist) }) where !names.contains(name) { names.append(name) }
        if !names.isEmpty { artists = names }
    }

    mutating func take(track value: String) { track = track ?? Self.number(value) }
    mutating func take(disc value: String) { disc = disc ?? Self.number(value) }

    mutating func take(date value: String) {
        let digits = value.drop { $0.isWhitespace }.prefix(4)
        if year == nil, digits.count == 4, digits.allSatisfy({ $0.isASCII && $0.isNumber }), let number = Int(digits), number > 0 { year = number }
    }

    mutating func take(isrc value: String) {
        let code = String(String.UnicodeScalarView(value.unicodeScalars.filter { $0.isASCII && $0.properties.isAlphabetic || ("0"..."9").contains($0) })).uppercased()
        if isrc == nil, !code.isEmpty, code.count <= 20 { isrc = code }
    }

    /// Words, with times or without.
    mutating func take(words value: String) {
        let words = OwnText.lines(value)
        guard words.utf8.count <= Self.maxText, words.contains(where: { !$0.isWhitespace }) else { return }
        if Self.isTimed(words) { timedText = timedText ?? words } else { text = text ?? words }
    }

    /// The front cover of them, else the first.
    mutating func take(_ pictures: [(kind: Int, picture: Picture)]) {
        let fitting = pictures.filter { $0.picture.length > 0 && $0.picture.length <= Self.maxPicture }
        picture = picture ?? (fitting.first { $0.kind == 3 } ?? fitting.first)?.picture
    }

    /// The first line that isn't about the file ("[ar:…]") or a part of the song ("[Chorus]") begins with "[mm:ss".
    private static func isTimed(_ words: String) -> Bool {
        func isDigit(_ c: Unicode.Scalar) -> Bool { ("0"..."9").contains(c) }
        for line in words.unicodeScalars.split(separator: "\n") {
            let line = line.drop { $0.properties.isWhitespace }
            guard line.first == "[" else { if line.isEmpty { continue } else { return false } }
            let inside = line.dropFirst()
            guard inside.first.map({ Character($0).isLetter }) != true, inside.first != "#" else { continue }
            let minutes = inside.prefix(while: isDigit)
            let rest = inside.dropFirst(minutes.count)
            return !minutes.isEmpty && rest.first == ":" && rest.dropFirst().prefix(2).count(where: isDigit) == 2
        }
        return false
    }

    static func name(_ value: String, _ field: OwnNames.Field) -> String? {
        let text = line(value)
        return OwnNames.says(text, field) ? text : nil
    }

    /// One line without what isn't shown, at most 500 characters. Every kind of space is a plain one, but not one that holds
    /// words together.
    static func line(_ value: String) -> String {
        var text = String.UnicodeScalarView(), last: Unicode.Scalar?
        // Nothing of a text that long shows anyway.
        for c in value.unicodeScalars.prefix(maxLength * 8) {
            if c.properties.isWhitespace {
                if c != "\n" || last != "\r" { text.append(c == "\u{A0}" ? c : " ") }
            } else if c.properties.generalCategory != .control {
                // The mark of UTF-16 read the wrong way round is no character.
                text.append(c == "\u{FFFE}" ? "\u{FFFD}" : c)
            }
            last = c
        }
        return OwnText.trimmed(String(OwnText.trimmed(String(text)).prefix(maxLength)))
    }

    /// "3/12" is 3.
    static func number(_ value: String) -> Int? {
        let digits = value.drop { $0.isWhitespace }.prefix { $0.isASCII && $0.isNumber }
        return Int(digits).flatMap { (1...99_999).contains($0) ? $0 : nil }
    }
}

/// The bytes of a text in a tag, and what is done to texts here as on Windows.
enum OwnText {
    /// Without spaces of any kind at both ends. (Foundation's sets have more in them, and not the same everywhere.)
    static func trimmed(_ text: String) -> String {
        let all = text.unicodeScalars
        guard let first = all.firstIndex(where: { !$0.properties.isWhitespace }), let last = all.lastIndex(where: { !$0.properties.isWhitespace }) else { return "" }
        return String(all[first...last])
    }

    /// Each kind of line break as "\n".
    static func lines(_ text: String) -> String {
        var out: [UInt8] = [], last: UInt8 = 0
        out.reserveCapacity(text.utf8.count)
        for byte in text.utf8 {
            if byte == 13 { out.append(10) } else if byte != 10 || last != 13 { out.append(byte) }
            last = byte
        }
        return String(decoding: out, as: UTF8.self)
    }

    /// Latin-1; written as UTF-8 by many, and then it is that.
    static func latin(_ bytes: some Collection<UInt8>) -> String {
        String(validating: bytes, as: UTF8.self) ?? String(String.UnicodeScalarView(bytes.map { Unicode.Scalar($0) }))
    }

    /// Up to the first zero byte.
    static func untilZero(_ bytes: some Collection<UInt8>) -> String { latin(bytes.prefix { $0 != 0 }) }

    static func utf16(_ bytes: some Collection<UInt8>, bigFirst: Bool) -> String {
        var units: [UInt16] = []
        units.reserveCapacity(bytes.count / 2)
        var first: UInt8?
        for byte in bytes {
            if let one = first {
                units.append(bigFirst ? UInt16(one) << 8 | UInt16(byte) : UInt16(byte) << 8 | UInt16(one))
                first = nil
            } else {
                first = byte
            }
        }
        return String(decoding: units, as: UTF16.self)
    }
}
