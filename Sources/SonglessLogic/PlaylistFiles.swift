import Foundation

/// One song of a playlist file: what M3U8 and CSV export write and import reads back.
/// Port of windows/src/OpenMusic.Core/Support/PlaylistFiles.cs; both read and write the same files
/// (Fixtures/playlist-files.json).
public struct PlaylistFileEntry: Hashable, Sendable {
    public var title: String
    public var artist: String
    public var album: String
    /// Seconds, when known.
    public var duration: TimeInterval?
    /// The service's display name ("YouTube Music"), when known.
    public var service: String
    /// The song's web link.
    public var link: String

    public init(title: String = "", artist: String = "", album: String = "", duration: TimeInterval? = nil, service: String = "", link: String = "") {
        self.title = title
        self.artist = artist
        self.album = album
        self.duration = duration
        self.service = service
        self.link = link
    }

    /// - Parameter match: for one of the listener's own files the service's song it stands for (`OwnShare.shared`), written
    ///   instead. Without one there is only what the song is called: where a file is never leaves the device.
    public init(_ track: Track, match: Track? = nil) {
        let track = track.provider == .local ? match ?? track : track
        self.init(title: track.title, artist: track.artistLine, album: track.album?.title ?? "", duration: track.duration,
                  service: track.provider == .local ? "" : track.provider.displayName, link: track.webURL?.absoluteString ?? "")
    }

    /// The service the link points at, else the service column's.
    public var linkedService: ProviderID? {
        if let url = URL(string: link), let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https", let host = url.host?.lowercased() {
            if host.hasSuffix("youtube.com") || host == "youtu.be" { return .youtubeMusic }
            if host.hasSuffix("spotify.com") { return .spotify }
            if host.hasSuffix("soundcloud.com") { return .soundcloud }
        }
        return ProviderID.allCases.first { service.lowercased() == $0.displayName.lowercased() || service.lowercased() == $0.rawValue.lowercased() }
    }

    /// The song's id on `linkedService`, when the link names one (YouTube's `v`, Spotify's track).
    public var linkedID: String? {
        guard let url = URL(string: link), let service = linkedService, let host = url.host?.lowercased() else { return nil }
        switch service {
        case .youtubeMusic:
            let id = host == "youtu.be" ? url.lastPathComponent
                : URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?.first { $0.name == "v" }?.value
            return id.flatMap { $0.isEmpty || $0 == "/" ? nil : $0 }
        case .spotify:
            let parts = url.pathComponents
            guard let at = parts.firstIndex(of: "track"), at + 1 < parts.count else { return nil }
            return parts[at + 1]
        case .soundcloud, .local: return nil
        }
    }

    /// The artists, split at commas and ampersands.
    public var artists: [ArtistRef] {
        var parts = [artist]
        for separator in [", ", " & ", "; "] { parts = parts.flatMap { $0.components(separatedBy: separator) } }
        return parts.map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }.map { ArtistRef(name: $0) }
    }
}

/// Playlists as files: M3U8 (UTF-8 M3U with `#EXTINF` lines and each song's web link) and CSV (title, artist, album,
/// duration, service, link; RFC 4180 quoting). Export writes both from any playlist; import reads them back, and also
/// reads the CSV other tools write (Exportify's "Track Name", "Artist Name(s)", "Duration (ms)") and M3U files of local
/// players (an `#EXTINF` "Artist - Title", or a file name).
public enum PlaylistFiles {
    public static let csvColumns = ["Title", "Artist", "Album", "Duration", "Service", "Link"]
    /// A playlist file is text; more than this isn't one.
    public static let maxBytes = 16 * 1024 * 1024

    /// Whether `file` is the copy iOS makes of a file that another app hands over: it lies in the app's own
    /// `Documents/Inbox` and nobody else knows it. A folder of the listener's that is called Inbox isn't that.
    public static func isHandedCopy(_ file: URL, documents: URL) -> Bool {
        func path(_ url: URL) -> String { url.standardizedFileURL.resolvingSymlinksInPath().path }
        return file.isFileURL && path(file.deletingLastPathComponent()) == path(documents.appendingPathComponent("Inbox", isDirectory: true))
    }

    // MARK: Writing

