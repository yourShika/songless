import Foundation

/// Whether another device plays, also while it loads a song it will play: until that one sounds, the device says it isn't
/// playing, exactly as when somebody paused it. A device of today says so (`loading`, hub/PROTOCOL.md), and only that counts:
/// one that stands paused at the next song (the sleep timer's "after this song") doesn't load. From an older app or through an
/// older hub it is guessed: a pause leaves the song as it is, so a device that moved on to another song in the same moment is
/// still playing. Either way for as long as loading may take, at most. Whatever shows or controls another device's playback
/// goes by `plays`: its label and Play/Pause button, the mini player, the device list, where a picked song plays. Windows and
/// Android: `RemotePlaying` in the C# core, the same.
public struct RemotePlaying: Equatable, Sendable {
    public static let longestLoad: TimeInterval = 15

    private struct Seen: Equatable, Sendable {
        var plays: Bool
        var song: String?
        var loadsSince: Date?
        /// Told to pause: a load it said before it heard that is over, until it says something else.
        var paused = false
    }

    private var seen: [String: Seen] = [:]

    public init() {}

    /// What a device says now; `song`: the one it stands at, nil for none; `loading`: whether it loads that one to play it,
    /// nil when it doesn't say (an older app or hub).
    public mutating func see(_ device: String, plays: Bool, song: String?, loading: Bool? = nil, now: Date) {
        let last = seen[device]
        let moved = song != nil && song != last?.song
        let paused = loading == true && last?.paused == true && !moved
        let loads: Date?
        if plays || song == nil {
            loads = nil
        } else if let says = loading {
            loads = says && !paused ? (moved ? now : last?.loadsSince ?? now) : nil
        } else {
            loads = moved && (last?.plays == true || Self.within(last?.loadsSince, now)) ? now : last?.loadsSince
        }
        seen[device] = Seen(plays: plays, song: song, loadsSince: loads, paused: paused)
    }

    /// It was told to pause: what it says next is a pause, whatever song it stands at.
    public mutating func pause(_ device: String) {
        guard let last = seen[device] else { return }
        seen[device] = Seen(plays: false, song: last.song, loadsSince: nil, paused: true)
    }

    public func loads(_ device: String, now: Date) -> Bool { Self.within(seen[device]?.loadsSince, now) }

    /// Whether the device plays: it says so, or it loads its next song.
    public func plays(_ device: String, says: Bool, now: Date) -> Bool { says || loads(device, now: now) }

    /// When the first load seen now is no longer taken for one (then what shows it is told again); nil when none loads.
    public func nextEnd(now: Date) -> Date? {
        seen.values.compactMap(\.loadsSince).filter { Self.within($0, now) }.map { $0.addingTimeInterval(Self.longestLoad) }.min()
    }

    private static func within(_ since: Date?, _ now: Date) -> Bool {
        guard let since else { return false }
        return now.timeIntervalSince(since) < longestLoad
    }
}
