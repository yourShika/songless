import Foundation

// Which Flow plays, and what the listener wants of Flow Experimental. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowTaste.cs.

/// Which Flow plans the transitions.
public enum FlowVersion: String, Codable, CaseIterable, Sendable, Hashable {
    case classic, experimental
}

/// How much Flow Experimental may be heard at work.
public enum FlowCharacter: String, Codable, CaseIterable, Sendable, Hashable {
    case natural, balanced, creative
}

/// About how long Flow Experimental's transitions are.
public enum FlowLength: String, Codable, CaseIterable, Sendable, Hashable {
    case automatic, short, medium, long
}

/// What the listener picked for Flow Experimental (Settings › Transitions). Read when a transition is planned: one that
/// plays keeps what it was planned with.
public struct FlowTaste: Codable, Sendable, Hashable {
    public static let defaultIntensity = 40

    public var character = FlowCharacter.natural
    public var length = FlowLength.automatic
    /// 0...100: how far the bands are handed over apart from each other, and how much room there is. 0: volume only.
    public var intensity = FlowTaste.defaultIntensity {
        didSet { intensity = Self.clamped(intensity) }
    }
    /// One bass at a time.
    public var bassHandover = true
    public var protectVocals = true
    public var harmony = true
    public var evenLoudness = true
    public var naturalOutros = true

    public init(character: FlowCharacter = .natural, length: FlowLength = .automatic, intensity: Int = FlowTaste.defaultIntensity,
                bassHandover: Bool = true, protectVocals: Bool = true, harmony: Bool = true, evenLoudness: Bool = true, naturalOutros: Bool = true) {
        self.character = character
        self.length = length
        self.intensity = Self.clamped(intensity)
        self.bassHandover = bassHandover
        self.protectVocals = protectVocals
        self.harmony = harmony
        self.evenLoudness = evenLoudness
        self.naturalOutros = naturalOutros
    }

    public static func clamped(_ intensity: Int) -> Int { max(0, min(100, intensity)) }

    private enum CodingKeys: String, CodingKey { case character, length, intensity, bassHandover, protectVocals, harmony, evenLoudness, naturalOutros }

    /// A word of a newer version, or a missing field, is the first value: one setting must not take the others with it.
    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        func value<T: Decodable>(_ key: CodingKeys, _ missing: T) -> T { (try? c.decodeIfPresent(T.self, forKey: key)) ?? missing }
        // Another number is the nearest one (held first: a huge one is no Int).
        let intensity = Int(max(0, min(100, value(.intensity, Double(Self.defaultIntensity)).rounded())))
        self.init(character: value(.character, .natural), length: value(.length, .automatic), intensity: intensity,
                  bassHandover: value(.bassHandover, true), protectVocals: value(.protectVocals, true), harmony: value(.harmony, true),
                  evenLoudness: value(.evenLoudness, true), naturalOutros: value(.naturalOutros, true))
    }

    /// What the planner is given for a transition (`FlowPlanner.plan`): nil for Flow Classic. `version` is the one in
    /// Settings; songs kept with the other Flow in the editor play as they were heard there. One moved or given a length
    /// without a word on which Flow is from before there were two: it was tuned by hand on Flow Classic's plan, and the
    /// other one's begins elsewhere.
    public static func used(for choice: TransitionChoice, version: FlowVersion, taste: FlowTaste) -> FlowTaste? {
        let before = choice.blend == nil && (choice.outShift != 0 || choice.inShift != 0 || !choice.isAutomaticLength || choice.hasPlace || choice.hasTempo)
        return (choice.version ?? (before ? .classic : version)) == .experimental ? taste : nil
    }

    /// The transition of songs nothing is kept for. Flow Experimental has no default of its own to pick: it is left to it,
    /// and `classic` (the one picked for Flow Classic) waits.
    public static func defaultChoice(version: FlowVersion, classic: TransitionChoice) -> TransitionChoice {
        version == .experimental ? TransitionChoice() : classic
    }
}
