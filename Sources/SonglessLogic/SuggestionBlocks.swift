import Foundation

/// What the listener doesn't want suggested any more ("Don't Suggest Again"): songs and artists. It only concerns what
/// Songless picks by itself (Autoplay, radio, Shuffle & Discover, Your Mix, Finds, New Releases); the listener's own
/// playlists and a song they choose themselves play as ever.
/// Port: windows/src/OpenMusic.Core/Suggestions/SuggestionBlocks.cs, the same rules.
public struct SuggestionBlocks: Sendable, Equatable {
    static let songPrefix = "song:"
    static let artistPrefix = "artist:"

    private var songs: Set<String> = []
    /// The same songs by title and artist, so another service's copy isn't suggested either.
    private var keys: Set<String> = []
    private var artists: Set<String> = []

    public init() {}

    /// - Parameter records: the ids of the collection `block`, each with its song where the record carries one.
    public init(_ records: some Sequence<(id: String, track: Track?)>) {
        for (id, track) in records {
            if id.hasPrefix(Self.songPrefix) {
                songs.insert(String(id.dropFirst(Self.songPrefix.count)))
                if let track, let key = Self.key(track) { keys.insert(key) }
            } else if id.hasPrefix(Self.artistPrefix) {
                artists.insert(String(id.dropFirst(Self.artistPrefix.count)))
            }
        }
    }

    public var isEmpty: Bool { songs.isEmpty && artists.isEmpty }

    /// The record id of a blocked song.
    public static func id(song: Track) -> String { songPrefix + song.settingsID }

    /// The record id of a blocked artist: the name is what the services share. Nil for a name without anything in it.
    public static func id(artist name: String) -> String? {
        artistKey(name).map { artistPrefix + $0 }
    }

    /// Whether this is never to be suggested: the song itself (on any service), or a song of a blocked artist, also one
    /// they only take part in.
    public func blocks(_ track: Track) -> Bool {
        guard !isEmpty else { return false }
        if songs.contains(track.id) || songs.contains(track.settingsID) { return true }
        if !keys.isEmpty, let key = Self.key(track), keys.contains(key) { return true }
        return !artists.isEmpty && track.artists.contains { blocks(artist: $0.name) }
    }

    public func blocks(artist name: String) -> Bool {
        Self.artistKey(name).map(artists.contains) ?? false
    }

    private static func key(_ track: Track) -> String? {
        SongMatching.normalize(track.title).isEmpty ? nil : ShuffleDiscovery.key(track)
    }

    /// "!!!" and the like have no letters left after normalizing: they count as written. Short enough for a record's id.
    static func artistKey(_ name: String) -> String? {
        let normal = SongMatching.savedName(name)
        let key = normal.isEmpty ? name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() : normal
        return key.isEmpty ? nil : String(key.prefix(60))
    }
}
