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
        "playlistPanelVideoRenderer", "playlistPanelVideoWrapperRenderer",
    ]
    /// Not looked at: parts of an answer beside the list (a playlist's owner, an entry's menu), which say nothing about
    /// it, and podcast episodes, which the parsers skip on purpose.
    static let aside: Set<String> = [
        "responseContext", "header", "microformat", "frameworkUpdates", "background", "menu", "musicResponsiveHeaderRenderer",
        "musicDetailHeaderRenderer", "musicEditablePlaylistDetailHeaderRenderer", "musicMultiRowListItemRenderer",
    ]
    /// Where blocks keep their entries.
    static let lists: Set<String> = ["contents", "items", "continuationItems"]
    /// So many entries make content. Fewer can be odd ones on an otherwise empty page.
    static let contentMinimum = 3

    /// The entries in a page that lead to songs, albums, artists or playlists, and how many of them are in each block
    /// the parsers don't go into, by the block's name.
    struct Contents: Equatable {
        var entries = 0
        var blocks: [String: Int] = [:]
    }

    static func contents(of root: [String: Any]) -> Contents {
        var found = Contents()
        func visit(_ node: Any?, in block: String?) {
            if let list = node as? [Any] {
                for item in list { visit(item, in: block) }
            } else if let object = node as? [String: Any] {
                for (key, value) in object where !aside.contains(key) {
                    if lists.contains(key), let list = value as? [Any] { visitEntries(list, in: block) } else { visit(value, in: block) }
                }
            }
        }
        func visitEntries(_ list: [Any], in block: String?) {
            for case let wrapper as [String: Any] in list {
                for (key, value) in wrapper where !aside.contains(key) {
                    if containers.contains(key) {
                        visit(value, in: block)
                    } else if !entries.contains(key), hasList(value) {
                        visit(value, in: block ?? key)
                    } else if isMusic(value) {
                        found.entries += 1
                        found.blocks[block ?? key, default: 0] += 1
                    }
                }
            }
        }
        visit(root, in: nil)
        return found
    }

    /// Whether a block holds a list of its own, directly or in the block it wraps.
    private static func hasList(_ block: Any) -> Bool {
        guard let block = block as? [String: Any] else { return false }
        if lists.contains(where: { block[$0] is [Any] }) { return true }
        return (block["content"] as? [String: Any])?.values.contains(where: hasList) ?? false
    }

    /// Whether an entry leads to a song, an album, an artist or a playlist. Podcasts, audiobooks and people's own
    /// channels don't count: the parsers skip them on purpose.
    private static func isMusic(_ entry: Any) -> Bool {
        var leads = false, spoken = false
        func scan(_ node: Any) {
            if let list = node as? [Any] {
                for item in list { scan(item) }
            } else if let object = node as? [String: Any] {
                for (key, value) in object where !aside.contains(key) {
                    guard let text = value as? String else { scan(value); continue }
                    switch key {
                    case "videoId", "playlistId":
                        if !text.isEmpty { leads = true }
                    case "browseId":
                        let context = object["browseEndpointContextSupportedConfigs"] as? [String: Any]
                        let page = (context?["browseEndpointContextMusicConfig"] as? [String: Any])?["pageType"] as? String ?? ""
                        if text.hasPrefix("MPED") || text.hasPrefix("MPSP") || ["PODCAST", "AUDIOBOOK", "NON_MUSIC_AUDIO"].contains(where: { page.contains($0) }) {
                            spoken = true
                        } else if !text.isEmpty, !text.hasPrefix("FEmusic"), !page.contains("USER_CHANNEL") {
                            // Not the app's own pages (FEmusic_…) either: tabs and filters.
                            leads = true
                        }
                    case "musicVideoType":
                        if text == "MUSIC_VIDEO_TYPE_PODCAST_EPISODE" { spoken = true }
                    case "text":
                        if text == "Episode" { spoken = true }
                    default:
                        break
                    }
                }
            }
        }
        scan(entry)
        return leads && !spoken
    }

    /// After reading a page: whether it came with content and nothing of it could be read (`read`: how many entries
    /// were). Then, or when only single blocks were skipped, their names go to the log.
    public static func isUnreadable(_ root: [String: Any], read: Int, page: String) -> Bool {
        let found = contents(of: root)
        if read > 0 {
            for (block, count) in found.blocks.sorted(by: { $0.key < $1.key }) where !entries.contains(block) && count >= contentMinimum {
                logOnce("\(page): skipped a block Songless doesn't know: \(block)")
            }
            return false
        }
        guard found.entries >= contentMinimum else { return false }
        logOnce("\(page): \(found.entries) entries, none readable; blocks: \(found.blocks.keys.sorted().prefix(12).joined(separator: ", "))")
        return true
    }

    // MARK: Long playlists

    /// Playlists come about 100 entries a page.
    static let fullPage = 90
    static let missingMinimum = 50
    /// The first page and the first one after it come in different forms. Once both led on, Songless reads both, and a
    /// later page without a next one is the end YouTube gives.
    static let lastUnprovenPage = 2

    /// Whether a playlist that has no next page stopped too early: it ended on page 1 or 2 (`page` counts from 1), that
    /// page was a full one, and a fifth of the songs its header counts (at least 50) are missing. Fewer are normal:
    /// removed and private videos count too.
    public static func endedEarly(page: Int, onPage: Int, loaded: Int, total: Int) -> Bool {
        let missing = total - loaded
        return page <= lastUnprovenPage && onPage >= fullPage && missing >= missingMinimum && missing * 5 >= total
    }

    /// A playlist's last page (`answer`) was read: logs songs that didn't come, and tells the listener (`onChange`)
    /// when the list ended early.
    public static func noteEnd(page: Int, onPage: Int, loaded: Int, total: Int, answer: [String: Any]) {
        guard loaded < total else { return }
        logOnce(endLine(page: page, onPage: onPage, loaded: loaded, total: total, answer: answer))
        if endedEarly(page: page, onPage: onPage, loaded: loaded, total: total) { tell() }
    }

    static func endLine(page: Int, onPage: Int, loaded: Int, total: Int, answer: [String: Any]) -> String {
        let unread = continuations(in: answer)
        return "playlist: \(loaded) of \(total) songs came; ended on page \(page) (\(onPage) songs), "
            + (unread.isEmpty ? "no continuation left" : "continuation not read: \(unread.prefix(4).joined(separator: ", "))")
    }

    /// Where an answer holds something that leads on: the last five keys on the way there, never a value. A first page
    /// always has the one for the suggestions below the list (sectionListRenderer.continuations).
    static func continuations(in answer: [String: Any]) -> [String] {
        var found: Set<String> = []
        var path: [String] = []
        func visit(_ node: Any) -> Bool {
            var any = false
            if let list = node as? [Any] {
                for item in list where visit(item) { any = true }
            } else if let object = node as? [String: Any] {
                for (key, value) in object {
                    // A key that isn't a plain name could be an id.
                    path.append(key.allSatisfy { $0.isASCII && $0.isLetter } ? key : "?")
                    let held = visit(value)
                    // The entry for the next page counts even when its token has a name Songless doesn't know.
                    let here = !held && (key == "continuationItemRenderer" || (isTokenKey(key) && (value as? String)?.isEmpty == false))
                    if here { found.insert(path.suffix(5).joined(separator: ".")) }
                    if held || here { any = true }
                    path.removeLast()
                }
            }
            return any
        }
        _ = visit(answer)
        return found.sorted()
    }

    private static func isTokenKey(_ key: String) -> Bool { key == "token" || key.lowercased().contains("continuation") }

    // MARK: Telling

    /// Tells the listener (`onChange`), once per run: something of YouTube's is missing where the page itself can't say
    /// so, because another service or another page filled it.
    public static func tell() {
        lock.lock()
        let tell = told ? nil : onChange
        if tell != nil { told = true }
        lock.unlock()
        tell?()
    }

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
