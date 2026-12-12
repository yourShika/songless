import Foundation

/// Other Versions: what else there is of a song (remixes, live, acoustic, sped up and slowed, instrumental, covers), told
/// apart by the version words in the titles (`SongMatching`). Windows: SongVersions.cs, with the same cases in
/// `Fixtures/song-versions.json`.
public enum SongVersions {
    /// In the order of the page.
    public enum Group: String, CaseIterable, Sendable, Hashable, Codable {
        /// The plain song, when the one asked about is a version itself.
        case original
        case remix, live, acoustic, speed, instrumental, cover
        /// Demos, extended mixes and radio edits.
        case other

        /// What a search for more of it adds to the song's name (none for the plain song).
        public var searchWord: String {
            switch self {
            case .original: ""
            case .remix: "remix"
            case .live: "live"
            case .acoustic: "acoustic"
            case .speed: "sped up"
            case .instrumental: "instrumental"
            case .cover: "cover"
            case .other: "extended"
            }
        }
    }

    public struct Section: Hashable, Sendable {
        public var group: Group
        public var tracks: [Track]
    }

    /// The name alone with the main artist; with the group's word for a search for more of that group.
    public static func query(for song: Track, more group: Group? = nil) -> String {
        [SongMatching.secondQuery(for: song, nothingFound: false), group?.searchWord ?? ""].filter { !$0.isEmpty }.joined(separator: " ")
    }

    static func group(_ versions: Set<SongMatching.Version>) -> Group {
        // A sped up remix is a remix, a live cover a cover: the first of these decides.
        if versions.contains(.cover) { return .cover }
        if versions.contains(.remix) { return .remix }
        if versions.contains(.spedUp) || versions.contains(.slowed) { return .speed }
        if versions.contains(.instrumental) { return .instrumental }
        if versions.contains(.live) { return .live }
        if versions.contains(.acoustic) { return .acoustic }
        return versions.isEmpty ? .original : .other
    }

    /// Letters and digits of the whole title, to tell two remixes apart and find the same one twice.
    private static func words(_ track: Track, _ song: Track) -> String {
        let name = SongMatching.ownName(track.title, artists: track.artists + song.artists)
        return SongMatching.words(name.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased()).joined(separator: " ")
    }

    /// One of the song's artists is named in the title ("Hallelujah (Leonard Cohen Cover)") or uploaded it ("AdeleVEVO").
    private static func isBy(_ track: Track, _ song: Track) -> Bool {
        func plain(_ text: String) -> String {
            SongMatching.words(text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased()).joined(separator: " ")
        }
        let names = song.artists.map { plain($0.name) }.filter { !$0.isEmpty }
        let line = " " + plain((track.artists.map(\.name) + [track.title]).joined(separator: " ")) + " "
        let uploaders = track.artists.map { plain($0.name).replacingOccurrences(of: " ", with: "") }
        return names.isEmpty || names.contains { name in
            let glued = name.replacingOccurrences(of: " ", with: "")
            return line.contains(" \(name) ") || (glued.count >= 3 && uploaders.contains { $0.hasPrefix(glued) })
        }
    }

    private static func isSameLength(_ a: Track, _ b: Track) -> Bool {
        guard let x = a.duration, let y = b.duration else { return true }
        return abs(x - y) <= 3
    }

    /// The services' results in groups. Only the same song: its name is the same, and its main artist is named in the
    /// title or is the uploader. The recording asked about isn't among them, and one found twice is there once (the
    /// earlier service's). `results`: each service's hits, the one preferred first.
    public static func sections(_ results: [[Track]], for song: Track, limit: Int = 12) -> [Section] {
        let own = SongMatching.parts(SongMatching.ownName(song.title, artists: song.artists))
        guard !own.base.isEmpty else { return [] }
        let ownGroup = group(own.versions), ownWords = words(song, song)
        let squashed = own.base.replacingOccurrences(of: " ", with: "")
        var found: [Group: [(track: Track, words: String)]] = [:]
        var seen: Set<String> = [song.id]
        if let original = song.extra["substituteFor"] { seen.insert(original) }
        // The services' first hits first, then their second ones.
        for place in 0..<(results.map(\.count).max() ?? 0) {
            for hits in results where place < hits.count {
                let track = hits[place]
                guard track.isPlayable, seen.insert(track.id).inserted else { continue }
                let parts = SongMatching.parts(SongMatching.ownName(track.title, artists: track.artists + song.artists))
                guard parts.base.replacingOccurrences(of: " ", with: "") == squashed,
                      isBy(track, song) else { continue }
                let group = group(parts.versions), words = words(track, song)
                // The same recording, or the plain song beside the plain song ("2011 Remaster").
                if group == ownGroup, group == .original || (words == ownWords && isSameLength(track, song)) { continue }
                if found[group, default: []].contains(where: { $0.words == words && isSameLength($0.track, track) }) { continue }
                guard found[group, default: []].count < limit else { continue }
                found[group, default: []].append((track, words))
            }
        }
        return Group.allCases.compactMap { group in found[group].map { Section(group: group, tracks: $0.map(\.track)) } }
    }
}
