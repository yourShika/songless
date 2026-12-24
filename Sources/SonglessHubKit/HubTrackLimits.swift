import Foundation

/// The hub's limits of a track (hub/PROTOCOL.md sections 6 and 13).
public enum HubTrackLimits {
    public static let maxIdLength = 256
    public static let maxTitleLength = 500
    public static let maxArtists = 20
    public static let maxUrlLength = 2048
    public static let maxExtraEntries = 16
    public static let maxExtraKeyLength = 64
    public static let maxExtraValueLength = 1024
    public static let maxOriginLength = 32

    /// At most `max` UTF-16 code units (what the hub counts), without cutting a character's scalar in two.
    public static func cut(_ text: String, _ max: Int) -> String {
        guard text.utf16.count > max else { return text }
        var scalars = String.UnicodeScalarView()
        var count = 0
        for scalar in text.unicodeScalars {
            let width = scalar.utf16.count
            if count + width > max { break }
            scalars.append(scalar)
            count += width
        }
        return String(scalars)
    }
}

extension HubTrack {
    /// The track cut to the hub's limits, so one long value never has a whole state or queue refused: at most 20
    /// artists, titles and names of 500 characters, no artwork address over 2048, at most 16 extra values (the first by
    /// key) of the allowed sizes, no artist or album id over 256 characters and no origin over 32. The song's own id is
    /// left as it is: a cut id would name another song. The same as the C# `TrackLimits.Fit`; both run
    /// `Tests/SonglessLogicTests/Fixtures/hub-track-limits.json`.
    public func withinLimits() -> HubTrack {
        typealias L = HubTrackLimits
        func id(_ value: String?) -> String? { value.flatMap { $0.utf16.count > L.maxIdLength ? nil : $0 } }
        var track = self
        track.title = L.cut(title, L.maxTitleLength)
        if artists.count > L.maxArtists || artists.contains(where: { $0.name.utf16.count > L.maxTitleLength || ($0.id?.utf16.count ?? 0) > L.maxIdLength }) {
            track.artists = artists.prefix(L.maxArtists).map { HubArtist(name: L.cut($0.name, L.maxTitleLength), id: id($0.id)) }
        }
        if let album, album.title.utf16.count > L.maxTitleLength || (album.id?.utf16.count ?? 0) > L.maxIdLength {
            track.album = HubAlbum(title: L.cut(album.title, L.maxTitleLength), id: id(album.id))
        }
        if let url = artworkUrl, url.utf16.count > L.maxUrlLength { track.artworkUrl = nil }
        if let origin, origin.utf16.count > L.maxOriginLength { track.origin = nil }
        if let extra {
            func fits(_ key: String, _ value: String) -> Bool {
                (1...L.maxExtraKeyLength).contains(key.utf16.count) && value.utf16.count <= L.maxExtraValueLength
            }
            if extra.count > L.maxExtraEntries || extra.contains(where: { !fits($0.key, $0.value) }) {
                let kept = extra.filter { fits($0.key, $0.value) }
                    .sorted { $0.key.utf16.lexicographicallyPrecedes($1.key.utf16) }
                    .prefix(L.maxExtraEntries)
                track.extra = kept.isEmpty ? nil : Dictionary(uniqueKeysWithValues: kept.map { ($0.key, $0.value) })
            }
        }
        return track
    }
}
