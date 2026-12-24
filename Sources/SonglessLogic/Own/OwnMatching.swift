import Foundation

/// What was found for a file.
public struct OwnAnswer: Sendable, Equatable {
    public enum Kind: String, Sendable {
        case sure, unsure, none
        /// No service could be asked, or not all answered and none was sure.
        case failed
    }

    public var kind: Kind
    /// With `sure`.
    public var song: Track?
    /// With `unsure`: at most five, the best first.
    public var maybe: [Track] = []
    /// Every service that could be asked answered and none was sure: the song rests for a month.
    public var isLooked = false
}

/// Which song of a service one of the listener's files is (docs/own-files.md, "Matching").
/// Port: windows/src/OpenMusic.Core/Library/Own/OwnMatching.cs; both run Fixtures/own-matching.json.
public enum OwnMatching {
    public static let maxMaybe = 5
    /// A song nobody was sure of rests that long (seconds).
    public static let rest: Int64 = 30 * 86_400
    /// The order the services are asked in, Spotify only when signed in. The first sure answer ends it.
    public static let order: [ProviderID] = [.spotify, .youtubeMusic, .soundcloud]

    /// What one service's search results say about a song.
    /// - Parameters:
    ///   - isrc: the file's.
    ///   - isGuessed: the names come from the file's name.
    public static func answer(_ candidates: [Track], _ song: Track, isrc: String? = nil, isGuessed: Bool = false) -> OwnAnswer {
        var best = compare(candidates, song, isrc)
        // A file's name often has ae for ä: both sides are spelled so then.
        if best.kind != .sure, let own = spelled(song) ?? (hasSpelling(song) ? song : nil) {
            let byID = Dictionary(candidates.map { ($0.id, $0) }, uniquingKeysWith: { a, _ in a })
            let other = compare(candidates.map { spelled($0) ?? $0 }, own, isrc)
            if other.kind == .sure || best.kind == .none {
                best = OwnAnswer(kind: other.kind, song: other.song.flatMap { byID[$0.id] }, maybe: other.maybe.compactMap { byID[$0.id] })
            }
        }
        // "Title - Artist" is as likely a name as the other way round: only the listener can tell.
        if best.kind == .none, isGuessed, song.artists.count == 1, isName(song.artists[0].name) {
            var turned = song
            (turned.title, turned.artists) = (song.artists[0].name, [ArtistRef(name: song.title)])
            let other = compare(candidates, turned, nil)
            let maybe = other.song.map { [$0] } ?? other.maybe
            if !maybe.isEmpty { best = OwnAnswer(kind: .unsure, maybe: maybe) }
        }
        return best
    }

    private static let spellings = [("ä", "ae"), ("ö", "oe"), ("ü", "ue"), ("Ä", "Ae"), ("Ö", "Oe"), ("Ü", "Ue"), ("ß", "ss")]

    private static func hasSpelling(_ song: Track) -> Bool {
        ([song.title] + song.artists.map(\.name)).contains { name in ["ae", "oe", "ue"].contains { name.lowercased().contains($0) } }
    }

    /// Title and artists with ae, oe and ue; nil: nothing to change.
    private static func spelled(_ track: Track) -> Track? {
        func plain(_ text: String) -> String {
            spellings.reduce(text.precomposedStringWithCanonicalMapping) { $0.replacingOccurrences(of: $1.0, with: $1.1) }
        }
        var out = track
        out.title = plain(track.title)
        out.artists = track.artists.map { ArtistRef(id: $0.id, name: plain($0.name)) }
        return out.title == track.title && out.artists.map(\.name) == track.artists.map(\.name) ? nil : out
    }

    /// Only the album says that a recording is live ("Live at …", "… Unplugged").
    private static func isLiveAlbum(_ track: Track) -> Bool {
        let words = SongMatching.words(SongMatching.Upload.fold(track.album?.title ?? ""))
        return [words.first ?? "", words.last ?? ""].contains { $0 == "live" || $0 == "unplugged" }
    }

    private static func compare(_ candidates: [Track], _ song: Track, _ isrc: String?) -> OwnAnswer {
        let (ranked, confidence) = SongMatching.rank(candidates, for: song)
        if song.artists.contains(where: { isName($0.name) }) {
            if let code = code(isrc), let same = candidates.first(where: { $0.isPlayable && Self.code($0.extra["isrc"]) == code && isAsLong($0, song) }) {
                return OwnAnswer(kind: .sure, song: same)
            }
            if confidence == .confident, let best = ranked.first?.track, isAsLong(best, song), SongMatching.isSameName(best, song),
               isLiveAlbum(best) == isLiveAlbum(song) || SongMatching.parts(song.title).versions.contains(.live) {
                return OwnAnswer(kind: .sure, song: best)
            }
        }
        let maybe = ranked.filter { $0.score.value >= SongMatching.candidateScore }.prefix(maxMaybe).map(\.track)
        return OwnAnswer(kind: maybe.isEmpty ? .none : .unsure, maybe: maybe)
    }