    public static func writeM3U8(name: String, entries: [PlaylistFileEntry]) -> String {
        var out = "#EXTM3U\n"
        if !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { out += "#PLAYLIST:\(oneLine(name))\n" }
        for e in entries {
            let seconds = e.duration.flatMap { $0 > 0 && $0.isFinite ? String(Int($0.rounded(.toNearestOrEven))) : nil } ?? "-1"
            let name = e.artist.isEmpty ? oneLine(e.title) : "\(oneLine(e.artist)) - \(oneLine(e.title))"
            out += "#EXTINF:\(seconds),\(name)\n"
            if !e.album.isEmpty { out += "#EXTALB:\(oneLine(e.album))\n" }
            // A line without a link would read as the next song's: name the song instead (players skip it).
            out += (e.link.isEmpty ? "# " + name : oneLine(e.link)) + "\n"
        }
        return out
    }

    /// The file itself starts with a byte order mark (`csvData`), so Excel reads it as UTF-8.
    public static func writeCSV(_ entries: [PlaylistFileEntry]) -> String {
        var out = csvColumns.joined(separator: ",") + "\r\n"
        for e in entries {
            let duration = e.duration.flatMap { $0 > 0 && $0.isFinite ? formatDuration($0) : nil } ?? ""
            out += [e.title, e.artist, e.album, duration, e.service, e.link].map(quote).joined(separator: ",") + "\r\n"
        }
        return out
    }

    public static func csvData(_ entries: [PlaylistFileEntry]) -> Data { Data([0xEF, 0xBB, 0xBF]) + Data(writeCSV(entries).utf8) }

    /// "3:07", "1:02:03".
    public static func formatDuration(_ seconds: TimeInterval) -> String {
        let total = Int(seconds.rounded(.toNearestOrEven))
        func two(_ n: Int) -> String { n < 10 ? "0\(n)" : "\(n)" }
        return total >= 3600 ? "\(total / 3600):\(two(total / 60 % 60)):\(two(total % 60))" : "\(total / 60):\(two(total % 60))"
    }

    /// No song lasts weeks: a number like that isn't a length, and too large for what shows it.
    private static func length(_ seconds: Double) -> TimeInterval? { seconds > 0 && seconds <= 1_000_000 ? seconds : nil }

