import Foundation

/// A playlist kept by Songless itself (Library's playlists, the iPhone's `MixStore`, Windows' `MixStore`). Unlike a
/// YouTube Music or Spotify playlist it can hold songs from every service side by side; each song still plays through
/// its own service. Saved as JSON with ISO 8601 dates (`Mix.encoder`, `Mix.decoder`).
public struct Mix: Identifiable, Hashable, Codable, Sendable {
    public var id: UUID
    public var title: String
    public var tracks: [Track]
    public var created: Date
    public var updated: Date
    /// The listener's own words about it, under the title.
    public var about: String?
    /// A cover the listener picked: a square JPEG of at most 600 px (shared with the other devices).
    public var cover: Data?
    /// Pinned to the top of Library, in the order pinned. Nil: not pinned.
    public var pinned: Date?

    public init(id: UUID = UUID(), title: String, tracks: [Track] = [], created: Date = Date()) {
        self.id = id
        self.title = title
        self.tracks = tracks
        self.created = created
        self.updated = created
    }

    /// How the playlists file is written and read.
    public static var encoder: JSONEncoder {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        return encoder
    }

    public static var decoder: JSONDecoder {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return decoder
    }

    /// Pinned first (in the order pinned), then the newest change first: Library's order.
    /// - Parameter fillsItself: such a playlist (smart, linked) goes by when it was made: it would come to the top with
    ///   every look.
    public static func libraryOrder(_ mixes: [Mix], fillsItself: (UUID) -> Bool = { _ in false }) -> [Mix] {
        let itself = Set(mixes.map(\.id).filter(fillsItself))
        func date(_ mix: Mix) -> Date { itself.contains(mix.id) ? mix.created : mix.updated }
        return listed(mixes, date)
    }

    private static func listed(_ mixes: [Mix], _ date: (Mix) -> Date) -> [Mix] {
        mixes.sorted { a, b in
            switch (a.pinned, b.pinned) {
            case let (x?, y?): x < y
            case (.some, nil): true
            case (nil, .some): false
            case (nil, nil): date(a) > date(b)
            }
        }
    }

    /// Each song once, in its first place.
    public static func unique(_ tracks: [Track]) -> [Track] {
        var seen = Set<String>()
        return tracks.filter { seen.insert($0.id).inserted }
    }

    /// What may go into a playlist: each song once, and none that is only a name still to be looked up.
    public static func songs(_ tracks: [Track]) -> [Track] { unique(tracks.filter { !$0.isNameOnly }) }

    /// `tracks` with the songs at `source` moved to before `destination` (List's onMove).
    public static func moving(_ tracks: [Track], from source: IndexSet, to destination: Int) -> [Track] {
        var tracks = tracks
        let moving = source.sorted().filter { tracks.indices.contains($0) }.map { tracks[$0] }
        let before = source.filter { $0 < destination && $0 < tracks.count }.count
        for offset in source.sorted(by: >) where tracks.indices.contains(offset) { tracks.remove(at: offset) }
        tracks.insert(contentsOf: moving, at: max(0, min(tracks.count, destination - before)))
        return tracks
    }

    /// Where `songs` are in the playlist as it is now; the ones that are gone are left out.
    public func places(of songs: [Track]) -> [(offset: Int, track: Track)] {
        let ids = Set(songs.map(\.id))
        return tracks.enumerated().filter { ids.contains($0.element.id) }.map { (offset: $0.offset, track: $0.element) }
    }

    /// `tracks` with removed songs back at the offsets they had (Undo). One that is there again stays where it is.
    public static func puttingBack(_ removed: [(offset: Int, track: Track)], into tracks: [Track]) -> [Track] {
        var tracks = tracks
        for (offset, track) in removed.sorted(by: { $0.offset < $1.offset }) where !tracks.contains(where: { $0.id == track.id }) {
            tracks.insert(track, at: max(0, min(tracks.count, offset)))
        }
        return tracks
    }

    // MARK: Between devices

    /// Whether another device's version replaces `local` (nil: not here): only when it is newer than the version here
    /// and than the playlist's removal here (`removedAt`).
    public static func takes(_ remote: Mix, over local: Mix?, removedAt: Date?) -> Bool {
        if let removedAt, removedAt >= remote.updated { return false }
        guard let local else { return true }
        return remote.updated > local.updated
    }

    /// Whether another device's removal at `date` removes `local`: not when it was changed here after that.
    public static func removal(at date: Date, removes local: Mix) -> Bool { local.updated <= date }
}
