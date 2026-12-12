import Foundation

/// "Bohemian Rhapsody von Queen", "das Album Discovery", "songs by Queen", "meine Lieblingssongs": what somebody asked to
/// hear, taken apart, and the candidate that fits it best. For Siri's answer and songless://play?q=.
/// Windows: `MusicRequest.cs`; the cases of both are Tests/SonglessLogicTests/Fixtures/music-requests.json.
public struct MusicRequest: Hashable, Sendable {
    public enum Kind: String, Sendable { case any, song, artist, album, playlist, liked, downloads, anything }

    public var kind: Kind
    /// The name asked for, without "the album" or "songs by".
    public var name: String
    /// Whose it is, from "… von …" or "… by …".
    public var by: String?
    /// The words as they came (spoken: without "play" and the app's name).
    public var words: String

    /// `spoken`: an answer to Siri, which can hold "play …" and "… on Songless"; typed words are taken as they are
    /// ("Play Hard" is a song).
    public init?(_ text: String, spoken: Bool = false) {
        var rest = text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
            .trimmingCharacters(in: CharacterSet(charactersIn: " .,!?\"“”„'"))
        if spoken {
            rest = Self.dropping(prefixes: Self.verbs, from: rest) ?? rest
            rest = Self.dropping(prefixes: Self.places, from: rest) ?? rest
            for ending in Self.endings where rest.lowercased().hasSuffix(" " + ending) {
                rest = String(rest.dropLast(ending.count + 1))
                break
            }
        }
        guard !SongMatching.normalize(rest).isEmpty || rest.contains(where: { $0.isLetter || $0.isNumber }) else { return nil }
        words = rest
        let plain = rest.lowercased()
        if let special = Self.special.first(where: { $0.1.contains(plain) }) {
            kind = special.0
            name = rest
            by = nil
            return
        }
        kind = .any
        name = rest
        for (kind, prefixes) in Self.kinds {
            // "Song 2" is a title, not the song called "2".
            guard let after = Self.dropping(prefixes: prefixes, from: rest), after.filter(\.isLetter).count >= 2 else { continue }
            self.kind = kind
            name = after
            break
        }
        // "Title by Artist": the last one counts ("Stand by Me by Ben E. King").
        let lower = name.lowercased()
        var cut: Range<String.Index>?
        for mark in Self.byMarks {
            guard let found = lower.range(of: mark, options: .backwards), found.lowerBound > lower.startIndex, found.upperBound < lower.endIndex else { continue }
            if cut == nil || found.lowerBound > cut!.lowerBound { cut = found }
        }
        if kind != .artist, lower.count == name.count, let cut {
            let from = lower.distance(from: lower.startIndex, to: cut.lowerBound)
            let to = lower.distance(from: lower.startIndex, to: cut.upperBound)
            by = String(name.dropFirst(to))
            name = String(name.prefix(from))
        }
    }

    /// What to ask the services for.
    public var query: String { by.map { name + " " + $0 } ?? name }

    // MARK: The best match

    public struct Candidate: Hashable, Sendable {
        /// song, artist, album or playlist.
        public var kind: Kind
        public var title: String
        public var artists: String
        /// The service's own first choice.
        public var isTop: Bool
        /// One of the listener's Songless playlists.
        public var isOwn: Bool

        public init(kind: Kind, title: String, artists: String = "", isTop: Bool = false, isOwn: Bool = false) {
            self.kind = kind
            self.title = title
            self.artists = artists
            self.isTop = isTop
            self.isOwn = isOwn
        }
    }

    /// The candidate that fits best, or nil when there is none to play. Own playlists need a fitting name; when nothing
    /// fits by name, the service's own order decides (it knows typing errors and nicknames).
    public func best(of candidates: [Candidate]) -> Int? {
        var best: (index: Int, score: Int)?
        for (index, candidate) in candidates.enumerated() {
            guard let score = score(candidate), score > (best?.score ?? 0) else { continue }
            best = (index, score)
        }
        if let best { return best.index }
        let found = candidates.indices.filter { !candidates[$0].isOwn }
        return found.first { candidates[$0].kind == kind } ?? found.first { candidates[$0].isTop }
            ?? found.first { candidates[$0].kind == .song } ?? found.first
    }

