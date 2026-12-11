import Foundation
import Observation

/// Playback preferences for the Settings window, persisted in UserDefaults.
/// `PlaybackSystem` applies every change to the `PlayerController` immediately.
@MainActor
@Observable
public final class PlaybackSettings {
    /// Even out loudness between tracks (YouTube Music `loudnessDb`).
    public var normalizeVolume: Bool {
        didSet { defaults.set(normalizeVolume, forKey: Key.normalize); changed() }
    }

    /// Seconds of overlap between tracks, 0 (off) ... 12. Stored clamped.
    public var crossfadeSeconds: Double {
        get { crossfadeStorage }
        set {
            crossfadeStorage = max(Self.crossfadeRange.lowerBound, min(Self.crossfadeRange.upperBound, newValue))
            defaults.set(crossfadeStorage, forKey: Key.crossfade)
            changed()
        }
    }

    /// Preferred output device UID (`AudioOutputDevice.uid`); nil follows the system default.
    /// If the device is missing, playback uses the system default until it comes back.
    public var outputDeviceUID: String? {
        didSet { defaults.set(outputDeviceUID, forKey: Key.outputDevice); changed() }
    }

    /// Keep playing similar music when the queue ends.
    public var autoplay: Bool {
        didSet { defaults.set(autoplay, forKey: Key.autoplay); changed() }
    }

    /// Last sleep-timer duration the user picked, offered as the default next time.
    public var sleepTimerMinutes: Int {
        didSet { defaults.set(sleepTimerMinutes, forKey: Key.sleepMinutes) }
    }

    /// How the crossfade blends (see `CrossfadeCurve`).
    public var crossfadeCurve: CrossfadeCurve {
        didSet { defaults.set(crossfadeCurve.rawValue, forKey: Key.curve); changed() }
    }

    /// Songs of one album play gapless, without a crossfade.
    public var gaplessAlbums: Bool {
        didSet { defaults.set(gaplessAlbums, forKey: Key.gaplessAlbums); changed() }
    }

    /// Fade in and out on play and pause.
    public var fadeOnPause: Bool {
        didSet { defaults.set(fadeOnPause, forKey: Key.fadeOnPause); changed() }
    }

    /// Skip silence at the start and a long quiet end of songs.
    public var skipSilence: Bool {
        didSet { defaults.set(skipSilence, forKey: Key.skipSilence); changed() }
    }

    public var crossfadeStyle: CrossfadeStyle {
        CrossfadeStyle(curve: crossfadeCurve, gaplessAlbums: gaplessAlbums, fadeOnPause: fadeOnPause, skipSilence: skipSilence)
    }

    /// Flow: songs blend into each other like a mix (beats matched, filters, echo) instead of a plain crossfade.
    public var flow: Bool {
        didSet { defaults.set(flow, forKey: Key.flow); changed() }
    }

    /// The transition Flow uses unless a song has its own.
    public var flowDefault: TransitionChoice {
        didSet { defaults.set(try? JSONEncoder().encode(flowDefault), forKey: Key.flowDefault); changed() }
    }

    /// Transitions picked for single songs (how each one goes into whatever comes next), by song id.
    public private(set) var transitions: [String: TransitionChoice] {
        didSet { defaults.set(try? JSONEncoder().encode(transitions), forKey: Key.transitions); changed() }
    }

    public func transition(after trackID: String) -> TransitionChoice? { transitions[trackID] }

    public func setTransition(_ choice: TransitionChoice?, after trackID: String) {
        transitions[trackID] = choice
        if transitions.count > 2000, let first = transitions.keys.first { transitions[first] = nil }
    }

    /// Player volume, 0...1.
    public var volume: Float {
        get { volumeStorage }
        set {
            volumeStorage = max(0, min(1, newValue))
            defaults.set(volumeStorage, forKey: Key.volume)
            changed()
        }
    }

    public static let crossfadeRange: ClosedRange<Double> = 0...12
    public static let sleepTimerPresets = [5, 10, 15, 30, 45, 60, 90, 120]

    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored var onChange: (@MainActor () -> Void)?
    private var crossfadeStorage: Double
    private var volumeStorage: Float

    private enum Key {
        static let normalize = "playback.normalizeVolume"
        static let crossfade = "playback.crossfadeSeconds"
        static let outputDevice = "playback.outputDeviceUID"
        static let autoplay = "playback.autoplay"
        static let sleepMinutes = "playback.sleepTimerMinutes"
        static let volume = "playback.volume"
        static let curve = "playback.crossfadeCurve"
        static let gaplessAlbums = "playback.gaplessAlbums"
        static let fadeOnPause = "playback.fadeOnPause"
        static let skipSilence = "playback.skipSilence"
        static let flow = "playback.flow"
        static let flowDefault = "playback.flowDefault"
        static let transitions = "playback.transitions"
    }

    public init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        normalizeVolume = defaults.object(forKey: Key.normalize) as? Bool ?? true
        crossfadeStorage = max(0, min(12, defaults.object(forKey: Key.crossfade) == nil ? 0 : defaults.double(forKey: Key.crossfade)))
        outputDeviceUID = defaults.string(forKey: Key.outputDevice)
        autoplay = defaults.object(forKey: Key.autoplay) as? Bool ?? true
        sleepTimerMinutes = defaults.object(forKey: Key.sleepMinutes) == nil ? 30 : defaults.integer(forKey: Key.sleepMinutes)
        volumeStorage = max(0, min(1, defaults.object(forKey: Key.volume) == nil ? 0.8 : defaults.float(forKey: Key.volume)))
        crossfadeCurve = defaults.string(forKey: Key.curve).flatMap(CrossfadeCurve.init(rawValue:)) ?? .smooth
        gaplessAlbums = defaults.object(forKey: Key.gaplessAlbums) as? Bool ?? true
        fadeOnPause = defaults.object(forKey: Key.fadeOnPause) as? Bool ?? false
        skipSilence = defaults.object(forKey: Key.skipSilence) as? Bool ?? false
        flow = defaults.object(forKey: Key.flow) as? Bool ?? false
        flowDefault = defaults.data(forKey: Key.flowDefault).flatMap { try? JSONDecoder().decode(TransitionChoice.self, from: $0) } ?? TransitionChoice()
        transitions = defaults.data(forKey: Key.transitions).flatMap { try? JSONDecoder().decode([String: TransitionChoice].self, from: $0) } ?? [:]
    }

    private func changed() { onChange?() }
}