    /// "3:07", "1:02:03", "187" (seconds) or "187000" with `milliseconds`.
    public static func parseDuration(_ text: String, milliseconds: Bool = false) -> TimeInterval? {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }
        if text.contains(":") {
            var total = 0.0
            for part in text.split(separator: ":", omittingEmptySubsequences: false) {
                guard let value = Double(part.trimmingCharacters(in: .whitespaces)), value >= 0, value.isFinite else { return nil }
                total = total * 60 + value
            }
            return length(total)
        }
        return Double(text).flatMap { length(milliseconds ? $0 / 1000 : $0) }
    }

    private static func quote(_ field: String) -> String {
        guard field.unicodeScalars.contains(where: { ",\"\r\n".unicodeScalars.contains($0) }) || field.hasPrefix(" ") || field.hasSuffix(" ") else { return field }
        return "\"" + field.replacingOccurrences(of: "\"", with: "\"\"") + "\""
    }

    private static func oneLine(_ text: String) -> String {
        String(String.UnicodeScalarView(text.unicodeScalars.map { $0 == "\r" || $0 == "\n" ? " " : $0 })).trimmingCharacters(in: .whitespaces)
    }

    // MARK: Reading

    /// A text file's text: UTF-8 (with or without its mark), UTF-16 with a mark, else as an old Windows file.
    public static func text(of data: Data) -> String {
        let start = [UInt8](data.prefix(3))
        if start.starts(with: [0xFF, 0xFE]) || start.starts(with: [0xFE, 0xFF]) { return String(data: data, encoding: .utf16) ?? "" }
        if let text = String(data: start == [0xEF, 0xBB, 0xBF] ? data.dropFirst(3) : data, encoding: .utf8) { return text }
        return String(data: data, encoding: .windowsCP1252) ?? String(data: data, encoding: .isoLatin1) ?? ""
    }

    /// Lines without their ends, `\r\n` included (one Character in Swift, so a split at "\n" would miss it).
    static func lines(_ text: String) -> [String] {
        text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n").components(separatedBy: "\n")
    }

    private static func withoutMark(_ text: String) -> String {
        text.unicodeScalars.first == "\u{FEFF}" ? String(text.unicodeScalars.dropFirst()) : text
    }

    private static func hasPrefix(_ line: String, _ prefix: String) -> Bool { line.prefix(prefix.count).uppercased() == prefix }

    /// The playlist's name: an M3U8's `#PLAYLIST:` line, else the file's name without extension, else nil.
    public static func name(in text: String, fileName: String?) -> String? {
        for raw in lines(withoutMark(text)).prefix(50) {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if hasPrefix(line, "#PLAYLIST:") {
                let name = line.dropFirst(10).trimmingCharacters(in: .whitespaces)
                if !name.isEmpty { return name }
            }
        }
        let file = withoutExtension(lastComponent(fileName ?? ""))
        return file.isEmpty ? nil : file
    }

    private static func lastComponent(_ path: String) -> String {
        path.replacingOccurrences(of: "\\", with: "/").components(separatedBy: "/").last ?? ""
    }

    private static func withoutExtension(_ name: String) -> String {
        guard let dot = name.lastIndex(of: ".") else { return name }
        return String(name[..<dot])
    }

    /// Reads a playlist file by its name and content: M3U/M3U8 when it starts with `#EXTM3U` or holds no commas on its
    /// first lines, CSV otherwise.
    public static func read(_ text: String, fileName: String? = nil) -> [PlaylistFileEntry] {
        let text = withoutMark(text)
        let name = lastComponent(fileName ?? "").lowercased()
        let ext = name.lastIndex(of: ".").map { String(name[name.index(after: $0)...]) } ?? ""
        if ["m3u", "m3u8"].contains(ext) || hasPrefix(text.trimmingCharacters(in: .whitespacesAndNewlines), "#EXTM3U") { return readM3U(text) }
        // A .txt is a table only with a heading row; otherwise it is lines as somebody wrote them ("Artist - Title"),
        // read like pasted text (audit 2026-12-20, BUG-27).
        if ext == "txt", !hasCSVHeader(text) { return SongListText.parse(text).songs }
        if ["csv", "tsv", "txt"].contains(ext) { return readCSV(text) }
        return lines(text).prefix(5).contains { $0.contains(",") } ? readCSV(text) : readM3U(text)
    }

    public static func readM3U(_ text: String) -> [PlaylistFileEntry] {
        var list: [PlaylistFileEntry] = []
        var info: String?
        var album = ""
        var duration: TimeInterval?
        for raw in lines(withoutMark(text)) {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line.isEmpty { continue }
            if hasPrefix(line, "#EXTINF:") {
                let body = String(line.dropFirst(8))
                let comma = body.firstIndex(of: ",")
                // "#EXTINF:187 tvg-id=…,Name": the length is the first token.
                let head = (comma.map { String(body[..<$0]) } ?? body).split(separator: " ", maxSplits: 1, omittingEmptySubsequences: false).first.map(String.init) ?? ""
                duration = Double(head).flatMap(length)
                info = comma.map { body[body.index(after: $0)...].trimmingCharacters(in: .whitespaces) }
                continue
            }
            if hasPrefix(line, "#EXTALB:") {
                album = line.dropFirst(8).trimmingCharacters(in: .whitespaces)
                continue
            }
            if line.hasPrefix("#") {
                // "# Artist - Title": a song exported without a link.
                if let name = info, line.count > 2, !hasPrefix(line, "#EXT") {
                    list.append(entry(name, link: "", duration: duration, album: album))
                    (info, album, duration) = (nil, "", nil)
                }
                continue
            }
            list.append(entry(info ?? name(fromLocation: line), link: line, duration: duration, album: album))
            (info, album, duration) = (nil, "", nil)
        }
        return list
    }

    private static func isWebLink(_ text: String) -> Bool {
        let lower = text.prefix(8).lowercased()
        return (lower.hasPrefix("http://") || lower == "https://") && URL(string: text)?.host != nil
    }

    private static func entry(_ name: String, link: String, duration: TimeInterval?, album: String) -> PlaylistFileEntry {
        let (artist, title) = splitName(name)
        return PlaylistFileEntry(title: title, artist: artist, album: album, duration: duration, link: isWebLink(link) ? link : "")
    }

    /// "Artist - Title" → (Artist, Title); a name without " - " is the title.
    public static func splitName(_ name: String) -> (artist: String, title: String) {
        let name = OwnText.trimmed(name)
        for separator in [" - ", " – ", " — "] {
            // (as it is written: a mark behind the space doesn't make it another separator)
            if let at = name.range(of: separator, options: .literal), at.lowerBound > name.startIndex {
                return (OwnText.trimmed(String(name[..<at.lowerBound])), OwnText.trimmed(String(name[at.upperBound...])))
            }
        }
        return ("", name)
    }

    /// A local file's name without folder, extension or a leading track number ("03 Artist - Title.mp3").
    private static func name(fromLocation location: String) -> String {
        if isWebLink(location) { return "" }
        let name = withoutExtension(lastComponent(location))
        let digits = name.prefix { $0.isASCII && $0.isNumber }.count
        let rest = name.dropFirst(digits)
        guard (1...3).contains(digits), let next = rest.first, " .-_".contains(next) else { return name }
        return String(rest.drop { " .-_".contains($0) })
    }

    private static let titleHeads = ["title", "track name", "track", "name", "song", "titel", "tytuł"]

    private static func hasCSVHeader(_ text: String) -> Bool {
        csvRows(text).first?.contains { titleHeads.contains($0.trimmingCharacters(in: .whitespaces).lowercased()) } ?? false
    }

    public static func readCSV(_ text: String) -> [PlaylistFileEntry] {
        let rows = csvRows(withoutMark(text))
        guard let first = rows.first else { return [] }
        let header = first.map { $0.trimmingCharacters(in: .whitespaces).lowercased() }
        func find(_ names: String...) -> Int? { names.lazy.compactMap { header.firstIndex(of: $0) }.first }
        var title = titleHeads.lazy.compactMap { header.firstIndex(of: $0) }.first
        var artist = find("artist", "artist name(s)", "artists", "artist name", "interpret", "wykonawca")
        var album = find("album", "album name")
        let durationMs = find("duration (ms)", "duration_ms")
        var duration = find("duration", "length", "time", "dauer", "czas")
        let service = find("service")
        let link = find("link", "url", "web link", "spotify url", "track url")
        let hasHeader = title != nil
        // No header: title, artist, then whatever follows.
        if !hasHeader { (title, artist, album, duration) = (0, 1, 2, 3) }
        func at(_ row: [String], _ i: Int?) -> String {
            guard let i, row.indices.contains(i) else { return "" }
            return row[i].trimmingCharacters(in: .whitespacesAndNewlines)
        }
        return rows.dropFirst(hasHeader ? 1 : 0).compactMap { row in
            let name = at(row, title)
            guard !name.isEmpty else { return nil }
            return PlaylistFileEntry(title: name,
                                     // Exportify separates several artists with commas inside the field; a semicolon list too.
                                     artist: at(row, artist).replacingOccurrences(of: ";", with: ", "),
                                     album: at(row, album),
                                     duration: durationMs != nil ? parseDuration(at(row, durationMs), milliseconds: true) : parseDuration(at(row, duration)),
                                     service: at(row, service), link: at(row, link))
        }
    }

    /// RFC 4180 rows: quoted fields may hold commas, quotes ("") and line breaks. A semicolon or tab file (as Excel
    /// writes in some locales) is read with that separator.
    static func csvRows(_ text: String) -> [[String]] {
        let text = Array(text.unicodeScalars)
        let firstLine = text.prefix { $0 != "\n" }
        let commas = firstLine.count { $0 == "," }
        let separator: Unicode.Scalar = firstLine.contains("\t") && commas == 0 ? "\t" : firstLine.count { $0 == ";" } > commas ? ";" : ","
        var rows: [[String]] = []
        var row: [String] = []
        var field = String.UnicodeScalarView()
        var quoted = false
        var any = false
        func endRow() {
            if any || !field.isEmpty {
                row.append(String(field))
                rows.append(row)
            }
            row = []
            field = .init()
            any = false
        }
        var i = 0
        while i < text.count {
            let c = text[i]
            i += 1
            if quoted {
                if c != "\"" {
                    field.append(c)
                } else if i < text.count, text[i] == "\"" {
                    field.append("\"")
                    i += 1
                } else {
                    quoted = false
                }
            } else if c == "\"", field.isEmpty {
                quoted = true
                any = true
            } else if c == separator {
                row.append(String(field))
                field = .init()
                any = true
            } else if c == "\n" || c == "\r" {
                if c == "\r", i < text.count, text[i] == "\n" { i += 1 }
                endRow()
            } else {
                field.append(c)
                any = true
            }
        }
        endRow()
        return rows
    }

    /// A file name for `title`: characters Windows or the Files app refuse become spaces.
    public static func safeFileName(_ title: String) -> String {
        let mapped = String(String.UnicodeScalarView(title.unicodeScalars.map { c in
            c.properties.generalCategory == .control || "<>:\"/\\|?*".unicodeScalars.contains(c) ? " " : c
        }))
        var name = mapped.trimmingCharacters(in: .whitespaces)
        while name.hasSuffix(".") { name.removeLast() }
        name = name.split(separator: " ", omittingEmptySubsequences: true).joined(separator: " ")
        return name.isEmpty ? "Playlist" : name.count > 120 ? String(name.prefix(120)).trimmingCharacters(in: .whitespaces) : name
    }
}
