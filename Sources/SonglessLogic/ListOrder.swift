import Foundation

extension [Shelf] {
    /// These shelves in the order of the ones on screen: a shelf that is still there keeps its place (with its new
    /// songs), new ones follow at the end, ones that are gone leave. So a page that loads again doesn't jump.
    public func keepingOrder(of shown: [Shelf]) -> [Shelf] {
        guard !shown.isEmpty else { return self }
        var rest = self
        var out: [Shelf] = []
        for old in shown {
            // By service and title first: YouTube Music's shelf ids hold the shelf's place on the page.
            let found = rest.firstIndex { $0.title == old.title && $0.items.first?.provider == old.items.first?.provider }
                ?? rest.firstIndex { $0.id == old.id }
            if let found { out.append(rest.remove(at: found)) }
        }
        return out + rest
    }
}

/// Something the listener added to or took out of a library list in the app, so an open list shows it without loading
/// again.
public struct LibraryEdit: Hashable, Sendable {
    public var item: MediaItem
    public var added: Bool

    public init(_ item: MediaItem, added: Bool) {
        self.item = item
        self.added = added
    }

    /// The lists it shows in. Spotify's songs are its liked songs.
    public func belongs(in kind: LibraryKind) -> Bool {
        switch (item, kind) {
        case (.track, .likedSongs), (.album, .albums), (.artist, .artists), (.playlist, .playlists): true
        case (.track(let track), .songs): track.provider == .spotify
        default: false
        }
    }

    /// `items` (each service's part after the other, newest first) with the change made.
    public func applied(to items: [MediaItem]) -> [MediaItem] {
        var items = items
        if !added {
            items.removeAll { $0.id == item.id }
        } else if !items.contains(where: { $0.id == item.id }) {
            items.insert(item, at: items.firstIndex { $0.provider == item.provider } ?? items.endIndex)
        }
        return items
    }
}
