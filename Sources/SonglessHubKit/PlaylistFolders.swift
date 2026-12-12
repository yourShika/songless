import Foundation

// Folders in Library and where playlists stand (collections `folder` and `place`, hub/PROTOCOL.md 7a). No UI here.
// Port: windows/src/OpenMusic.Core/Library/PlaylistFolders.cs, the same rules.

/// A folder as the hub and the backup carry it; its id is a UUID in uppercase.
public struct FolderRecord: Codable, Sendable, Hashable {
    public var name: String
    /// Unix ms.
    public var created: Int64
    /// Its place among the folders, once one was moved: the same scale as `created`, which counts until then.
    public var order: Double?

    public init(name: String, created: Int64, order: Double? = nil) {
        self.name = name
        self.created = created
        self.order = order
    }

    /// A date or an order that can't be one is left out: the folder is still there.
    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        name = try container.decode(String.self, forKey: .name)
        created = container.sharedTime(forKey: .created) ?? 0
        order = container.sharedNumber(forKey: .order)
    }
}

/// Where a playlist stands; its id is a `PlaylistRef`. One that is in no folder and not pinned has no record. An album can
/// be pinned too.
public struct PlaceRecord: Codable, Sendable, Hashable {
    /// The folder's id. A folder that isn't there (deleted on another device) counts as none.
    public var folder: String?
    /// When a service's playlist was pinned to the top of Library, unix ms. A Songless playlist's pin is the playlist's own.
    public var pinned: Int64?
    /// A service playlist's title and cover address when it was put here, for a device that can't ask the service.
    public var title: String?
    public var cover: String?

    public init(folder: String? = nil, pinned: Int64? = nil, title: String? = nil, cover: String? = nil) {
        self.folder = folder
        self.pinned = pinned
        self.title = title
        self.cover = cover
    }

    /// A time that can't be one counts as not pinned.
    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        folder = try container.decodeIfPresent(String.self, forKey: .folder)
        pinned = container.sharedTime(forKey: .pinned)
        title = try container.decodeIfPresent(String.self, forKey: .title)
        cover = try container.decodeIfPresent(String.self, forKey: .cover)
    }
}

extension SharedSpec where Value == FolderRecord {
    public static var folder: SharedSpec<FolderRecord> { SharedSpec("folder", cap: 500, whenFull: .refuse) }
}

extension SharedSpec where Value == PlaceRecord {
    public static var place: SharedSpec<PlaceRecord> { SharedSpec("place", cap: 5000, whenFull: .refuse) }
}

/// A playlist of any kind: `mix:<UUID>` for a Songless one, `<provider>:<playlistId>` for a service's. And an album, which
/// can only be pinned: `<provider>:album:<albumId>`.
public struct PlaylistRef: Sendable, Hashable, Identifiable {
    public let id: String

    public init(id: String) { self.id = id }

    /// A Songless playlist.
    public static func mix(_ id: UUID) -> PlaylistRef { PlaylistRef(id: "mix:" + id.uuidString) }

    /// A service's playlist (`provider` as in `Track`: `youtubeMusic`, `spotify`, `soundcloud`).
    public static func service(_ provider: String, _ playlistID: String) -> PlaylistRef { PlaylistRef(id: provider + ":" + playlistID) }

    /// A service's album.
    public static func album(_ provider: String, _ albumID: String) -> PlaylistRef { PlaylistRef(id: provider + ":" + albumPart + albumID) }

    private static let albumPart = "album:"

    public var mixID: UUID? { id.hasPrefix("mix:") ? UUID(uuidString: String(id.dropFirst(4))) : nil }

    /// The service and its playlist id. Nil for a Songless playlist and for an album.
    public var service: (provider: String, playlistID: String)? { parts.flatMap { $0.rest.hasPrefix(Self.albumPart) ? nil : ($0.provider, $0.rest) } }

    /// The service and its album id. Nil for a playlist.
    public var album: (provider: String, albumID: String)? {
        guard let parts, parts.rest.hasPrefix(Self.albumPart), parts.rest.count > Self.albumPart.count else { return nil }
        return (parts.provider, String(parts.rest.dropFirst(Self.albumPart.count)))
    }

    private var parts: (provider: String, rest: String)? {
        guard let colon = id.firstIndex(of: ":"), !id.hasPrefix("mix:") else { return nil }
        let rest = String(id[id.index(after: colon)...])
        return rest.isEmpty || colon == id.startIndex ? nil : (String(id[..<colon]), rest)
    }
}

