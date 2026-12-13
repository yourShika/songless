import Foundation

/// A song's, an album's or a playlist's links on the services, and the songless:// link that plays it. Windows:
/// ShareLinks.cs, with the same cases in `Fixtures/share-links.json`.
public enum ShareLinks {
    /// One service's link. Not sure: the matching found something like it, maybe another recording.
    public struct Link: Hashable, Sendable {
        public var service: ProviderID
        public var url: URL
        public var isSure: Bool

        public init(service: ProviderID, url: URL, isSure: Bool = true) {
            self.service = service
            self.url = url
            self.isSure = isSure
        }
    }

    // MARK: The songless:// link

    /// songless://open?url=<page>&play=1&q=<words>: plays what the page is about. Where its service can't be used (no
    /// account there), the best match for the words plays.
    public static func songless(for page: URL, words: String = "") -> String {
        "songless://open?url=\(encoded(page.absoluteString))&play=1" + (words.isEmpty ? "" : "&q=\(encoded(words))")
    }

    /// What such a link plays, or nil when it is something else (a link without play=1 opens as ever).
    public static func play(in link: URL) -> (page: String, words: String)? {
        guard let scheme = link.scheme?.lowercased(), scheme == "songless" || scheme == "openmusic", link.host()?.lowercased() == "open" else { return nil }
        let items = URLComponents(url: link, resolvingAgainstBaseURL: false)?.queryItems ?? []
        func value(_ name: String) -> String { items.first { $0.name == name }?.value ?? "" }
        guard value("play") == "1", !value("url").isEmpty else { return nil }
        return (value("url"), value("q").trimmingCharacters(in: .whitespacesAndNewlines))
    }

    /// Everything but letters, digits and -._~ is written out, so every messenger keeps the link whole.
    static func encoded(_ text: String) -> String {
        text.utf8.map { byte in
            switch byte {
            case UInt8(ascii: "a")...UInt8(ascii: "z"), UInt8(ascii: "A")...UInt8(ascii: "Z"), UInt8(ascii: "0")...UInt8(ascii: "9"),
                 UInt8(ascii: "-"), UInt8(ascii: "."), UInt8(ascii: "_"), UInt8(ascii: "~"):
                String(UnicodeScalar(byte))
            default:
                "%" + (byte < 16 ? "0" : "") + String(byte, radix: 16, uppercase: true)
            }
        }.joined()
    }

    // MARK: All links as text

    /// "Title – Artist", then a line for each service and the songless:// link. `unsure` stands behind a service whose
    /// link may be another recording.
    public static func text(title: String, links: [Link], songless: String?, unsure: String) -> String {
        var lines = [title]
        for link in links { lines.append("\(link.service.displayName)\(link.isSure ? "" : " (\(unsure))"): \(link.url.absoluteString)") }
        if let songless { lines.append("Songless: \(songless)") }
        return lines.joined(separator: "\n")
    }

    // MARK: The same album elsewhere

    public static func query(for album: Album) -> String {
        ([album.title] + album.artists.prefix(1).map(\.name)).filter { !$0.isEmpty }.joined(separator: " ")
    }

    /// The album among a service's search results: the same name by the same artist. Sure when both have the same number
    /// of songs, or only one such album is there and a count is missing.
    public static func album(_ candidates: [Album], for album: Album, trackCount: Int?) -> (album: Album, isSure: Bool)? {
        let title = SongMatching.normalize(album.title)
        guard !title.isEmpty else { return nil }
        let names = album.artists.map { SongMatching.normalize($0.name).replacingOccurrences(of: " ", with: "") }.filter { !$0.isEmpty }
        let same = candidates.filter { candidate in
            SongMatching.normalize(candidate.title) == title && (names.isEmpty || candidate.artists.contains {
                names.contains(SongMatching.normalize($0.name).replacingOccurrences(of: " ", with: ""))
            })
        }
        guard let first = same.first else { return nil }
        let count = trackCount ?? album.trackCount
        if let count, let exact = same.first(where: { $0.trackCount == count }) { return (exact, true) }
        let unknown = count == nil || first.trackCount == nil
        return (first, unknown && same.count == 1 && !names.isEmpty)
    }
}
