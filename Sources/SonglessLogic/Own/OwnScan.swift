import Foundation

// Checking folders, as calculation only: nothing here opens a file (docs/own-files.md, "Checking folders").
// Port: windows/src/OpenMusic.Core/Library/Own/OwnScan.cs; both run Fixtures/own-scan.json.

/// A file as its folder lists it, without opening it.
public struct OwnListed: Hashable, Sendable {
    /// As `OwnPlace.path`.
    public var path: String
    public var size: Int64
    /// Unix seconds.
    public var changed: Int64
    /// Only a placeholder is here: opening it would download it.
    public var isCloud: Bool

    public init(path: String, size: Int64, changed: Int64, isCloud: Bool = false) {
        self.path = path
        self.size = size
        self.changed = changed
        self.isCloud = isCloud
    }
}

/// What a root listed. One that can't be reached says nothing about its songs.
public struct OwnFound: Sendable {
    public var root: String
    public var isReachable: Bool
    public var files: [OwnListed]

    public init(root: String, isReachable: Bool = true, files: [OwnListed] = []) {
        self.root = root
        self.isReachable = isReachable
        self.files = files
    }
}

/// What a check has to do.
public struct OwnPlan: Sendable, Equatable {
    /// To be opened, in the order found.
    public var read: [OwnPlace] = []
    /// Places of songs that aren't there any more.
    public var gone: [OwnPlace] = []
    /// Songs that have no place left that is there or may be.
    public var missing: [String] = []
    /// Missing songs whose file is there as it was.
    public var back: [String] = []
    /// Roots that couldn't be looked at.
    public var unreachable: [String] = []
    /// New files that are only in the cloud.
    public var cloud: [OwnPlace] = []
    /// Refused files that aren't there any more.
    public var left: [OwnPlace] = []
}

/// What became of a file that was read.
public enum OwnOutcome: String, Sendable {
    /// A song that is there already, at one more place or with other tags.
    case known
    /// The tags of an Ogg, Opus, WMA, WebM or MKA were edited: the same song with a new print.
    case edited
    case new
    /// The listener removed it from Songless.
    case hidden
    /// There are `OwnLibrary.maxSongs` already.
    case full
}

public enum OwnScan {
    private static let endings: Set<String> = [
        "mp3", "m4a", "m4b", "mp4", "m4p", "aac", "flac", "wav", "wave", "aif", "aiff", "aifc", "ogg", "oga", "opus", "wma", "webm", "weba", "mka", "aa", "aax",
    ]

    /// Whether a file's ending is one of music.
    public static func isMusic(_ name: String) -> Bool {
        name.lastIndex(of: ".").map { endings.contains(name[name.index(after: $0)...].lowercased()) } ?? false
    }

    /// - Parameter again: the listener pressed Check Now or Try Again: what they may have fixed is read once more.
    public static func plan(_ songs: OwnSongs, _ found: [OwnFound], again: Bool = false) -> OwnPlan {
        var plan = OwnPlan()
        var looked: Set<String> = [], there: Set<OwnPlace.Key> = [], same: Set<OwnPlace.Key> = []
        for root in found {
            guard root.isReachable else {
                plan.unreachable.append(root.root)
                continue
            }
            looked.insert(root.root)
            for file in root.files {
                let place = OwnPlace(root: root.root, path: file.path, size: file.size, changed: file.changed)
                guard there.insert(place.key).inserted else { continue }
                let song = songs.at(place), refused = song == nil ? songs.refused(at: place) : nil
                // The root that is a single file has no path: the listener chose it.
                if song == nil, refused == nil, !file.path.isEmpty, !isMusic(file.path) { continue }
                let known = song?.places.first { $0.key == place.key } ?? refused?.place
                if known == place {
                    same.insert(place.key)
                    let isFixable = refused.map { [.unsupported, .noAccess, .cloud].contains($0.why) } ?? (song?.state == .unsupported || song?.state == .damaged)
                    if again, isFixable, !file.isCloud { plan.read.append(place) }
                } else if !file.isCloud {
                    plan.read.append(place)
                } else if song == nil {
                    plan.cloud.append(place)
                }
            }
        }
        for song in songs.all {
            let gone = song.places.filter { looked.contains($0.root) && !there.contains($0.key) }
            plan.gone += gone
            if song.state == .missing {
                if song.places.contains(where: { same.contains($0.key) }) { plan.back.append(song.id) }
            } else if !song.places.isEmpty, gone.count == song.places.count {
                plan.missing.append(song.id)
            }
        }
        plan.left = songs.refused.map(\.place).filter { looked.contains($0.root) && !there.contains($0.key) }
        return plan
    }

