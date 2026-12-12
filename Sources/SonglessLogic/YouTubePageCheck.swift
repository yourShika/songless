import Foundation

/// YouTube's pages change without notice, and what the parsers don't know they skip. This tells a page that is empty
/// from one whose songs, albums or playlists came in blocks Songless can't read, and a playlist that ended from one
/// whose next page wasn't found. Logs the blocks' names (never what is in them), each once per run. Windows has the
/// same rules (OpenMusic.Core's YouTubePageCheck).
public enum YouTubePageCheck {
    /// Blocks that only hold others; their contents are looked at.
    static let containers: Set<String> = [
        "singleColumnBrowseResultsRenderer", "twoColumnBrowseResultsRenderer", "tabRenderer", "sectionListRenderer",
        "itemSectionRenderer", "musicShelfRenderer", "musicPlaylistShelfRenderer", "musicCarouselShelfRenderer",
        "musicImmersiveCarouselShelfRenderer", "gridRenderer", "musicCardShelfRenderer", "tabbedSearchResultsRenderer",
    ]
    /// Entries the parsers read. Named only when a page full of them gave nothing.
    static let entries: Set<String> = [
        "musicResponsiveListItemRenderer", "musicTwoRowItemRenderer", "musicNavigationButtonRenderer",
        "musicMultiRowListItemRenderer", "playlistPanelVideoRenderer", "playlistPanelVideoWrapperRenderer",
    ]
    /// Parts of an answer that aren't the list: what they link to (a playlist's owner, its radio) says nothing about it.
    static let aside: Set<String> = [
        "responseContext", "header", "microformat", "frameworkUpdates", "background", "musicResponsiveHeaderRenderer",
        "musicDetailHeaderRenderer", "musicEditablePlaylistDetailHeaderRenderer",
    ]
    /// So many different songs, albums or playlists make content; an empty page links to one or two at most.
    static let contentMinimum = 3

    /// What a page holds: the ids in it, and those in each block the parsers don't go into, by the block's name.
    struct Contents: Equatable {
        var ids: Set<String> = []
        var blocks: [String: Set<String>] = [:]
    }

    static func contents(of root: [String: Any]) -> Contents {
        var found = Contents()
        func visit(_ node: Any?, in block: String?) {
            if let list = node as? [Any] {
                for item in list { visit(item, in: block) }
            } else if let object = node as? [String: Any] {
                for (key, value) in object where !aside.contains(key) {
                    if ["videoId", "browseId", "playlistId"].contains(key), let id = value as? String {
                        // The app's own pages (FEmusic_…): tabs and filters, not entries.
                        guard !id.isEmpty, !id.hasPrefix("FEmusic") else { continue }
                        found.ids.insert(id)
                        if let block { found.blocks[block, default: []].insert(id) }
                    } else if block == nil, key.hasSuffix("Renderer") || key.hasSuffix("ViewModel"), !containers.contains(key) {
                        if found.blocks[key] == nil { found.blocks[key] = [] }
                        visit(value, in: key)
                    } else {
                        visit(value, in: block)
                    }
                }
            }
        }
        visit(root, in: nil)
        return found
    }

    /// After reading a page: whether it came with content and nothing of it could be read (`read`: how many entries
    /// were). Then, or when only single blocks were skipped, their names go to the log.
    public static func isUnreadable(_ root: [String: Any], read: Int, page: String) -> Bool {
        let found = contents(of: root)
        if read > 0 {
            for (block, ids) in found.blocks.sorted(by: { $0.key < $1.key }) where !entries.contains(block) && ids.count >= contentMinimum {
                logOnce("\(page): skipped a block Songless doesn't know: \(block)")
            }
            return false
        }
        guard found.ids.count >= contentMinimum else { return false }
        let names = found.blocks.filter { !$0.value.isEmpty }.keys.sorted()
        logOnce("\(page): \(found.ids.count) entries, none readable; blocks: \(names.isEmpty ? "none" : names.prefix(12).joined(separator: ", "))")
        return true
    }

    // MARK: Long playlists

    /// Playlists come about 100 entries a page.
    static let fullPage = 90
    static let missingMinimum = 50

    /// Whether a playlist that has no next page stopped too early: its last page was a full one, and a fifth of the
    /// songs its header counts (at least 50) are missing. Fewer are normal: removed and private videos count too.
    public static func endedEarly(onPage: Int, loaded: Int, total: Int) -> Bool {
        let missing = total - loaded
        return onPage >= fullPage && missing >= missingMinimum && missing * 5 >= total
    }

    /// A playlist's last page was read: logs songs that didn't come, and tells the listener (`onChange`) when the
    /// list ended early.
    public static func noteEnd(onPage: Int, loaded: Int, total: Int) {
        guard loaded < total else { return }
        logOnce("playlist: \(loaded) of \(total) songs came")
        guard endedEarly(onPage: onPage, loaded: loaded, total: total) else { return }
        lock.lock()
        let tell = told ? nil : onChange
        if tell != nil { told = true }
        lock.unlock()
        tell?()
    }

    // MARK: Telling

    /// Called once per run when YouTube changed something and no page says so itself. Set by the app at launch.
    nonisolated(unsafe) public static var onChange: (@Sendable () -> Void)?
    private static let lock = NSLock()
    nonisolated(unsafe) private static var told = false
    nonisolated(unsafe) private static var logged: Set<String> = []

    private static func logOnce(_ text: String) {
        lock.lock()
        let new = logged.insert(text).inserted
        lock.unlock()
        if new { diag("youtube", text) }
    }

    static func reset() {
        lock.lock(); defer { lock.unlock() }
        told = false
        logged = []
    }
}
