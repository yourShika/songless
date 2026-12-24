import Foundation
import Observation
import OpenMusicCore

/// Where the pictures of own songs are, for everything that loads one, on any thread. An own song's first picture is an
/// address only this can answer (`OwnCover`): its file in `own-covers`, else the match's on the web, else another song's of the
/// album (`OwnLibrary.picture`).
nonisolated final class OwnPictures: @unchecked Sendable {
    static let shared = OwnPictures()

    private let lock = NSLock()
    private var library = OwnLibrary()

    /// The library as it is now. Views that show an own picture look again.
    @MainActor func use(_ library: OwnLibrary) {
        lock.withLock { self.library = library }
        OwnPictureChanges.shared.count += 1
    }

    fileprivate func picture(_ song: String) -> OwnPicture? { lock.withLock { library }.picture(of: OwnSong.idPrefix + song) }
}

@MainActor @Observable
final class OwnPictureChanges {
    static let shared = OwnPictureChanges()
    fileprivate(set) var count = 0
}

nonisolated extension Artwork {
    /// The address of a cover to load here: of an own song the picture it has now, a file or one on the web. Nil: none.
    func shownURL(minPixels pixels: Int) -> URL? {
        guard let url = url(minPixels: pixels), let song = OwnCover.song(of: url) else { return url(minPixels: pixels) }
        switch OwnPictures.shared.picture(song) {
        case .file(let name)?: return OwnFiles.covers.appendingPathComponent(name)
        // The song may have the match's picture in several sizes.
        case .web(let known)?: return webURL(minPixels: pixels) ?? known
        case nil: return webURL(minPixels: pixels)
        }
    }

    /// The same in a view: it follows a cover that was found meanwhile.
    @MainActor func shownURLNow(minPixels pixels: Int) -> URL? {
        if images.first?.url.scheme == OwnCover.scheme { _ = OwnPictureChanges.shared.count }
        return shownURL(minPixels: pixels)
    }
}