    /// How well a candidate fits; nil when its name has nothing to do with the request.
    func score(_ candidate: Candidate) -> Int? {
        let title = SongMatching.normalize(candidate.title)
        let artists = SongMatching.normalize(candidate.artists)
        let want = SongMatching.normalize(name), whole = SongMatching.normalize(words)
        let whose = by.map(SongMatching.normalize) ?? ""
        guard !want.isEmpty, !title.isEmpty else { return nil }
        var score: Int
        var fitsWhose = true
        if title == whole {
            score = 100
        } else if title == want {
            score = 95
            fitsWhose = whose.isEmpty || contains(artists, whose)
        } else if contains(title, want) {
            score = 60
            fitsWhose = whose.isEmpty || contains(artists, whose)
        } else if !artists.isEmpty, contains(title + " " + artists, whole) || contains(title + " " + artists, want) {
            // "Queen Bohemian Rhapsody", or an artist's song when the artist was asked for.
            score = kind == .artist ? 40 : 55
            fitsWhose = whose.isEmpty || contains(title + " " + artists, whose)
        } else {
            return nil
        }
        if !fitsWhose { score -= 45 }
        if kind != .any {
            if candidate.kind == kind { score += 50 } else if kind != .artist || candidate.kind != .song { score -= 50 }
        }
        switch candidate.kind {
        case .playlist: score += candidate.isOwn ? 8 : 0
        case .artist: score += 6
        case .song: score += 5
        case .album: score += 3
        default: break
        }
        if candidate.isTop { score += 10 }
        return score > 0 ? score : nil
    }

    /// Whether every word of `part` is in `text`.
    private func contains(_ text: String, _ part: String) -> Bool {
        let have = Set(text.split(separator: " "))
        return !part.isEmpty && part.split(separator: " ").allSatisfy(have.contains)
    }

    // MARK: Words (English, German, Polish)

    private static func dropping(prefixes: [String], from text: String) -> String? {
        let lower = text.lowercased()
        guard lower.count == text.count, let prefix = prefixes.first(where: { lower.hasPrefix($0 + " ") }) else { return nil }
        return String(text.dropFirst(prefix.count + 1))
    }

    private static let verbs = ["kannst du mir", "kannst du", "spiel mir", "spiele mir", "spiel", "spiele", "play me", "play", "puść mi", "puść", "zagraj mi", "zagraj",
                                "włącz mi", "włącz", "odtwórz"]
    private static let places = ["auf songless", "in songless", "mit songless", "on songless", "w songless"]
    private static let endings = ["auf songless abspielen", "in songless abspielen", "mit songless abspielen", "auf songless spielen", "in songless spielen",
                                  "auf songless", "in songless", "mit songless", "on songless", "with songless", "using songless", "w songless",
                                  "z songless", "abspielen", "vorspielen"]
    private static let byMarks = [" von ", " by ", " autorstwa ", " zespołu ", " od "]
    private static let kinds: [(Kind, [String])] = [
        (.playlist, ["meine playlist", "die playlist", "my playlist", "the playlist", "moją playlistę", "moja playlista", "playlistę", "playlista", "playlist"]),
        (.album, ["das album", "the album", "album"]),
        (.artist, ["musik von", "lieder von", "songs von", "etwas von", "was von", "den künstler", "die künstlerin", "die band", "music by", "songs by",
                   "something by", "the artist", "the band", "piosenki zespołu", "utwory zespołu", "muzykę zespołu", "coś zespołu", "piosenki", "utwory",
                   "künstler", "artist"]),
        (.song, ["das lied", "den song", "den titel", "the song", "piosenkę", "utwór", "lied", "song"]),
    ]
    private static let special: [(Kind, Set<String>)] = [
        (.liked, ["meine lieblingssongs", "lieblingssongs", "meine lieblingslieder", "lieblingslieder", "meine likes", "liked songs", "my liked songs",
                  "my favorites", "my favourites", "favorites", "favourites", "ulubione", "moje ulubione", "ulubione utwory", "polubione utwory", "polubione"]),
        (.downloads, ["meine downloads", "downloads", "my downloads", "heruntergeladene songs", "downloaded songs", "pobrane", "moje pobrane", "pobrane utwory"]),
        (.anything, ["musik", "etwas", "irgendwas", "irgendetwas", "egal", "egal was", "was du willst", "music", "some music", "something", "anything", "whatever",
                     "muzykę", "muzyka", "coś", "cokolwiek", "obojętnie"]),
    ]
}
