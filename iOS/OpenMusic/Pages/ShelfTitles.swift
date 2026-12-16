import Foundation

/// The services name their rows in English (YouTube Music is asked in English on purpose: Songless reads a few of its
/// English words). The rows Home shows are named in the app's language: the known names have a translation here, and
/// "Similar to …" and "More from …" keep the name in them. Anything else stays as the service wrote it.
/// Windows and Android have the same list (OpenMusic.Core ShelfTitles.cs).
enum ShelfTitles {
    static func localized(_ title: String) -> String {
        if let known = known[title] { return known() }
        for (prefix, text) in withName {
            if title.hasPrefix(prefix), title.count > prefix.count {
                return text(String(title.dropFirst(prefix.count)))
            }
        }
        return title
    }

    private static let known: [String: () -> String] = [
        "Quick picks": { String(localized: "Quick picks", bundle: .app) },
        "Listen again": { String(localized: "Listen again", bundle: .app) },
        "Mixed for you": { String(localized: "Mixed for you", bundle: .app) },
        "Featured playlists for you": { String(localized: "Featured playlists for you", bundle: .app) },
        "Recommended music videos": { String(localized: "Recommended music videos", bundle: .app) },
        "Music videos for you": { String(localized: "Music videos for you", bundle: .app) },
        "Long listening": { String(localized: "Long listening", bundle: .app) },
        "Forgotten favorites": { String(localized: "Forgotten favorites", bundle: .app) },
        "From your library": { String(localized: "From your library", bundle: .app) },
        "Recommended albums": { String(localized: "Recommended albums", bundle: .app) },
        "Albums for you": { String(localized: "Albums for you", bundle: .app) },
        "New releases": { String(localized: "New releases", bundle: .app) },
        "New Releases": { String(localized: "New Releases", bundle: .app) },
        "Charts": { String(localized: "Charts", bundle: .app) },
        "Trending": { String(localized: "Trending", bundle: .app) },
        "Moods & moments": { String(localized: "Moods & moments", bundle: .app) },
        "Covers and remixes": { String(localized: "Covers and remixes", bundle: .app) },
        "Live performances": { String(localized: "Live performances", bundle: .app) },
        "Your favorites": { String(localized: "Your favorites", bundle: .app) },
        "Speed dial": { String(localized: "Speed dial", bundle: .app) },
        "Today's biggest hits": { String(localized: "Today's biggest hits", bundle: .app) },
        "From the community": { String(localized: "From the community", bundle: .app) },
        "Recently Played": { String(localized: "Recently Played", bundle: .app) },
        "Jump Back In": { String(localized: "Jump Back In", bundle: .app) },
        "Your Top Songs": { String(localized: "Your Top Songs", bundle: .app) },
        "Last 4 weeks": { String(localized: "Last 4 weeks", bundle: .app) },
        "Your Playlists": { String(localized: "Your Playlists", bundle: .app) },
        "Your Top Artists": { String(localized: "Your Top Artists", bundle: .app) },
        "Your Albums": { String(localized: "Your Albums", bundle: .app) },
        "Artists You Follow": { String(localized: "Artists You Follow", bundle: .app) },
        "Your Likes": { String(localized: "Your Likes", bundle: .app) },
        "Trending on SoundCloud": { String(localized: "Trending on SoundCloud", bundle: .app) },
    ]

    private static let withName: [(String, (String) -> String)] = [
        ("Similar to ", { String(localized: "Similar to \($0)", bundle: .app) }),
        ("More from ", { String(localized: "More from \($0)", bundle: .app) }),
        ("Popular in ", { String(localized: "Popular in \($0)", bundle: .app) }),
    ]
}
