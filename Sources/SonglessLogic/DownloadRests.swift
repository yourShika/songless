import Foundation

/// Songs that couldn't be saved because of the song itself (no copy, removed, age-restricted). What downloads of its own
/// accord (Download Liked Songs, Keep Downloaded, Smart Downloads) leaves them alone for a day, then three days, then a week
/// each time: asked for again at every start, a few dozen of them used up what YouTube answers in ten minutes. A download the
/// listener asks for never waits. Windows and Android: DownloadRests.cs, with the same cases in `download-rests.json`.
public struct DownloadRests: Codable, Equatable, Sendable {
    /// How long a song rests after its first, second and every further failure, in seconds.
    public static let steps: [Double] = [86_400, 3 * 86_400, 7 * 86_400]
    /// How long after its rest a song's failures still count.
    public static let remembered: Double = 30 * 86_400

    public struct Rest: Codable, Equatable, Sendable {
        /// Failures in a row.
        public var times: Int
        /// Unix seconds.
        public var until: Double
        /// What was said about the song.
        public var why: String?

        var length: Double { DownloadRests.steps[min(max(times, 1), DownloadRests.steps.count) - 1] }
    }

    /// By `key`.
    public private(set) var songs: [String: Rest] = [:]

    public init() {}

    /// A song with the copy the listener chose for it: another choice is another try, so it doesn't rest.
    static func key(_ song: String, _ version: String?) -> String { version.map { song + "|" + $0 } ?? song }

    /// The song of a `key`.
    static func song(of key: String) -> String { key.firstIndex(of: "|").map { String(key[..<$0]) } ?? key }

    /// It can't be saved now; its rest begins, longer than the last one.
    public mutating func failed(_ song: String, version: String?, why: String? = nil, now: Double) {
        songs = songs.filter { $0.value.until + Self.remembered >= now }
        var rest = Rest(times: min(max(songs[Self.key(song, version)]?.times ?? 0, 0), Self.steps.count - 1) + 1, until: 0, why: why)
        rest.until = now + rest.length
        songs[Self.key(song, version)] = rest
    }

    /// It was saved, or the listener asked for it: as if it had never failed. Returns whether that changed anything.
    @discardableResult
    public mutating func forget(_ song: String) -> Bool {
        let gone = songs.keys.filter { Self.song(of: $0) == song }
        for key in gone { songs[key] = nil }
        return !gone.isEmpty
    }

    /// Its rest, while it lasts. One further ahead than it can be (the clock was set back) doesn't count.
    public func resting(_ song: String, version: String?, now: Double) -> Rest? {
        guard let rest = songs[Self.key(song, version)], rest.until > now, rest.until <= now + rest.length else { return nil }
        return rest
    }

    /// It failed with another copy than this one, and not with this one.
    public func hasNewVersion(_ song: String, version: String?) -> Bool {
        songs[Self.key(song, version)] == nil && songs.keys.contains { Self.song(of: $0) == song }
    }

    /// The ids of all songs that rest now. `version`: the copy chosen for a song.
    public func restingIDs(version: (String) -> String?, now: Double) -> Set<String> {
        Set(songs.keys.map(Self.song(of:)).filter { resting($0, version: version($0), now: now) != nil })
    }

    /// Whether what a service said about a song that can't be played (`ProviderError.unplayable`) will still be so tomorrow.
    /// Songless's own reasons will (no copy, only a preview, only in pieces). YouTube's clients' answers ("IOS: …") only when
    /// they refuse the song: the same failure also carries timeouts and servers in trouble.
    public static func isLasting(_ reason: String) -> Bool {
        if YouTubeBotCheck.isBotCheck(reason) || reason.localizedCaseInsensitiveContains("try again later") { return false }
        return YouTubeRefusal(message: reason) != nil || reason.contains("in your country") || reason.range(of: "(^|[ (])[A-Z][A-Z_]+: ", options: .regularExpression) == nil
    }
}
