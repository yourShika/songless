import Foundation

/// The albums among the listener's files (docs/own-files.md, "Names from the file").
/// Port: windows/src/OpenMusic.Core/Library/Own/OwnShelves.cs; both run Fixtures/own-albums.json.
public enum OwnShelves {
    /// One belongs together by its name and album artist; without one by its name and folder, so that a compilation is one album and
    /// the "Greatest Hits" of two bands are two. All by one artist: the same album as in another folder.
    /// - Returns: for each song the album's key, nil without an album. A key tells a folder: it stays in the app.
    public static func albums(_ songs: [OwnSong]) -> [String?] {
        var folds: [String: String] = [:]
        func fold(_ name: String) -> String {
            if let known = folds[name] { return known }
            let folded = Self.fold(name)
            folds[name] = folded
            return folded
        }
        /// Of each group the song's first artist, nil when there are several; none for those with an album artist.
        var artists: [String: String?] = [:]
        let groups = songs.map { song -> String? in
            guard let album = song.album, album.contains(where: { !$0.isWhitespace }) else { return nil }
            if let artist = song.albumArtist, !artist.isEmpty { return "\(fold(album))\nby \(fold(artist))" }
            let key = "\(fold(album))\nin \(folder(of: song))", first = fold(song.shownArtists.first ?? "")
            if let known = artists[key] { if known != first { artists[key] = .some(nil) } } else { artists[key] = .some(first) }
            return key
        }
        return groups.map { key in
            guard let key, let artist = artists[key] ?? nil, !artist.isEmpty else { return key }
            return "\(key.prefix { $0 != "\n" })\nby \(artist)"
        }
    }

    /// The key of one song's album among `all`, the same `albums` gives it there: only those of its name are looked at.
    public static func album(of song: OwnSong, in all: [OwnSong]) -> String? {
        guard let name = song.album.map(fold) else { return nil }
        // (Told by their spelling first: folding ten thousand names takes a while.)
        var same: [String: Bool] = [:]
        let named = all.filter { other in
            guard let title = other.album else { return false }
            if let known = same[title] { return known }
            let isSame = fold(title) == name
            same[title] = isSame
            return isSame
        }
        return named.firstIndex { $0.id == song.id }.flatMap { albums(named)[$0] }
    }

    private static func fold(_ name: String) -> String { SongMatching.Upload.fold(name.trimmingCharacters(in: .whitespacesAndNewlines)) }

    /// Where the song's first file is; the discs of one album are in it, not beside it. A single file on a PC is a folder of its own,
    /// but songs added one by one may still be one album.
    private static func folder(of song: OwnSong) -> String {
        guard let place = song.places.first, !place.path.isEmpty else { return "" }
        var folder = place.path.split(separator: "/", omittingEmptySubsequences: false).dropLast()
        if let last = folder.last, OwnNames.isDisc(String(last)) { folder.removeLast() }
        return "\(place.root)/\(folder.joined(separator: "/"))"
    }
}
