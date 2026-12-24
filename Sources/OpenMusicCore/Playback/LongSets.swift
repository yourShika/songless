import Foundation

/// Long sets and mixes pick up where they were left: a song of at least `longSetSeconds`, left in the middle for something
/// else, starts at that spot when it's played again. Played to the end, or started over by hand (Previous on it), it starts
/// from the beginning again. A place the listener chose in it for a transition goes before its spot (`entersAtPlace`). The
/// spots travel in the saved queue (`PlayerSnapshot.longSpots`). LongSets.cs on Windows and Android.
extension PlayerController {
    public nonisolated static let longSetSeconds: TimeInterval = 20 * 60
    /// Less than this from the start or the end isn't worth a spot.
    private nonisolated static let longSpotMargin: TimeInterval = 60
    private nonisolated static let longSpotsKept = 50

    /// By song (`longSpotKey`).
    public var longSpots: [String: TimeInterval] { Dictionary(longSpotOrder.map { ($0.key, $0.at) }, uniquingKeysWith: { _, b in b }) }

    nonisolated static func longSpotKey(_ track: Track) -> String {
        "\(track.provider.rawValue):\(track.extra["substituteFor"] ?? track.id)"
    }

    /// A tick of the song playing now (and a restored queue's position).
    func followLongSet(_ at: TimeInterval) {
        guard let entry = currentEntry, let length = duration ?? entry.track.duration, length >= Self.longSetSeconds else {
            longNow = nil
            return
        }
        longNow = (Self.longSpotKey(entry.track), at, length)
    }

    /// Another song starts: the long one before keeps its spot, and a long one coming back starts at its own.
    func longSetStart(_ next: Track, _ startAt: TimeInterval) -> TimeInterval {
        let key = Self.longSpotKey(next)
        if let was = longNow {
            longNow = nil
            // The same set again from its start (Repeat One): the listener wants the beginning.
            if was.key == key, startAt <= 0 {
                forgetLongSpot(key)
            } else if was.at >= Self.longSpotMargin, was.at < was.length - Self.longSpotMargin {
                keepLongSpot(was.key, at: was.at)
            } else {
                forgetLongSpot(was.key)
            }
            if was.key == key { return startAt }
        }
        // A transition went into it already, at the place chosen for it: it plays on from there.
        if startAt <= 0, activeEngine?.handedOffTrackID == next.id { return startAt }
        guard startAt <= 0, let spot = longSpotOrder.last(where: { $0.key == key }) else { return startAt }
        return spot.at
    }

    /// The song starts at a spot of its own when it comes next (not the long one playing now, which starts over):
    /// the engine doesn't prepare it, as a crossfade or Flow would go into its beginning (audit 2026-12-20, BUG-20).
    /// Unless a transition goes into it at a place the listener chose.
    func startsWhereLeft(_ next: Track) -> Bool {
        hasSpot(next) && !(currentEntry.map { entersAtPlace?($0.track, next) == true } ?? false)
    }

    func hasSpot(_ next: Track) -> Bool {
        let key = Self.longSpotKey(next)
        return longNow?.key != key && longSpotOrder.contains { $0.key == key }
    }

    /// Played to its end: the next time from the beginning.
    func longSetFinished() {
        guard let was = longNow else { return }
        longNow = nil
        forgetLongSpot(was.key)
    }

    func restoreLongSpots(_ spots: [String: TimeInterval]?) {
        longSpotOrder = []
        for (key, at) in (spots ?? [:]).sorted(by: { $0.key < $1.key }) where at > 0 && at.isFinite { keepLongSpot(key, at: at) }
    }

    private func keepLongSpot(_ key: String, at: TimeInterval) {
        forgetLongSpot(key)
        longSpotOrder.append((key, (at * 10).rounded() / 10))
        if longSpotOrder.count > Self.longSpotsKept { longSpotOrder.removeFirst(longSpotOrder.count - Self.longSpotsKept) }
    }

    private func forgetLongSpot(_ key: String) {
        longSpotOrder.removeAll { $0.key == key }
    }

    /// The song is to start from its beginning (Continue Listening): a long set forgets where it was left.
    public func forgetWhereLeft(_ track: Track) {
        forgetLongSpot(Self.longSpotKey(track))
    }
}
