import Foundation

/// How two songs blend into each other during a crossfade.
public enum CrossfadeCurve: String, CaseIterable, Sendable, Codable {
    /// Equal power: the loudness stays even through the whole overlap.
    case smooth
    /// Straight lines: a slight dip in the middle, like a DJ fader.
    case linear
    /// Slow start and end, quick middle: the new song arrives gently, then takes over.
    case gentle
    /// The first song fades out, then the next fades in: no overlap, no gap.
    case dip

    public var title: String {
        switch self {
        case .smooth: String(localized: "Smooth", bundle: .app)
        case .linear: String(localized: "Linear", bundle: .app)
        case .gentle: String(localized: "Gentle", bundle: .app)
        case .dip: String(localized: "Fade Out, Then In", bundle: .app)
        }
    }

    public var detail: String {
        switch self {
        case .smooth: String(localized: "Both songs blend at an even loudness.", bundle: .app)
        case .linear: String(localized: "A straight fade, a little quieter in the middle.", bundle: .app)
        case .gentle: String(localized: "The next song eases in slowly, then takes over.", bundle: .app)
        case .dip: String(localized: "One song fades out before the next fades in.", bundle: .app)
        }
    }

    /// Volume of the incoming and the outgoing song at `p` (0...1) through the overlap.
    public func gains(at p: Double) -> (incoming: Float, outgoing: Float) {
        let p = max(0, min(1, p))
        switch self {
        case .smooth:
            return (Float(sin(p * .pi / 2)), Float(cos(p * .pi / 2)))
        case .linear:
            return (Float(p), Float(1 - p))
        case .gentle:
            let s = 0.5 - 0.5 * cos(p * .pi)
            return (Float(s), Float(1 - s))
        case .dip:
            return (Float(max(0, 2 * p - 1)), Float(max(0, 1 - 2 * p)))
        }
    }
}

/// Crossfade details beyond its length. Set by `PlaybackSystem` from `PlaybackSettings`.
public struct CrossfadeStyle: Sendable, Equatable {
    public var curve: CrossfadeCurve = .smooth
    /// Songs from the same album follow each other without a crossfade (live albums, DJ mixes, concept albums).
    public var gaplessAlbums = true
    /// Play and pause fade in and out over a moment instead of cutting.
    public var fadeOnPause = false
    /// A song starts where its sound starts, and the next song (or the crossfade) starts where a long quiet ending
    /// begins (`SilenceAnalyzer`).
    public var skipSilence = false

    public init(curve: CrossfadeCurve = .smooth, gaplessAlbums: Bool = true, fadeOnPause: Bool = false, skipSilence: Bool = false) {
        self.curve = curve
        self.gaplessAlbums = gaplessAlbums
        self.fadeOnPause = fadeOnPause
        self.skipSilence = skipSilence
    }

    /// The two run on into each other as the record was made (live albums, DJ mixes): an album that plays in its order
    /// (`inOrder`), or two songs that follow each other on it. Two songs of one album that met in a mix or a shuffled
    /// queue are two songs like any others. Never Repeat One's song followed by itself (`repeating`): it goes into its
    /// own start with the transition, as into a next song. The same song queued twice in a row is two songs of the album
    /// like any others (`GaplessAlbum`).
    public func keepsTogether(_ current: Track, _ next: Track, inOrder: Bool, repeating: Bool = false) -> Bool {
        gaplessAlbums && GaplessAlbum.keepsTogether(current, next, inOrder: inOrder, repeating: repeating)
    }
}
