import Foundation

/// Why a cover didn't come.
public enum ArtworkFailure: String, Sendable, Codable {
    /// The server has no such picture (404, 410): it isn't asked for it again.
    case missing
    /// Something came that is no picture: another size may be fine.
    case broken
    /// No connection, a timeout, a busy server: it may work in a moment.
    case passing

    public init(status: Int) { self = status == 404 || status == 410 ? .missing : .passing }
}

/// What to ask for next while a cover doesn't come: another size when the one picked doesn't exist or isn't a picture, the
/// same one after a growing wait when the failure may pass, and the other sizes once at the very end. Then it's over, until
/// the network comes back or the cover is wanted anew. The C# twin is windows/src/OpenMusic.Core/Support/ArtworkPlan.cs; both
/// run the cases in Tests/SonglessLogicTests/Fixtures/artwork-plan.json.
public struct ArtworkPlan: Sendable {
    /// Seconds before each new try.
    public static let waits: [TimeInterval] = [1, 3, 10, 30]

    private var left: [URL]
    private var broken: Set<URL> = []
    private var tries = 0
    private var isLast = false

    /// The address to ask for; nil: it's over.
    public private(set) var next: URL?
    /// Seconds to wait before asking.
    public private(set) var wait: TimeInterval = 0
    /// None of its sizes exists: nothing to ask for ever again.
    public var isHopeless: Bool { left.isEmpty }

    /// - Parameter addresses: the size picked, then the others, best first (`ArtworkSizes.order`).
    public init(_ addresses: [URL]) {
        left = addresses
        next = addresses.first
    }

    public mutating func failed(_ failure: ArtworkFailure) {
        guard let asked = next, var at = left.firstIndex(of: asked) else { return }
        wait = 0
        if failure == .passing, !isLast, tries < Self.waits.count {
            wait = Self.waits[tries]
            tries += 1
            return
        }
        switch failure {
        case .missing: left.remove(at: at)
        case .broken:
            broken.insert(asked)
            at += 1
        case .passing:
            isLast = true
            at += 1
        }
        next = left[at...].first { !broken.contains($0) }
    }

    /// The network is back, or the cover is wanted anew: from the start, without what doesn't exist.
    public mutating func startOver() {
        broken = []
        (tries, isLast, wait) = (0, false, 0)
        next = left.first
    }
}

/// The other sizes of a cover. YouTube offers its thumbnails by name without saying which of them exist: many videos have no
/// `sddefault`, the one a large player asks for.
public enum ArtworkSizes {
    /// More than this many aren't tried.
    public static let most = 4

    /// `asked`, then what comes closest: the next larger ones, then the smaller ones, largest first. `given` are the
    /// artwork's own sizes; without them the ones its server is known to have by name.
    public static func order(_ asked: URL, given: [ArtworkImage]? = nil) -> [URL] {
        let others = given.flatMap { $0.count > 1 && $0.contains { $0.url == asked } ? $0 : nil } ?? named(asked)
        let width = others.first { $0.url == asked }?.width ?? 0
        let web = others.filter { $0.url != asked && ["http", "https"].contains($0.url.scheme?.lowercased()) }
        let larger = web.filter { ($0.width ?? 0) > width }.sorted { ($0.width ?? 0) < ($1.width ?? 0) }
        let smaller = web.filter { ($0.width ?? 0) <= width }.sorted { ($0.width ?? 0) > ($1.width ?? 0) }
        var seen: Set<URL> = []
        return Array(([asked] + (larger + smaller).map(\.url)).filter { seen.insert($0).inserted }.prefix(most))
    }

    private static let googleSizes = [60, 120, 226, 544, 1080]
    private static let videoSizes = [("mqdefault", 320), ("hqdefault", 480), ("sddefault", 640)]
    private static let cloudSizes = [("t67x67", 67), ("large", 100), ("t300x300", 300), ("t500x500", 500)]

    /// The sizes a server keeps under names that follow from one another, the asked one with its width.
    private static func named(_ asked: URL) -> [ArtworkImage] {
        let text = asked.absoluteString
        guard let host = asked.host else { return [] }
        func isOn(_ domain: String) -> Bool { host == domain || host.hasSuffix("." + domain) }
        func image(_ address: String, _ width: Int) -> ArtworkImage? { URL(string: address).map { ArtworkImage(url: $0, width: width) } }
        if isOn("ytimg.com"), let video = text.wholeMatch(of: /(https?:\/\/[^\/]+)\/vi(?:_webp)?\/([^\/?]+)\/([a-z0-9]+)\..*/) {
            // The large ones not every video has: only ever asked for by name.
            let large = ["maxresdefault", "hq720"].contains(String(video.3)) ? [ArtworkImage(url: asked, width: 1280)] : []
            return large + videoSizes.compactMap { image("\(video.1)/vi/\(video.2)/\($0.0).jpg", $0.1) }
        }
        if isOn("googleusercontent.com") || isOn("ggpht.com") {
            if let google = text.wholeMatch(of: /([^=]+)=w([0-9]{1,5})-h[0-9]{1,5}((?:-[^=\/?]*)?)/), let width = Int(google.2) {
                return [ArtworkImage(url: asked, width: width)] + googleSizes.filter { $0 != width }.compactMap { image("\(google.1)=w\($0)-h\($0)\(google.3)", $0) }
            }
            if let google = text.wholeMatch(of: /([^=]+)=s([0-9]{1,5})((?:-[^=\/?]*)?)/), let width = Int(google.2) {
                return [ArtworkImage(url: asked, width: width)] + googleSizes.filter { $0 != width }.compactMap { image("\(google.1)=s\($0)\(google.3)", $0) }
            }
        }
        if isOn("sndcdn.com"), let cloud = text.wholeMatch(of: /(.+)-(?:t67x67|large|t300x300|t500x500|crop|original)\.([a-z]+)/) {
            return cloudSizes.compactMap { image("\(cloud.1)-\($0.0).\(cloud.2)", $0.1) }
        }
        return []
    }
}