    /// Puts a file that was read among the songs. A new song has only what was given here.
    /// - Parameters:
    ///   - title: the one in its tags; nil: none.
    ///   - byHand: the listener added exactly this file, so a hidden song comes back.
    /// - Returns: what became of it, and the song's id.
    public static func join(_ songs: inout OwnSongs, _ place: OwnPlace, print: String, format: String, seconds: Double, title: String?,
                            byHand: Bool = false) -> (outcome: OwnOutcome, id: String) {
        let before = songs.at(place)
        if var known = songs.with(print: print) ?? songs.find(OwnSong.idPrefix + print) {
            if let before, before.id != known.id { leave(&songs, before, place) }
            known.put(place)
            known.state = .ok
            songs.put(known)
            songs.forget(place)
            guard songs.isHidden(known.id) else { return (.known, known.id) }
            guard byHand else { return (.hidden, known.id) }
            songs.show(known.id)
            return (.known, known.id)
        }
        // Without a title in the tags another file of the same length would take over the match and the playlists.
        if var song = before, !song.isGuessed, isWhole(format), let title, !title.isEmpty, song.title == title, abs(song.seconds - seconds) <= 1 {
            song.print = print
            song.state = .ok
            song.put(place)
            songs.put(song)
            songs.forget(place)
            return (.edited, song.id)
        }
        let id = OwnSong.idPrefix + print
        guard songs.all.count < OwnLibrary.maxSongs else { return (.full, id) }
        if let before { leave(&songs, before, place) }
        var song = OwnSong(id: id, print: print, title: title ?? "")
        song.format = format
        song.seconds = seconds
        song.places = [place]
        songs.put(song)
        songs.forget(place)
        return (.new, id)
    }

    /// The formats whose print is the whole file's, tags and all.
    private static func isWhole(_ format: String) -> Bool { ["ogg", "opus", "wma", "webm", "mka"].contains(format) }

    /// After the files were read: the places that are gone leave their songs. A song keeps the last one and is missing then,
    /// so that it comes back by itself.
    public static func settle(_ songs: inout OwnSongs, gone: [OwnPlace]) {
        for (id, places) in Dictionary(grouping: gone, by: { songs.at($0)?.id }) {
            guard let id, var song = songs.find(id) else { continue }
            let keys = Set(places.map(\.key)), left = song.places.filter { !keys.contains($0.key) }
            song.places = left.isEmpty ? Array(song.places.prefix(1)) : left
            if left.isEmpty { song.state = .missing }
            songs.put(song)
        }
    }

    /// A folder is taken out: its places and its refused files go. A song without a place isn't shown any more, but its entry
    /// stays, with all that was looked up.
    public static func remove(_ songs: inout OwnSongs, root: String) {
        for var song in songs.all where song.places.contains(where: { $0.root == root }) {
            song.places.removeAll { $0.root == root }
            if song.places.isEmpty { song.state = .missing }
            songs.put(song)
        }
        for refused in songs.refused where refused.place.root == root { songs.forget(refused.place) }
    }

