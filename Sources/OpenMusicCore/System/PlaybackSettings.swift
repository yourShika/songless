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
        didSet { defaults.set(gaplessAlbums, forKey: Key.gaplessAlbums); changed(flow: true) }
    }

    /// Fade in and out on play and pause.
    public var fadeOnPause: Bool {
        didSet { defaults.set(fadeOnPause, forKey: Key.fadeOnPause); changed() }
    }

    /// Skip silence at the start and a long quiet end of songs.
    public var skipSilence: Bool {
        didSet { defaults.set(skipSilence, forKey: Key.skipSilence); changed(flow: true) }
    }

    /// Next blends into the next song when it is ready, instead of cutting to it.
    public var softNext: Bool {
        didSet { defaults.set(softNext, forKey: Key.softNext); changed() }
    }

    public var crossfadeStyle: CrossfadeStyle {
        CrossfadeStyle(curve: crossfadeCurve, gaplessAlbums: gaplessAlbums, fadeOnPause: fadeOnPause, skipSilence: skipSilence)
    }

    /// Flow: songs blend into each other like a mix (beats matched, filters, echo) instead of a plain crossfade.
    public var flow: Bool {
        didSet { defaults.set(flow, forKey: Key.flow); changed(flow: true) }
    }

    /// Marks on the progress bar where Flow's transition into the next song starts and ends.
    public var flowMarker: Bool {
        didSet { defaults.set(flowMarker, forKey: Key.flowMarker); changed() }
    }

    /// The transition Flow uses unless a song has its own.
    public var flowDefault: TransitionChoice {
        didSet { defaults.set(try? JSONEncoder().encode(flowDefault), forKey: Key.flowDefault); changed(flow: true) }
    }

    /// Flow Classic or Flow Experimental. Each keeps its own settings: `flowDefault` is Classic's.
    public var flowVersion: FlowVersion {
        didSet { defaults.set(flowVersion.rawValue, forKey: Key.flowVersion); changed(flow: true) }
    }

    /// What Flow Experimental is to do (a key for each part, as the backup has them).
    public var flowTaste: FlowTaste {
        didSet {
            defaults.set(flowTaste.character.rawValue, forKey: Key.flowCharacter)
            defaults.set(flowTaste.length.rawValue, forKey: Key.flowLength)
            defaults.set(flowTaste.intensity, forKey: Key.flowIntensity)
            defaults.set(flowTaste.bassHandover, forKey: Key.flowBassHandover)
            defaults.set(flowTaste.protectVocals, forKey: Key.flowProtectVocals)
            defaults.set(flowTaste.harmony, forKey: Key.flowHarmony)
            defaults.set(flowTaste.evenLoudness, forKey: Key.flowEvenLoudness)
            defaults.set(flowTaste.naturalOutros, forKey: Key.flowNaturalOutros)
            changed(flow: true)
        }
    }

    /// What the planner is given for a transition (`FlowPlanner.plan`): nil for Flow Classic.
    public func taste(for choice: TransitionChoice) -> FlowTaste? { FlowTaste.used(for: choice, version: flowVersion, taste: flowTaste) }

    /// Transitions picked for single songs (how each one goes into whatever comes next), by song id.
    public private(set) var transitions: [String: TransitionChoice] {
        didSet { defaults.set(try? JSONEncoder().encode(transitions), forKey: Key.transitions); changed(flow: true) }
    }

    public func transition(after trackID: String) -> TransitionChoice? { transitions[trackID] }

    /// Past 2000 one set pushes out the oldest other one; a reset pushes out nothing (the hub's ledger tells the two
    /// apart that way, also over the cap, where a restored backup can leave the list).
    public func setTransition(_ choice: TransitionChoice?, after trackID: String) {
        transitions[trackID] = choice
        if choice != nil, transitions.count > 2000, let first = transitions.keys.first(where: { $0 != trackID }) {
            transitions[first] = nil
        }
    }

    /// Transitions made in the editor for one pair of songs (this one into that one), by "a>b".
    public private(set) var pairTransitions: [String: TransitionChoice] {
        didSet { defaults.set(try? JSONEncoder().encode(pairTransitions), forKey: Key.pairTransitions); changed(flow: true) }
    }

    public static func pairKey(_ a: String, _ b: String) -> String { a + ">" + b }

    public func transition(from a: String, to b: String) -> TransitionChoice? { pairTransitions[Self.pairKey(a, b)] }

    /// Past 5000 one set pushes out the oldest other one; a reset pushes out nothing (as `setTransition(_:after:)`).
    public func setTransition(_ choice: TransitionChoice?, from a: String, to b: String) {
        let key = Self.pairKey(a, b)
        pairTransitions[key] = choice
        if choice != nil, pairTransitions.count > 5000, let first = pairTransitions.keys.first(where: { $0 != key }) {
            pairTransitions[first] = nil
        }
    }

    /// Sets several transitions at once, by song id and by pair key (`pairKey`); nil resets one. One save each (another
    /// device's through the hub). Past the caps the oldest others go first, as in `setTransition`, and only to make room:
    /// a list a restored backup left over the cap doesn't shrink here.
    public func setTransitions(songs: [String: TransitionChoice?], pairs: [String: TransitionChoice?]) {
        if !songs.isEmpty {
            let merged = Self.merged(transitions, songs, cap: 2000)
            if merged != transitions { transitions = merged }
        }
        if !pairs.isEmpty {
            let merged = Self.merged(pairTransitions, pairs, cap: 5000)
            if merged != pairTransitions { pairTransitions = merged }
        }
    }

    private static func merged(_ base: [String: TransitionChoice], _ changes: [String: TransitionChoice?],
                               cap: Int) -> [String: TransitionChoice] {
        var all = base
        for (key, choice) in changes { all[key] = choice }
        while all.count > max(cap, base.count), let first = all.keys.first(where: { changes.index(forKey: $0) == nil }) ?? all.keys.first {
            all[first] = nil
        }
        return all
    }

    /// Whether a song has an edited transition into any other.
    public func hasPairTransition(from a: String) -> Bool {
        let prefix = a + ">"
        return pairTransitions.keys.contains { $0.hasPrefix(prefix) }
    }

    /// Playlists (and albums) played in Flow: their songs blend like a mix even with Flow off for everything else.
    public private(set) var flowPlaylists: Set<String> {
        didSet { defaults.set(Array(flowPlaylists), forKey: Key.flowPlaylists); changed(flow: true) }
    }

    /// The key a playlist is kept under: its service and id.
    public static func playlistKey(_ context: PlaybackContext) -> String? {
        guard let id = context.id else { return nil }
        return (context.provider?.rawValue ?? "") + "|" + id
    }

    public func isFlowOn(_ context: PlaybackContext?) -> Bool {
        guard let context, let key = Self.playlistKey(context) else { return false }
        return flowPlaylists.contains(key)
    }

    public func setFlow(_ on: Bool, for context: PlaybackContext) {
        guard let key = Self.playlistKey(context) else { return }
        if on { flowPlaylists.insert(key) } else { flowPlaylists.remove(key) }
    }

    /// The transition from `a` into `b`: the one edited for the pair, the one picked for `a`, else the default when
    /// Flow is on (everywhere, or for the playlist that plays); Flow Experimental has none to pick, it is left to it. Only a
    /// pair has places.
    public func resolvedTransition(from a: String, to b: String?, in context: PlaybackContext?) -> TransitionChoice? {
        if let b, let pair = transition(from: a, to: b) { return pair }
        if let own = transition(after: a) { return own.withoutPlaces() }
        return flow || isFlowOn(context) ? FlowTaste.defaultChoice(version: flowVersion, classic: flowDefault).withoutPlaces() : nil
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
    /// After `onChange`: what a transition is planned with changed (Flow, its version and settings, the transitions kept).
    @ObservationIgnored var onFlowChange: (@MainActor () -> Void)?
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
        static let softNext = "playback.softNext"
        static let flowMarker = "playback.flowMarker"
        static let flow = "playback.flow"
        static let flowDefault = "playback.flowDefault"
        static let flowVersion = "playback.flowVersion"
        static let flowCharacter = "playback.flowCharacter"
        static let flowLength = "playback.flowLength"
        static let flowIntensity = "playback.flowIntensity"
        static let flowBassHandover = "playback.flowBassHandover"
        static let flowProtectVocals = "playback.flowProtectVocals"
        static let flowHarmony = "playback.flowHarmony"
        static let flowEvenLoudness = "playback.flowEvenLoudness"
        static let flowNaturalOutros = "playback.flowNaturalOutros"
        static let transitions = "playback.transitions"
        static let pairTransitions = "playback.pairTransitions"
        static let flowPlaylists = "playback.flowPlaylists"
    }

    public init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        let s = Stored(defaults)
        normalizeVolume = s.normalizeVolume
        crossfadeStorage = s.crossfadeSeconds
        outputDeviceUID = s.outputDeviceUID
        autoplay = s.autoplay
        sleepTimerMinutes = s.sleepTimerMinutes
        volumeStorage = s.volume
        crossfadeCurve = s.crossfadeCurve
        gaplessAlbums = s.gaplessAlbums
        fadeOnPause = s.fadeOnPause
        skipSilence = s.skipSilence
        softNext = s.softNext
        flowMarker = s.flowMarker
        flow = s.flow
        flowDefault = s.flowDefault
        flowVersion = s.flowVersion
        flowTaste = s.flowTaste
        transitions = s.transitions
        pairTransitions = s.pairTransitions
        flowPlaylists = s.flowPlaylists
    }

    /// Reads every value again from UserDefaults (a restored backup wrote them there). Each one that changed reaches
    /// the player as a change made in Settings does.
    public func reload() {
        let s = Stored(defaults)
        if normalizeVolume != s.normalizeVolume { normalizeVolume = s.normalizeVolume }
        if crossfadeStorage != s.crossfadeSeconds { crossfadeSeconds = s.crossfadeSeconds }
        if outputDeviceUID != s.outputDeviceUID { outputDeviceUID = s.outputDeviceUID }
        if autoplay != s.autoplay { autoplay = s.autoplay }
        if sleepTimerMinutes != s.sleepTimerMinutes { sleepTimerMinutes = s.sleepTimerMinutes }
        if volumeStorage != s.volume { volume = s.volume }
        if crossfadeCurve != s.crossfadeCurve { crossfadeCurve = s.crossfadeCurve }
        if gaplessAlbums != s.gaplessAlbums { gaplessAlbums = s.gaplessAlbums }
        if fadeOnPause != s.fadeOnPause { fadeOnPause = s.fadeOnPause }
        if skipSilence != s.skipSilence { skipSilence = s.skipSilence }
        if softNext != s.softNext { softNext = s.softNext }
        if flowMarker != s.flowMarker { flowMarker = s.flowMarker }
        if flow != s.flow { flow = s.flow }
        if flowDefault != s.flowDefault { flowDefault = s.flowDefault }
        if flowVersion != s.flowVersion { flowVersion = s.flowVersion }
        if flowTaste != s.flowTaste { flowTaste = s.flowTaste }
        if transitions != s.transitions { transitions = s.transitions }
        if pairTransitions != s.pairTransitions { pairTransitions = s.pairTransitions }
        if flowPlaylists != s.flowPlaylists { flowPlaylists = s.flowPlaylists }
    }

    /// What UserDefaults holds, with the defaults for what it doesn't.
    @MainActor
    private struct Stored {
        var normalizeVolume: Bool
        var crossfadeSeconds: Double
        var outputDeviceUID: String?
        var autoplay: Bool
        var sleepTimerMinutes: Int
        var volume: Float
        var crossfadeCurve: CrossfadeCurve
        var gaplessAlbums: Bool
        var fadeOnPause: Bool
        var skipSilence: Bool
        var softNext: Bool
        var flowMarker: Bool
        var flow: Bool
        var flowDefault: TransitionChoice
        var flowVersion: FlowVersion
        var flowTaste: FlowTaste
        var transitions: [String: TransitionChoice]
        var pairTransitions: [String: TransitionChoice]
        var flowPlaylists: Set<String>

        init(_ defaults: UserDefaults) {
            normalizeVolume = defaults.object(forKey: Key.normalize) as? Bool ?? true
            crossfadeSeconds = max(0, min(12, defaults.object(forKey: Key.crossfade) == nil ? 0 : defaults.double(forKey: Key.crossfade)))
            outputDeviceUID = defaults.string(forKey: Key.outputDevice)
            autoplay = defaults.object(forKey: Key.autoplay) as? Bool ?? true
            sleepTimerMinutes = defaults.object(forKey: Key.sleepMinutes) == nil ? 30 : defaults.integer(forKey: Key.sleepMinutes)
            volume = max(0, min(1, defaults.object(forKey: Key.volume) == nil ? 0.8 : defaults.float(forKey: Key.volume)))
            crossfadeCurve = defaults.string(forKey: Key.curve).flatMap(CrossfadeCurve.init(rawValue:)) ?? .smooth
            gaplessAlbums = defaults.object(forKey: Key.gaplessAlbums) as? Bool ?? true
            fadeOnPause = defaults.object(forKey: Key.fadeOnPause) as? Bool ?? false
            skipSilence = defaults.object(forKey: Key.skipSilence) as? Bool ?? false
            softNext = defaults.object(forKey: Key.softNext) as? Bool ?? false
            flowMarker = defaults.object(forKey: Key.flowMarker) as? Bool ?? true
            flow = defaults.object(forKey: Key.flow) as? Bool ?? false
            flowDefault = defaults.data(forKey: Key.flowDefault).flatMap { try? JSONDecoder().decode(TransitionChoice.self, from: $0) }?.asDefault() ?? TransitionChoice()
            // A word of a newer version (a backup's) is the first one, never an error.
            flowVersion = defaults.string(forKey: Key.flowVersion).flatMap(FlowVersion.init(rawValue:)) ?? .classic
            func on(_ key: String) -> Bool { defaults.object(forKey: key) as? Bool ?? true }
            flowTaste = FlowTaste(character: defaults.string(forKey: Key.flowCharacter).flatMap(FlowCharacter.init(rawValue:)) ?? .natural,
                                  length: defaults.string(forKey: Key.flowLength).flatMap(FlowLength.init(rawValue:)) ?? .automatic,
                                  intensity: defaults.object(forKey: Key.flowIntensity) == nil ? FlowTaste.defaultIntensity : defaults.integer(forKey: Key.flowIntensity),
                                  bassHandover: on(Key.flowBassHandover), protectVocals: on(Key.flowProtectVocals), harmony: on(Key.flowHarmony),
                                  evenLoudness: on(Key.flowEvenLoudness), naturalOutros: on(Key.flowNaturalOutros))
            transitions = defaults.data(forKey: Key.transitions).flatMap { try? JSONDecoder().decode([String: TransitionChoice].self, from: $0) } ?? [:]
            pairTransitions = defaults.data(forKey: Key.pairTransitions).flatMap { try? JSONDecoder().decode([String: TransitionChoice].self, from: $0) } ?? [:]
            flowPlaylists = Set(defaults.stringArray(forKey: Key.flowPlaylists) ?? [])
        }
    }

    /// `flow`: what Flow plans a transition with.
    private func changed(flow: Bool = false) {
        onChange?()
        if flow { onFlowChange?() }
    }
}