/// A folder to show.
public struct PlaylistFolder: Sendable, Hashable, Identifiable {
    public let id: String
    public var name: String
    /// Unix ms.
    public var created: Int64
    var order: Double?
    /// Folders are listed by this, then by id.
    var position: Double { order ?? Double(created) }

    var record: FolderRecord { FolderRecord(name: name, created: created, order: order) }
}

/// Folders and places. Every device sees the same after the hub carried the changes; each record's newest change wins.
///
/// - Deleting a folder deletes only the folder. Its playlists stay where they are in Library, in no folder. Their records
///   keep the folder's id, so Undo (`restore`) and a later change of the folder on another device (a rename made after
///   the deletion wins) bring it back with everything in it.
/// - A playlist put into a folder that was deleted on another device meanwhile is in no folder: it is never lost.
/// - Deleting a playlist doesn't touch its place: restored from Recently Deleted, it is in its folder again.
@MainActor
public final class PlaylistFolders {
    public static let maxNameLength = 200

    private let store: SharedRecordStore
    private var folderRecords: SharedCollection<FolderRecord> { store[.folder] }
    private var places: SharedCollection<PlaceRecord> { store[.place] }

    public init(_ store: SharedRecordStore) { self.store = store }

    // MARK: Folders

    /// In their order; new ones come last.
    public var folders: [PlaylistFolder] {
        folderRecords.all.map { PlaylistFolder(id: $0.key, name: $0.value.name, created: $0.value.created, order: $0.value.order) }
            .sorted { $0.position != $1.position ? $0.position < $1.position : $0.id < $1.id }
    }

    public func folder(_ id: String) -> PlaylistFolder? {
        folderRecords[id].map { PlaylistFolder(id: id, name: $0.name, created: $0.created, order: $0.order) }
    }

    /// No more than 500 folders.
    public var canCreate: Bool { folderRecords.count < folderRecords.cap }

    /// Nil when the name is empty or there are too many folders.
    @discardableResult
    public func create(_ name: String) -> PlaylistFolder? {
        guard let name = Self.clean(name) else { return nil }
        // After the folders here, also when one of them came from a clock that is ahead.
        let last = folders.last.map { Int64($0.position.rounded(.up)) + 1 } ?? 0
        let folder = PlaylistFolder(id: UUID().uuidString, name: name, created: store.now(), order: nil)
        var record = folder.record
        if last > record.created { record.order = Double(last) }
        return folderRecords.set(record, for: folder.id).isDone ? self.folder(folder.id) : nil
    }

    /// False when the name is empty or the folder isn't there.
    @discardableResult
    public func rename(_ id: String, to name: String) -> Bool {
        guard let name = Self.clean(name), var record = folderRecords[id] else { return false }
        record.name = name
        return folderRecords.set(record, for: id).isDone
    }

    /// Deletes a folder, not the playlists in it. The result is for `restore` (Undo).
    @discardableResult
    public func delete(_ id: String) -> PlaylistFolder? {
        guard let folder = folder(id), folderRecords.remove(id) else { return nil }
        return folder
    }

    /// Undo of `delete`: the folder, with the playlists that were in it and weren't put elsewhere since.
    @discardableResult
    public func restore(_ folder: PlaylistFolder) -> Bool { folderRecords.set(folder.record, for: folder.id).isDone }

    /// Moves a folder to a place in the list (0: first). Only its own record changes, so folders moved on two devices at
    /// once both end up where they were put; all are numbered again when there is no room between two.
    @discardableResult
    public func move(_ id: String, to index: Int) -> Bool {
        var list = folders
        guard let from = list.firstIndex(where: { $0.id == id }) else { return false }
        let moved = list.remove(at: from)
        let to = min(max(0, index), list.count)
        if to == from { return true }
        let before = to > 0 ? list[to - 1].position : nil, after = to < list.count ? list[to].position : nil
        var record = moved.record
        if let order = Self.order(between: before, after) {
            record.order = order
            return folderRecords.set(record, for: id).isDone
        }
        list.insert(moved, at: to)
        // All before now, so the next new folder still comes last.
        let first = store.now() - Int64(list.count) * 1000
        var records: [String: FolderRecord] = [:]
        for (i, folder) in list.enumerated() {
            var record = folder.record
            record.order = Double(first + Int64(i) * 1000)
            records[folder.id] = record
        }
        return folderRecords.set(records).values.allSatisfy(\.isDone)
    }

    /// Nil: no room between the two.
    private static func order(between before: Double?, _ after: Double?) -> Double? {
        switch (before, after) {
        case (nil, let after?): return after - 1000
        case (let before?, nil): return before + 1000
        case (let before?, let after?): return after - before > 0.01 ? (before + after) / 2 : nil
        case (nil, nil): return nil
        }
    }

