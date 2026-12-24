import Foundation

/// The listener's own songs (`ProviderID.local`) in Songless playlists, beside devices with a Songless that doesn't know
/// them: it leaves them out of what it reads and sends the shorter playlist as its own change. So an own song leaves a
/// playlist only when the version that arrives says so (`gone`), and what goes into `gone` is only what the listener did on
/// this device. Kept in `mixes-own.json` beside mixes.json, for this device alone.
///
/// docs/own-files.md, "Playlists and older versions". Port: windows/src/OpenMusic.Core/Library/Own/OwnPlaylists.cs, with the
/// same cases (Fixtures/own-playlists.json, and `ownSongs` in mix-merge.json).
public enum OwnPlaylists {
    public static let fileName = "mixes-own.json"
    /// Removals remembered for one playlist; the oldest go.
    public static let mostRemovals = 500

    /// An own song and the song before it; nil: it stands at the very front.
    public struct Placed: Codable, Hashable, Sendable {
        public var track: Track
        public var after: String?

        public init(track: Track, after: String? = nil) {
            self.track = track
            self.after = after
        }

        private enum CodingKeys: String, CodingKey { case track, after }

        public init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            track = try c.decode(KeptTrack.self, forKey: .track).track
            after = try c.decodeIfPresent(String.self, forKey: .after)
        }
    }

    /// A song of this file: what `Track` always writes may be missing, as in what Windows and Android leave out.
    private struct KeptTrack: Decodable {
        var track: Track
        private enum CodingKeys: String, CodingKey {
            case providerID, provider, title, artists, album, duration, artwork, isExplicit, isPlayable, trackNumber, extra
        }

        init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            track = Track(providerID: try c.decode(String.self, forKey: .providerID), provider: try c.decode(ProviderID.self, forKey: .provider),
                          title: try c.decode(String.self, forKey: .title), artists: (try? c.decode([ArtistRef].self, forKey: .artists)) ?? [],
                          album: try? c.decode(AlbumRef.self, forKey: .album), duration: try? c.decode(Double.self, forKey: .duration),
                          artwork: try? c.decode(Artwork.self, forKey: .artwork), isExplicit: (try? c.decode(Bool.self, forKey: .isExplicit)) ?? false,
                          isPlayable: (try? c.decode(Bool.self, forKey: .isPlayable)) ?? true, trackNumber: try? c.decode(Int.self, forKey: .trackNumber),
                          extra: (try? c.decode([String: String].self, forKey: .extra)) ?? [:])
        }
    }

    /// What is known of the own songs of one playlist. It stays when the playlist is deleted, as long as that is remembered
    /// (`mixes-removed.json`): a version from an older Songless may bring it back without them.
    public struct Entry: Codable, Hashable, Sendable {
        /// The ones in it, in their order.
        public var songs: [Placed]
        /// The ones removed here or, as its version said, elsewhere: song id to Unix seconds.
        public var gone: [String: Int64]

        public init(songs: [Placed] = [], gone: [String: Int64] = [:]) {
            self.songs = songs
            self.gone = gone
        }

        public var isEmpty: Bool { songs.isEmpty && gone.isEmpty }

        private enum CodingKeys: String, CodingKey { case songs, gone }

        /// What can't be read costs only itself.
        public init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            songs = ((try? c.decodeIfPresent([LenientEntry<Placed>].self, forKey: .songs)) ?? nil)?.compactMap(\.value) ?? []
            songs.removeAll { $0.track.provider != .local }
            gone = ((try? c.decodeIfPresent([String: LenientEntry<Int64>].self, forKey: .gone)) ?? nil)?.compactMapValues(\.value) ?? [:]
        }
    }

    /// `mixes-own.json`: the entries by playlist. One without own songs and removals isn't in it.
    public struct File: Codable, Hashable, Sendable {
        public var version = 1
        private var mixes: [String: Entry] = [:]

        public init() {}

        public subscript(id: UUID) -> Entry {
            get { mixes[id.uuidString] ?? Entry() }
            set { mixes[id.uuidString] = newValue.isEmpty ? nil : newValue }
        }

        public var ids: [UUID] { mixes.keys.compactMap(UUID.init(uuidString:)) }

        private enum CodingKeys: String, CodingKey { case version, mixes }

        public init(from decoder: any Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            for (key, entry) in try c.decodeIfPresent([String: LenientEntry<Entry>].self, forKey: .mixes) ?? [:] {
                if let id = UUID(uuidString: key), let entry = entry.value { self[id] = entry }
            }
        }

        public func encoded() throws -> Data {
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
            return try encoder.encode(self)
        }
    }

    /// The own songs of a list with the song before each.
    public static func placed(_ tracks: [Track]) -> [Placed] {
        var previous: String?
        var placed: [Placed] = []
        for track in Mix.unique(tracks) {
            if track.provider == .local { placed.append(Placed(track: track, after: previous)) }
            previous = track.id
        }
        return placed
    }

    // MARK: On this device

    /// After every change made here (also Restore Earlier Version and a backup), before mixes.json is written: what is
    /// missing now was removed, what is there isn't any more. Reading a file and versions from the hub never go through it.
    public static func changed(from before: [Track], to after: [Track], _ entry: Entry, now: Date = Date()) -> Entry {
        var gone = entry.gone
        for track in before where track.provider == .local { gone[track.id] = Int64(now.timeIntervalSince1970.rounded(.down)) }
        return Entry(songs: placed(after), gone: trimmed(gone, without: after))
    }

    /// When the app starts, and when a deleted playlist is restored: the playlist with the own songs that got lost (a Songless
    /// from before wrote mixes.json, an entry couldn't be read, the `.bak` counted), as changed now. Nil: none did.
    public static func restored(_ mix: Mix, _ entry: Entry, now: Date = Date()) -> Mix? {
        var tracks = mix.tracks
        for song in entry.songs where entry.gone[song.track.id] == nil && !tracks.contains(where: { $0.id == song.track.id }) {
            let at = song.after.map { after in tracks.firstIndex { $0.id == after }.map { $0 + 1 } ?? tracks.count } ?? 0
            tracks.insert(song.track, at: at)
        }
        guard tracks.count != mix.tracks.count else { return nil }
        var mix = mix
        mix.tracks = tracks
        mix.updated = Mix.later(than: mix.updated, now: now)
        return mix
    }

    // MARK: The hub

    /// `gone` of the record that goes to the hub; nil: the field is left out.
    public static func toSend(_ entry: Entry, tracks: [Track]) -> [String]? {
        let there = Set(tracks.map(\.id))
        let gone = entry.gone.keys.filter { !there.contains($0) }.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }
        return gone.isEmpty ? nil : gone
    }

    /// Where a device reads a hub's library on from. `readTo`: up to which revision a version that knows own songs has read,
    /// saved together with the revision. Missing or another one: an older version read in between and skipped songs, so
    /// everything is read again, before playlists are sent.
    public static func readFrom(revision: Int64, readTo: Int64?) -> Int64 { readTo == revision ? revision : 0 }

    /// The own songs here that never got there.
    public static func missing(_ local: [Track], _ remote: [Track], gone: some Sequence<String>) -> [String] {
        own(local, except: Set(remote.map(\.id)).union(gone))
    }

    /// The own songs there that were lost here, not removed. `gone`: this device's.
    public static func back(_ local: [Track], _ remote: [Track], gone: some Sequence<String>) -> [String] {
        own(remote, except: Set(local.map(\.id)).union(gone))
    }

    private static func own(_ tracks: [Track], except: Set<String>) -> [String] {
        Mix.unique(tracks).filter { $0.provider == .local && !except.contains($0.id) }.map(\.id)
    }

    /// What a version of a playlist from the hub does here.
    public struct Arrived: Sendable {
        public enum Kind: String, Sendable {
            /// The newer one stays (`Mix.takes`).
            case newest
            /// One from both, counted from `base`.
            case merge
            /// It isn't taken, but the own songs in `back` come back here, or the hub's lacks some of the same version: the one here
            /// goes to the hub as changed now.
            case insert
        }

        public var kind: Kind
        /// With `merge`: what `MixMerge.merge` counts from.
        public var base: MixSnapshot?
        public var missing: [String] = []
        public var back: [String] = []
        /// The playlist here afterwards, newer than the arriving version when that lacked own songs. Nil: it isn't here (deleted
        /// later than this version).
        public var mix: Mix?
        /// Its own songs and removals afterwards, also of a playlist that isn't here.
        public var entry = Entry()
    }

    /// Decides over a version from the hub, own songs or none.
    /// - Parameters:
    ///   - remoteGone: the record's `gone`.
    ///   - madeFrom, own, known, unseen: as for `MixMerge.arrival`.
    ///   - common: what both had at `known`; nil: not kept.
    ///   - removedAt: when the playlist was deleted here.
    public static func arrived(_ remote: Mix, gone remoteGone: [String] = [], madeFrom: Int64?, own: Bool, local: Mix?, entry: Entry,
                               known: Int64, common: MixSnapshot?, unseen: MixMerge.Unseen = .nothing, removedAt: Date? = nil,
                               now: Date = Date()) -> Arrived {
        let isTaken = Mix.takes(remote, over: local, removedAt: removedAt)
        guard let local else {
            guard isTaken else { return Arrived(kind: .newest, entry: entry) }
            // It was deleted here, or its file damaged: what is still remembered and not removed there goes in again.
            var known = entry
            known.songs.removeAll { remoteGone.contains($0.track.id) }
            let mix = restored(remote, known, now: now) ?? remote
            return Arrived(kind: .newest, mix: mix, entry: after(mix, entry, remoteGone, from: remote))
        }
        let missing = missing(local.tracks, remote.tracks, gone: remoteGone)
        let back = back(local.tracks, remote.tracks, gone: entry.gone.keys)
        var arrived = Arrived(kind: .newest, missing: missing, back: back, mix: isTaken ? remote : local)
        if MixMerge.arrival(of: remote, madeFrom: madeFrom, own: own, local: local, known: known, unseen: unseen) == .merge {
            arrived.kind = .merge
            // Neither in the common version: so the ones count as added here, the others as added there, and all stay.
            arrived.base = MixMerge.base(common, for: remote, unseen: unseen)
            let added = Set(missing + back)
            arrived.base?.songs.removeAll(where: added.contains)
        } else if isTaken, !missing.isEmpty {
            // It would replace the one here: that is the same as merging with nothing changed here but these songs.
            arrived.kind = .merge
            arrived.base = MixSnapshot(local)
            arrived.base?.songs.removeAll(where: Set(missing).contains)
        } else if !isTaken, !back.isEmpty || !missing.isEmpty && remote.version == local.version {
            // Nothing in `back`: a Songless from before gave this very version to a hub that hadn't it, and nobody would send it again.
            arrived.kind = .insert
            arrived.mix = inserting(Set(back), of: remote, into: local, now: now)
        }
        if arrived.kind == .merge { arrived.mix = MixMerge.merge(base: arrived.base, local: local, remote: remote, now: now) }
        arrived.entry = after(arrived.mix ?? local, entry, remoteGone, from: remote)
        return arrived
    }

    /// Each of `back` directly behind the nearest song before it there that is here too, else at the front.
    private static func inserting(_ back: Set<String>, of remote: Mix, into local: Mix, now: Date) -> Mix {
        var mix = local
        var here = Set(local.tracks.map(\.id))
        var previous: String?
        for track in Mix.unique(remote.tracks) {
            if !here.contains(track.id) {
                guard back.contains(track.id) else { continue }
                let at = previous.flatMap { id in mix.tracks.firstIndex { $0.id == id } }.map { $0 + 1 } ?? 0
                mix.tracks.insert(track, at: at)
                here.insert(track.id)
            }
            previous = track.id
        }
        mix.updated = Mix.later(than: local.updated, now: now)
        return mix
    }

    /// A removal known here keeps its time, one that comes gets its version's.
    private static func after(_ mix: Mix, _ entry: Entry, _ remoteGone: [String], from remote: Mix) -> Entry {
        var gone = entry.gone
        for id in remoteGone where gone[id] == nil { gone[id] = remote.version }
        return Entry(songs: placed(mix.tracks), gone: trimmed(gone, without: mix.tracks))
    }

    private static func trimmed(_ gone: [String: Int64], without tracks: [Track]) -> [String: Int64] {
        var gone = gone
        for track in tracks { gone[track.id] = nil }
        guard gone.count > mostRemovals else { return gone }
        let oldest = gone.sorted { $0.value != $1.value ? $0.value < $1.value : $0.key.utf8.lexicographicallyPrecedes($1.key.utf8) }
        for (id, _) in oldest.prefix(gone.count - mostRemovals) { gone[id] = nil }
        return gone
    }
}
