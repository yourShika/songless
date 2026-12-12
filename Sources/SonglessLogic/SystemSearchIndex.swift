import Foundation

/// What the iPhone's own search finds of Songless: the Songless playlists, the downloaded albums and the artists played
/// most. Which entries there should be, and what changed since the last time; CoreSpotlight does the rest.
public enum SystemSearchIndex {
    /// The page an entry opens. Its text form is the entry's identifier in the index.
    public enum Page: Hashable, Sendable {
        case mix(UUID)
        case album(provider: ProviderID, id: String)
        case artist(provider: ProviderID, id: String)

        public var identifier: String {
            switch self {
            case .mix(let id): "mix|" + id.uuidString
            case .album(let provider, let id): "album|\(provider.rawValue)|\(id)"
            case .artist(let provider, let id): "artist|\(provider.rawValue)|\(id)"
            }
        }

        public init?(identifier: String) {
            let parts = identifier.split(separator: "|", maxSplits: 2).map(String.init)
            switch parts.first {
            case "mix":
                guard parts.count == 2, let id = UUID(uuidString: parts[1]) else { return nil }
                self = .mix(id)
            case "album", "artist":
                guard parts.count == 3, let provider = ProviderID(rawValue: parts[1]) else { return nil }
                self = parts[0] == "album" ? .album(provider: provider, id: parts[2]) : .artist(provider: provider, id: parts[2])
            default: return nil
            }
        }
    }

    public struct Entry: Hashable, Sendable {
        public let page: Page
        public let title: String
        /// The album's artist.
        public let artist: String
        public let songs: Int
        public let artwork: Artwork?
        /// The cover the listener picked for a playlist (its hash, for `stamp`).
        public let coverHash: String?
        /// Names of artists in a playlist, so it is found by them too.
        public let keywords: [String]

        /// Changes when anything shown in the search changes.
        public var stamp: String {
            [title, artist, String(songs), coverHash ?? artwork?.url(minPixels: 180)?.absoluteString ?? "", keywords.joined(separator: ",")].joined(separator: "|")
        }
    }

    /// `allowed`: the services whose music may be there (signed in, or usable without an account).
    public static func entries(mixes: [Mix], downloads: [Track], plays: [PlayRecord], now: Date = Date(),
                               artists: Int = 30, allowed: (ProviderID) -> Bool) -> [Entry] {
        var entries = mixes.map { mix in
            var counts: [String: Int] = [:]
            for track in mix.tracks { if let name = track.artists.first?.name, !name.isEmpty { counts[name, default: 0] += 1 } }
            let top = counts.sorted { ($0.value, $1.key) > ($1.value, $0.key) }.prefix(5).map(\.key)
            return Entry(page: .mix(mix.id), title: mix.title, artist: "", songs: mix.tracks.count, artwork: mix.tracks.first?.artwork,
                         coverHash: mix.cover.flatMap { $0.isEmpty ? nil : MixSnapshot.hash($0) }, keywords: top)
        }
        // Two songs and more of an album, in the order of the downloads.
        var albums: [(page: Page, songs: [Track])] = []
        var positions: [Page: Int] = [:]
        for track in downloads where allowed(track.provider) {
            guard let album = track.album, let id = album.id, !id.isEmpty, !album.title.isEmpty else { continue }
            let page = Page.album(provider: track.provider, id: id)
            if let at = positions[page] { albums[at].songs.append(track) } else {
                positions[page] = albums.count
                albums.append((page, [track]))
            }
        }
        entries += albums.filter { $0.songs.count > 1 }.map { page, songs in
            Entry(page: page, title: songs[0].album?.title ?? "", artist: mainArtist(of: songs), songs: songs.count, artwork: songs[0].artwork,
                  coverHash: nil, keywords: [])
        }
        var seen: Set<Page> = []
        for artist in MostPlayed(plays, now: now, artists: artists, songs: 0).artists where allowed(artist.provider) {
            guard let id = artist.artistID, !id.isEmpty else { continue }
            let page = Page.artist(provider: artist.provider, id: id)
            if seen.insert(page).inserted {
                entries.append(Entry(page: page, title: artist.name, artist: "", songs: 0, artwork: artist.artwork, coverHash: nil, keywords: []))
            }
        }
        return entries
    }

    private static func mainArtist(of songs: [Track]) -> String {
        var counts: [String: Int] = [:]
        for song in songs { if let name = song.artists.first?.name { counts[name, default: 0] += 1 } }
        return counts.max { ($0.value, $1.key) < ($1.value, $0.key) }?.key ?? ""
    }

    /// What to write and what to take out. `indexed` is what is in the index now: identifier → stamp.
    public static func changes(from indexed: [String: String], to entries: [Entry]) -> (update: [Entry], remove: [String]) {
        let wanted = Set(entries.map(\.page.identifier))
        return (entries.filter { indexed[$0.page.identifier] != $0.stamp }, indexed.keys.filter { !wanted.contains($0) }.sorted())
    }
}
