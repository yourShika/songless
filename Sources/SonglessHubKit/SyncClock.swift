import Foundation

/// How far the hub's clock is from this device's, measured with pings. An answer that took long says little (one way may
/// have been slow), so the median of the faster half of the last ones counts. Local times come from a clock that never
/// jumps. The same as SyncClock.cs (shared cases: sync.json).
public struct SyncClock: Sendable {
    private static let window = 16
    /// So far off and the same way three times in a row: the hub's clock was set anew (or this device slept).
    private static let steppedMs = 150.0

    private var samples: [(rtt: Double, offset: Double)] = []
    /// Hub time minus local time, ms.
    public private(set) var offsetMs = 0.0

    public init() {}

    public var hasEstimate: Bool { !samples.isEmpty }

    /// One ping: sent and answered in local ms, and the hub's time (ms) in between.
    public mutating func add(sent: Double, serverTime: Double, received: Double) {
        let rtt = received - sent
        guard rtt >= 0 else { return }
        samples.append((rtt, serverTime + rtt / 2 - received))
        if samples.count >= 3, hasStepped { samples.removeFirst(samples.count - 3) }
        if samples.count > Self.window { samples.removeFirst() }
        let fast = samples.enumerated().sorted { ($0.element.rtt, $0.offset) < ($1.element.rtt, $1.offset) }
            .prefix((samples.count + 1) / 2).map(\.element.offset).sorted()
        let middle = fast.count / 2
        offsetMs = fast.count % 2 == 1 ? fast[middle] : (fast[middle - 1] + fast[middle]) / 2
    }

    private var hasStepped: Bool {
        let last = samples.suffix(3)
        // Their own uncertainty is half of the way there and back.
        return last.allSatisfy { $0.offset - offsetMs > Self.steppedMs + $0.rtt / 2 } || last.allSatisfy { offsetMs - $0.offset > Self.steppedMs + $0.rtt / 2 }
    }

    public func hubNow(_ localNow: Double) -> Double { localNow + offsetMs }
}

public enum SyncCorrection: Equatable, Sendable {
    case none
    /// Play at this rate until it fits.
    case bend(Double)
    /// It fits: back to the normal speed.
    case endBend
    /// A player whose sound stops at every change of speed: one tiny hop instead.
    case nudge
    /// Too far off to catch up unheard: go there.
    case jump
}

/// From where on a device corrects itself, and how.
public struct SyncLimits: Sendable {
    public var toleranceMs: Double
    public var jumpAboveMs: Double
    public var bends: Bool
    /// A bend ends this close.
    static let doneMs = 8.0
    /// 2 %: nobody hears it.
    static let maxBend = 0.02
    static let minBend = 0.005

    public init(toleranceMs: Double = 40, jumpAboveMs: Double = 800, bends: Bool = true) {
        self.toleranceMs = toleranceMs
        self.jumpAboveMs = jumpAboveMs
        self.bends = bends
    }
}

/// What to do about being early or late. The same as SyncCorrector.cs (shared cases: sync.json).
public enum SyncCorrector {
    /// `driftMs`: where the song should be minus where it is: above 0 it is late.
    public static func decide(driftMs: Double, rate: Double, limits: SyncLimits) -> SyncCorrection {
        let off = abs(driftMs)
        if off > limits.jumpAboveMs { return .jump }
        if rate != 1 { return off <= SyncLimits.doneMs || (driftMs > 0) != (rate > 1) ? .endBend : .none }
        if off <= limits.toleranceMs { return .none }
        if !limits.bends { return .nudge }
        let bend = min(SyncLimits.maxBend, max(SyncLimits.minBend, off / 8000))
        return .bend(driftMs > 0 ? 1 + bend : 1 - bend)
    }
}