    /// Asks the services in turn until one is sure. Throws only when it is cancelled.
    /// - Parameters:
    ///   - isGuessed: as `answer`.
    ///   - services: the ones that can be asked now, each with its search. An error or a refusal is no answer.
    public static func ask(_ song: Track, isrc: String?, isGuessed: Bool = false,
                           _ services: [ProviderID: @Sendable (_ query: String) async throws -> [Track]]) async throws -> OwnAnswer {
        let query = SongMatching.query(for: song)
        var maybe: [Track] = [], hasAsked = false, hasFailed = false
        for search in order.compactMap({ services[$0] }) {
            try Task.checkCancellation()
            hasAsked = true
            do {
                let answer = answer(try await search(query), song, isrc: isrc, isGuessed: isGuessed)
                if answer.kind == .sure { return answer }
                maybe += answer.maybe
            } catch {
                try Task.checkCancellation()
                hasFailed = true
            }
        }
        let isLooked = hasAsked && !hasFailed
        guard !maybe.isEmpty else { return OwnAnswer(kind: isLooked ? .none : .failed, isLooked: isLooked) }
        // Sorting keeps the services' order among equals.
        let best = maybe.map { ($0, SongMatching.scoreByName($0, for: song).value) }.enumerated()
            .sorted { ($1.element.1, $0.offset) < ($0.element.1, $1.offset) }.prefix(maxMaybe).map(\.element.0)
        return OwnAnswer(kind: .unsure, maybe: best, isLooked: isLooked)
    }

    private static func isName(_ text: String) -> Bool { text.contains { !$0.isWhitespace } }

    private static func isAsLong(_ candidate: Track, _ song: Track) -> Bool {
        guard let a = candidate.duration, let b = song.duration, a > 0, b > 0 else { return false }
        return abs(a - b) <= SameSongs.sameLength
    }

    private static func code(_ isrc: String?) -> String? {
        let code = (isrc ?? "").filter { $0.isASCII && ($0.isLetter || $0.isNumber) }.uppercased()
        return code.isEmpty ? nil : code
    }

    // MARK: Whom to ask for

    /// A song may be looked for by itself: its file is here, it has an artist and no match, and wasn't looked for in the last
    /// month.
    /// - Parameter now: Unix seconds.
    public static func mayAsk(_ song: OwnSong, now: Int64) -> Bool { song.link == nil && hasNames(song) && !isResting(song.looked, now) }

    private static func hasNames(_ song: OwnSong) -> Bool { song.isHere && song.shownArtists.contains(where: isName) }

    /// A time ahead comes from a wrong clock and doesn't count.
    private static func isResting(_ at: Int64?, _ now: Int64) -> Bool { at.map { $0 <= now && now - $0 < rest } ?? false }

    /// The first song that may be looked for; nil: none.
    /// - Parameter songs: `OwnLibrary.shown`.
    public static func next(_ songs: [OwnSong], now: Int64) -> OwnSong? { songs.first { mayAsk($0, now: now) } }

    /// Get Covers and Lyrics: the songs to look for because of their picture. One an album; none for an album that has a
    /// picture or a match, or one of whose songs was looked for in the last month.
    public static func forCovers(_ songs: [OwnSong], now: Int64) -> [OwnSong] {
        var groups: [[OwnSong]] = [], byAlbum: [String: Int] = [:]
        for song in songs {
            if let key = albumKey(song) {
                if let group = byAlbum[key] {
                    groups[group].append(song)
                    continue
                }
                byAlbum[key] = groups.count
            }
            groups.append([song])
        }
        return groups.compactMap { group in
            group.contains { $0.cover != nil || $0.link?.song != nil || isResting($0.looked, now) } ? nil : group.first { mayAsk($0, now: now) }
        }
    }

    /// Get Covers and Lyrics: the songs LRCLIB is asked for.
    public static func forLyrics(_ songs: [OwnSong], now: Int64) -> [OwnSong] {
        songs.filter { $0.text == nil && hasNames($0) && !isResting($0.textLooked, now) }
    }

    /// The same album: its name, and its artist (else the song's first). Nil without an album.
    public static func albumKey(_ song: OwnSong) -> String? {
        guard let album = song.album, !album.isEmpty else { return nil }
        return "\(album)\n\(song.albumArtist ?? song.artists.first ?? "")".folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased()
    }
}
