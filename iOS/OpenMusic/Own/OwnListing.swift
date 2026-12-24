import Foundation
import OpenMusicCore

/// What a page of Your Files shows.
nonisolated enum OwnList: Hashable, Sendable {
    case all
    case album(String, title: String)
    case artist(String)
    /// Looked for, and Songless isn't sure.
    case toCheck
    /// The file names no artist.
    case noArtist
    case hidden
    case refused
}

nonisolated enum OwnSort: String, CaseIterable, Sendable { case added, title, artist, album }

/// A page's songs, albums and artists, put together away from the main actor: there can be ten thousand songs.
nonisolated struct OwnListing: Sendable {
    struct Album: Identifiable, Sendable {
        let id: String
        var title: String
        var artist: String
        var count = 0
        var first: Track
        var added: Int64
    }

    struct Artist: Identifiable, Sendable {
        let id: String
        var name: String
        var count = 0
    }

    var tracks: [Track] = []
    var albums: [Album] = []
    var artists: [Artist] = []
    var toCheck = 0
    var noArtist = 0
    /// Songs in Your Files, whatever the page shows of them.
    var count = 0
    var toFetch = 0

    /// As the core groups them (`OwnMatching.albumKey`): the name, and the album's artist, else the song's first.
    static func albumKey(_ song: OwnSong) -> String? {
        guard let album = song.album, !album.isEmpty else { return nil }
        return fold("\(album)\n\(song.albumArtist ?? song.artists.first ?? "")")
    }

    static func fold(_ text: String) -> String { text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).lowercased() }

    private static func isUnsure(_ song: OwnSong) -> Bool { song.link == nil && !song.maybe.isEmpty }

    @concurrent static func make(_ library: OwnLibrary, _ list: OwnList, sort: OwnSort, search: String, now: Int64) async -> OwnListing {
        var out = OwnListing()
        let shown = library.shown
        out.count = shown.count
        var songs: [OwnSong]
        if list == .all, !search.isEmpty { songs = library.search(search) } else {
            let artist = if case .artist(let name) = list { fold(name) } else { "" }
            songs = shown.filter { song in
                switch list {
                case .all: true
                case .album(let key, _): albumKey(song) == key
                case .artist: song.shownArtists.contains { fold($0) == artist }
                case .toCheck: isUnsure(song)
                case .noArtist: song.shownArtists.isEmpty
                case .hidden, .refused: false
                }
            }
        }
        if list == .all {
            for song in shown {
                if isUnsure(song) { out.toCheck += 1 }
                if song.shownArtists.isEmpty { out.noArtist += 1 }
            }
            let here = shown.filter(\.isHere)
            out.toFetch = OwnMatching.forCovers(here, now: now).count + OwnMatching.forLyrics(here, now: now).count
            out.group(songs)
        } else if case .artist = list {
            out.group(songs)
        }
        // A search is in its own order: what the titles say first.
        if list != .all || search.isEmpty { songs = Self.sorted(songs, isAlbum: { if case .album = list { true } else { false } }(), sort) }
        out.tracks = songs.map(\.track)
        return out
    }

    private mutating func group(_ songs: [OwnSong]) {
        var albumAt: [String: Int] = [:], artistAt: [String: Int] = [:]
        for song in songs {
            if let key = Self.albumKey(song), let title = song.album {
                if let at = albumAt[key] {
                    albums[at].count += 1
                    albums[at].added = max(albums[at].added, song.added)
                } else {
                    albumAt[key] = albums.count
                    albums.append(Album(id: key, title: title, artist: song.albumArtist ?? song.shownArtists.first ?? "", count: 1, first: song.track, added: song.added))
                }
            }
            for name in Set(song.shownArtists) where !name.isEmpty {
                let key = Self.fold(name)
                if let at = artistAt[key] { artists[at].count += 1 } else {
                    artistAt[key] = artists.count
                    artists.append(Artist(id: key, name: name, count: 1))
                }
            }
        }
        albums = Self.ordered(albums, by: \.title)
        artists = Self.ordered(artists, by: \.name)
    }

    /// By name as people sort it. The key is made once for each: a comparison of ten thousand names by locale takes seconds.
    private static func ordered<T>(_ items: [T], by name: (T) -> String) -> [T] {
        items.map { (fold(name($0)), $0) }.sorted { $0.0 < $1.0 }.map(\.1)
    }

    private static func sorted(_ songs: [OwnSong], isAlbum: Bool, _ sort: OwnSort) -> [OwnSong] {
        func inAlbum(_ a: OwnSong, _ b: OwnSong) -> Bool { (a.disc ?? 1, a.number ?? .max, a.shownTitle) < (b.disc ?? 1, b.number ?? .max, b.shownTitle) }
        if isAlbum { return songs.sorted(by: inAlbum) }
        switch sort {
        case .added:
            // Those that came together stay in the order they came in.
            return songs.enumerated().sorted { ($1.element.added, $0.offset) < ($0.element.added, $1.offset) }.map(\.element)
        case .title:
            return ordered(songs, by: \.shownTitle)
        case .artist:
            return songs.map { (fold($0.shownArtists.first ?? "\u{10FFFF}"), fold($0.shownTitle), $0) }.sorted { ($0.0, $0.1) < ($1.0, $1.1) }.map(\.2)
        case .album:
            return songs.map { (fold($0.album ?? "\u{10FFFF}"), $0) }.sorted { $0.0 == $1.0 ? inAlbum($0.1, $1.1) : $0.0 < $1.0 }.map(\.1)
        }
    }
}