    private static func clean(_ name: String) -> String? {
        let name = String(name.trimmingCharacters(in: .whitespacesAndNewlines).prefix(maxNameLength))
        return name.isEmpty ? nil : name
    }

    // MARK: What is in them

    /// The folder a playlist is in. Nil: in none.
    public func folder(of playlist: PlaylistRef) -> String? {
        guard let folder = places[playlist.id]?.folder, folderRecords.contains(folder) else { return nil }
        return folder
    }

    /// The playlists in a folder, by title, then by id (a Songless playlist's title is in the playlist). It may name
    /// playlists that aren't on this device: deleted ones, or of a service that isn't signed in (`place(of:)` has their
    /// title).
    public func playlists(in folder: String) -> [PlaylistRef] {
        guard folderRecords.contains(folder) else { return [] }
        var found: [(id: String, title: String)] = []
        for (id, place) in places.all where place.folder == folder { found.append((id, (place.title ?? "").lowercased())) }
        found.sort { ($0.title, $0.id) < ($1.title, $1.id) }
        return found.map { PlaylistRef(id: $0.id) }
    }

    /// Puts playlists into a folder, or takes them out of theirs (nil). A playlist is in one folder at a time.
    /// - Parameter about: title and cover address, for a service's playlists.
    /// - Returns: false when the folder isn't there or there is no room.
    @discardableResult
    public func put(_ playlists: [PlaylistRef], into folder: String?, about: [PlaylistRef: (title: String, cover: String?)] = [:]) -> Bool {
        if let folder, !folderRecords.contains(folder) { return false }
        return write(playlists, about: about) { $0.folder = folder }
    }

    @discardableResult
    public func put(_ playlist: PlaylistRef, into folder: String?, title: String? = nil, cover: String? = nil) -> Bool {
        put([playlist], into: folder, about: title.map { [playlist: ($0, cover)] } ?? [:])
    }

    // MARK: Pins

    /// A service's playlists and albums that are pinned, in the order they were pinned. (Songless playlists: `Mix.pinned`.)
    public var pinned: [PlaylistRef] {
        var found: [(id: String, at: Int64)] = []
        for (id, place) in places.all {
            if let at = place.pinned, PlaylistRef(id: id).mixID == nil { found.append((id, at)) }
        }
        found.sort { ($0.at, $0.id) < ($1.at, $1.id) }
        return found.map { PlaylistRef(id: $0.id) }
    }

    /// When a service's playlist was pinned (unix ms), to sort it among the pinned Songless playlists. Nil: it isn't.
    public func pinnedAt(_ playlist: PlaylistRef) -> Int64? { playlist.mixID == nil ? places[playlist.id]?.pinned : nil }

    /// Pins a service's playlist or album to the top of Library, after the ones that are pinned, or unpins it. False for a Songless
    /// playlist (`MixStore.setPinned`) and when there is no room.
    @discardableResult
    public func setPinned(_ playlist: PlaylistRef, _ on: Bool, title: String? = nil, cover: String? = nil, after: Int64 = 0) -> Bool {
        guard playlist.service != nil || playlist.album != nil else { return false }
        if (places[playlist.id]?.pinned != nil) == on { return true }
        let last = max(after, places.all.values.compactMap(\.pinned).max() ?? 0)
        let at = max(store.now(), last + 1)
        return write([playlist], about: title.map { [playlist: ($0, cover)] } ?? [:]) { $0.pinned = on ? at : nil }
    }

    /// The order of the pins, moved by hand (`pinOrder`): the pins of a service's playlists and albums get these times.
    public func setPinTimes(_ times: [PlaylistRef: Int64]) {
        var records: [String: PlaceRecord] = [:]
        for (playlist, at) in times where playlist.mixID == nil {
            guard var place = places[playlist.id], place.pinned != nil, place.pinned != at else { continue }
            place.pinned = at
            records[playlist.id] = place
        }
        places.set(records)
    }