    /// Places and refused files of folders nobody knows any more go, as if their folder were taken out now.
    public static func keep(_ songs: inout OwnSongs, roots: Set<String>) {
        let all = songs.all.flatMap(\.places).map(\.root) + songs.refused.map(\.place.root)
        for root in Set(all).subtracting(roots) { remove(&songs, root: root) }
    }

    /// The place holds something else now. A song that had only this one is missing.
    static func leave(_ songs: inout OwnSongs, _ song: OwnSong, _ place: OwnPlace) {
        var song = song
        song.places.removeAll { $0.key == place.key }
        if song.places.isEmpty { song.state = .missing }
        songs.put(song)
    }
}

private extension OwnSong {
    /// The file as it is now, where it was, or behind the others.
    mutating func put(_ place: OwnPlace) {
        if let i = places.firstIndex(where: { $0.key == place.key }) { places[i] = place } else { places.append(place) }
    }
}

/// The entries of `own-files.json` in their order, found by id, print, place and album.
public struct OwnSongs: Sendable {
    public private(set) var all: [OwnSong] = []
    public private(set) var hidden: Set<String> = []
    private var byID: [String: Int] = [:]
    /// The first song with a print.
    private var byPrint: [String: Int] = [:]
    private var byPlace: [OwnPlace.Key: Int] = [:]
    private var byAlbum: [String: [Int]] = [:]
    private var refusedAt: [OwnPlace.Key: OwnRefused] = [:]

    public init() {}

    /// By folder and path.
    public var refused: [OwnRefused] { refusedAt.values.sorted { ($0.place.root, $0.place.path) < ($1.place.root, $1.place.path) } }

    public func find(_ id: String) -> OwnSong? { byID[id].map { all[$0] } }
    public func at(_ place: OwnPlace) -> OwnSong? { byPlace[place.key].map { all[$0] } }
    func with(print: String) -> OwnSong? { byPrint[print].map { all[$0] } }
    /// Every song of the same album (`OwnMatching.albumKey`).
    func album(_ key: String) -> [OwnSong] { byAlbum[key]?.map { all[$0] } ?? [] }
    func refused(at place: OwnPlace) -> OwnRefused? { refusedAt[place.key] }
    public func isHidden(_ id: String) -> Bool { hidden.contains(id) }

    /// Adds a song, or replaces the one with its id. A place that is another song's stays that one's.
    public mutating func put(_ song: OwnSong) {
        let at: Int
        if let known = byID[song.id] {
            at = known
            let old = all[at]
            for place in old.places where byPlace[place.key] == at { byPlace[place.key] = nil }
            if old.print != song.print, byPrint[old.print] == at {
                byPrint[old.print] = all.firstIndex { $0.id != song.id && $0.print == old.print }
            }
            if (old.album, old.albumArtist, old.artists.first) != (song.album, song.albumArtist, song.artists.first) {
                if let key = OwnMatching.albumKey(old) { byAlbum[key]?.removeAll { $0 == at } }
                if let key = OwnMatching.albumKey(song) { byAlbum[key, default: []].append(at) }
            }
        } else {
            at = all.count
            all.append(song)
            byID[song.id] = at
            if let key = OwnMatching.albumKey(song) { byAlbum[key, default: []].append(at) }
        }
        var song = song
        let places = song.places.filter { place in
            guard byPlace[place.key] == nil else { return false }
            byPlace[place.key] = at
            return true
        }
        if places.count < song.places.count {
            song.places = places
            if places.isEmpty { song.state = .missing }
        }
        all[at] = song
        if byPrint[song.print] == nil { byPrint[song.print] = at }
    }

    @discardableResult public mutating func hide(_ id: String) -> Bool { hidden.insert(id).inserted }
    @discardableResult public mutating func show(_ id: String) -> Bool { hidden.remove(id) != nil }
    public mutating func refuse(_ refused: OwnRefused) { refusedAt[refused.place.key] = refused }
    public mutating func forget(_ place: OwnPlace) { refusedAt[place.key] = nil }
}
