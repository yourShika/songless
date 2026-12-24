import Foundation
import OpenMusicCore

/// Why SoundCloud can't play a song on this iPhone at all (not a network hiccup). Remembered a week per track (a day when it is
/// gone), so the next play goes straight to the song's YouTube Music copy without asking SoundCloud again.
public struct SoundCloudUnavailable: LocalizedError, FinalLoadFailure, Sendable, Equatable {
    public enum Reason: String, Sendable {
        /// Only DRM-encrypted streams (label uploads, `cbc-`/`ctr-encrypted-hls`): SoundCloud's own apps hold the keys.
        case protected
        /// `policy` BLOCK: not available in this country.
        case blocked
        /// Gone (the track answers 404), or none of its streams answer.
        case missing

        /// A week: labels change their minds, and a song SoundCloud plays again should play from SoundCloud again. Streams that
        /// don't answer may be there the next day.
        var lifetime: TimeInterval { self == .missing ? 24 * 3600 : 7 * 24 * 3600 }
    }

    public let reason: Reason

    public init(_ reason: Reason) { self.reason = reason }

    public var errorDescription: String? {
        switch reason {
        case .protected: String(localized: "Protected on SoundCloud.", bundle: .app)
        case .blocked: String(localized: "Not available on SoundCloud in your country.", bundle: .app)
        case .missing: String(localized: "SoundCloud can't play this song.", bundle: .app)
        }
    }

    /// What the listener reads when no YouTube Music copy was found either.
    public var noCopyDescription: String {
        switch reason {
        case .protected: String(localized: "Protected on SoundCloud, no copy found elsewhere.", bundle: .app)
        case .blocked: String(localized: "Not available on SoundCloud in your country, no copy found elsewhere.", bundle: .app)
        case .missing: String(localized: "SoundCloud can't play this song, no copy found elsewhere.", bundle: .app)
        }
    }

    /// What is known without asking SoundCloud: remembered from an earlier try, or told by the track's listing
    /// (only encrypted streams, `policy` BLOCK). Nil for other services' songs.
    public static func known(for track: Track) -> SoundCloudUnavailable? {
        guard track.provider == .soundcloud else { return nil }
        if let remembered = remembered(track.providerID) { return remembered }
        if track.isProtected { return SoundCloudUnavailable(.protected) }
        if track.extra[SCMap.policyKey] == "BLOCK" { return SoundCloudUnavailable(.blocked) }
        return nil
    }

    // MARK: Memory

    /// Track id → "<reason> <unix time>", in UserDefaults.
    private static let key = "soundcloud.unplayable"
    private static let lock = NSLock()

    static func remembered(_ trackID: String, now: Date = Date()) -> SoundCloudUnavailable? {
        lock.lock(); defer { lock.unlock() }
        return (UserDefaults.standard.dictionary(forKey: key) as? [String: String])?[trackID].flatMap { reason(in: $0, now: now) }.map(Self.init)
    }

    /// The reason in an entry that still counts.
    private static func reason(in entry: String, now: Date) -> Reason? {
        let parts = entry.split(separator: " ")
        guard parts.count == 2, let reason = Reason(rawValue: String(parts[0])), let time = TimeInterval(parts[1]),
              now.timeIntervalSince1970 - time < reason.lifetime else { return nil }
        return reason
    }

    /// The listener taps the song: SoundCloud is asked again.
    static func forget(_ trackID: String) {
        lock.lock(); defer { lock.unlock() }
        guard var all = UserDefaults.standard.dictionary(forKey: key) as? [String: String], all.removeValue(forKey: trackID) != nil else { return }
        UserDefaults.standard.set(all, forKey: key)
    }

    static func remember(_ reason: Reason, for trackID: String, now: Date = Date()) {
        lock.lock(); defer { lock.unlock() }
        var all = (UserDefaults.standard.dictionary(forKey: key) as? [String: String]) ?? [:]
        all[trackID] = "\(reason.rawValue) \(Int(now.timeIntervalSince1970))"
        if all.count > 500 {
            // Expired ones first; past that the list only grows by songs tried, so dropping any is harmless.
            all = all.filter { self.reason(in: $0.value, now: now) != nil }
            while all.count > 500, let any = all.keys.first { all.removeValue(forKey: any) }
        }
        UserDefaults.standard.set(all, forKey: key)
    }
}