    /// Moves one of the pins (`pins`: in their order, with their times, Songless playlists and the rest together) to another
    /// place: the times that make it so, only for those whose time changes. Whole seconds, which is all a Songless playlist
    /// keeps; all get new times when there is no room between two.
    public static func pinOrder(_ pins: [(id: PlaylistRef, at: Int64)], moving from: Int, to: Int, now: Int64) -> [PlaylistRef: Int64] {
        guard pins.indices.contains(from) else { return [:] }
        var list = pins
        let moved = list.remove(at: from)
        let to = min(max(0, to), list.count)
        guard to != from else { return [:] }
        let before = to > 0 ? list[to - 1].at : nil, after = to < list.count ? list[to].at : nil
        let at: Int64 = before.map { ($0 / 1000 + 1) * 1000 } ?? after.map { ($0 - 1) / 1000 * 1000 } ?? now
        if at > 0, before.map({ $0 < at }) ?? true, after.map({ at < $0 }) ?? true { return [moved.id: at] }
        list.insert(moved, at: to)
        // All before now, so the next one that is pinned still comes last.
        let first = now / 1000 - Int64(list.count)
        var times: [PlaylistRef: Int64] = [:]
        for (i, pin) in list.enumerated() where pin.at != (first + Int64(i)) * 1000 { times[pin.id] = (first + Int64(i)) * 1000 }
        return times
    }

    /// What is kept about a playlist: its title and cover when it was put into a folder or pinned.
    public func place(of playlist: PlaylistRef) -> PlaceRecord? { places[playlist.id] }

    // MARK: Showing

    /// Playlists as Library shows them: the pinned ones, the folders with theirs, then the rest.
    public struct Shelf<Item> {
        public var pinned: [Item]
        public var folders: [(folder: PlaylistFolder, playlists: [Item])]
        public var rest: [Item]
    }

    /// Puts `items` where they belong. A pinned one that is in a folder is in both places; in a folder they go by title, the
    /// rest stays as it came.
    /// - Parameter mixPin: when a Songless playlist was pinned, unix ms (`Mix.pinned`).
    public func arrange<Item>(_ items: [Item], id: (Item) -> PlaylistRef, title: (Item) -> String, mixPin: (Item) -> Int64?) -> Shelf<Item> {
        var pinned: [(item: Item, at: Int64)] = [], rest: [Item] = []
        var inFolder: [String: [Item]] = [:]
        for item in items {
            let playlist = id(item), folder = folder(of: playlist)
            let pin = playlist.mixID == nil ? pinnedAt(playlist) : mixPin(item)
            if let pin { pinned.append((item, pin)) }
            if let folder { inFolder[folder, default: []].append(item) }
            if pin == nil, folder == nil { rest.append(item) }
        }
        let order = pinned.enumerated().sorted { ($0.element.at, $0.offset) < ($1.element.at, $1.offset) }
        return Shelf(pinned: order.map(\.element.item), folders: folders.map { folder in
            (folder, (inFolder[folder.id] ?? []).sorted { title($0).localizedStandardCompare(title($1)) == .orderedAscending })
        }, rest: rest)
    }

    /// A service's playlists and albums that are pinned or in a folder, for those that aren't in the listener's library there:
    /// what is kept about them (`place(of:)`) is enough to show them.
    public var placed: [PlaylistRef] {
        let folders = Set(folders.map(\.id))
        return places.all.filter { $0.value.pinned != nil || $0.value.folder.map(folders.contains) == true }
            .map { PlaylistRef(id: $0.key) }.filter { $0.mixID == nil }.sorted { $0.id < $1.id }
    }

    // MARK: Writing

    private func write(_ playlists: [PlaylistRef], about: [PlaylistRef: (title: String, cover: String?)],
                       _ change: (inout PlaceRecord) -> Void) -> Bool {
        var records: [String: PlaceRecord] = [:]
        var empty: [String] = []
        for playlist in playlists {
            let old = places[playlist.id]
            var place = old ?? PlaceRecord()
            change(&place)
            if place.folder == nil, place.pinned == nil {
                if old != nil { empty.append(playlist.id) }
                continue
            }
            if playlist.mixID == nil, let about = about[playlist] {
                place.title = String(about.title.prefix(500))
                // Only an address: pictures don't go into a record.
                place.cover = about.cover.flatMap { $0.hasPrefix("http") && $0.utf8.count <= 2048 ? $0 : nil }
            }
            records[playlist.id] = place
        }
        if places.count + records.count - empty.count > places.cap { tidy(keeping: Set(records.keys)) }
        places.remove(empty)
        return places.set(records).values.allSatisfy(\.isDone)
    }

    /// Full: places of folders that were deleted go, unless the playlist is pinned.
    private func tidy(keeping: Set<String>) {
        let gone = places.all.filter { id, place in
            guard let folder = place.folder, place.pinned == nil, !keeping.contains(id) else { return false }
            return folderRecords.removedAt(folder) != nil
        }
        places.remove(gone.keys)
    }
}
