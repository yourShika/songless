import Foundation
import OpenMusicCore
import SonglessHubKit

/// A playlist (or a pinned album) as Library lists it: a Songless one or a service's. Windows: PlaylistPlaces.cs.
struct ListedPlaylist: Identifiable, Hashable {
    enum Content: Hashable {
        case mix(Mix)
        /// A playlist or an album.
        case item(MediaItem)
    }

    let ref: PlaylistRef
    let content: Content
    var id: String { ref.id }

    init(_ mix: Mix) {
        ref = .mix(mix.id)
        content = .mix(mix)
    }

    /// Nil for a song or an artist.
    init?(_ item: MediaItem) {
        switch item {
        case .playlist(let playlist): ref = .service(playlist.provider.rawValue, playlist.providerID)
        case .album(let album): ref = .album(album.provider.rawValue, album.providerID)
        case .track, .artist: return nil
        }
        content = .item(item)
    }

    var title: String {
        switch content {
        case .mix(let mix): mix.title
        case .item(let item): item.title
        }
    }

    var mix: Mix? { if case .mix(let mix) = content { mix } else { nil } }

    var cover: String? { if case .item(let item) = content { item.artwork?.webURL(minPixels: 300)?.absoluteString } else { nil } }
}

/// Folders and pins as Library shows and changes them: what `PlaylistFolders` and `MixStore` keep, put together.
extension AppModel {
    /// The Songless playlists where they belong, with the services' playlists and albums that are pinned or in a folder.
    var shelf: PlaylistFolders.Shelf<ListedPlaylist> {
        let placed = folders.placed.compactMap(kept)
        return folders.arrange(mixes.sorted.map(ListedPlaylist.init) + placed, id: \.ref, title: \.title, mixPin: { $0.mix?.pinned.map(Self.milliseconds) })
    }

    private static func milliseconds(_ date: Date) -> Int64 { Int64(date.timeIntervalSince1970 * 1000) }

    /// What is kept about a service's playlist or album, while the service can open it; newer from the service's own list
    /// when that was loaded.
    private func kept(_ ref: PlaylistRef) -> ListedPlaylist? {
        guard let place = folders.place(of: ref), let name = ref.service?.provider ?? ref.album?.provider, let id = ProviderID(rawValue: name),
              let service = provider(id), service.isSignedIn || Self.worksSignedOut(id) else { return nil }
        let title = place.title ?? "", art = Artwork(url: place.cover.flatMap { URL(string: $0) })
        if let album = ref.album {
            return title.isEmpty ? nil : ListedPlaylist(.album(Album(providerID: album.albumID, provider: id, title: title, artwork: art)))
        }
        guard let playlist = ref.service else { return nil }
        if let own = editablePlaylists[id]?.first(where: { $0.providerID == playlist.playlistID }) { return ListedPlaylist(.playlist(own)) }
        return title.isEmpty ? nil : ListedPlaylist(.playlist(Playlist(providerID: playlist.playlistID, provider: id, title: title, artwork: art)))
    }

    // MARK: Pins

    /// Every pin in its order, with its time (unix ms).
    var pins: [(id: PlaylistRef, at: Int64)] {
        let own: [(id: PlaylistRef, at: Int64)] = mixes.mixes.compactMap { mix in mix.pinned.map { (id: .mix(mix.id), at: Self.milliseconds($0)) } }
        let others: [(id: PlaylistRef, at: Int64)] = folders.pinned.map { (id: $0, at: folders.pinnedAt($0) ?? 0) }
        return (own + others).enumerated().sorted { ($0.element.at, $0.offset) < ($1.element.at, $1.offset) }.map(\.element)
    }

    func isPinned(_ playlist: ListedPlaylist) -> Bool {
        if let id = playlist.ref.mixID { return mixes.mix(id)?.pinned != nil }
        return folders.pinnedAt(playlist.ref) != nil
    }

    func setPinned(_ playlist: ListedPlaylist, _ on: Bool) {
        if let id = playlist.ref.mixID { return mixes.setPinned(id, on) }
        folders.setPinned(playlist.ref, on, title: playlist.title, cover: playlist.cover, after: pins.last?.at ?? 0)
    }

    /// Puts a pin at another place among the pins.
    func movePin(from: Int, to: Int) {
        let times = PlaylistFolders.pinOrder(pins, moving: from, to: to, now: Self.milliseconds(Date()))
        var own: [UUID: Date] = [:]
        for (ref, at) in times { if let id = ref.mixID { own[id] = Date(timeIntervalSince1970: Double(at) / 1000) } }
        mixes.setPinTimes(own)
        folders.setPinTimes(times)
    }

    // MARK: Folders

    /// Into a folder, or out of its own (nil), with Undo.
    func move(_ playlist: ListedPlaylist, toFolder folder: String?) {
        let before = folders.folder(of: playlist.ref)
        guard before != folder else { return }
        guard put(playlist, into: folder) else {
            return show(Toast(text: String(localized: "There is no room for more playlists in folders.", bundle: .app), symbol: "exclamationmark.triangle.fill"))
        }
        if let folder { lists.setOpen(folder, true) }
        let name = folder.flatMap { folders.folder($0)?.name }
        show(Toast(text: name.map { String(localized: "Moved “\(playlist.title)” to \($0)", bundle: .app) }
                       ?? String(localized: "Took “\(playlist.title)” out of its folder", bundle: .app),
                   symbol: "folder", undo: { [weak self] in _ = self?.put(playlist, into: before) }))
    }

    private func put(_ playlist: ListedPlaylist, into folder: String?) -> Bool {
        folders.put(playlist.ref, into: folder, title: playlist.ref.mixID == nil ? playlist.title : nil, cover: playlist.cover)
    }

    /// New Folder: `playlist` goes into it right away.
    func createFolder(_ name: String, with playlist: ListedPlaylist?) {
        guard let folder = folders.create(name) else {
            if !folders.canCreate {
                show(Toast(text: String(localized: "There is no room for more folders.", bundle: .app), symbol: "exclamationmark.triangle.fill"))
            }
            return
        }
        lists.setOpen(folder.id, true)
        if let playlist { move(playlist, toFolder: folder.id) }
    }

    /// Only the folder goes; its playlists stay in Library. Undo brings it back with everything in it.
    func deleteFolder(_ id: String) {
        guard let folder = folders.delete(id) else { return }
        let folders = folders
        show(Toast(text: String(localized: "Deleted the folder “\(folder.name)”. Its playlists are still in Library.", bundle: .app), symbol: "trash",
                   undo: { folders.restore(folder) }))
    }
}
