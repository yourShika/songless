import Foundation

/// The ways Automatic played last (UX-03): its planner takes points off a way heard lately, so that one way doesn't have
/// more than about a third of the transitions and never comes three times in a row. One list for the app, kept while it
/// runs; a transition someone picked or saved doesn't count. Port: windows/src/OpenMusic.Core/Playback/Flow/FlowVariety.cs.
public final class FlowVariety: @unchecked Sendable {
    /// How many it remembers.
    public static let remembered = 20

    public static let shared = FlowVariety()

    private let lock = NSLock()
    private var ways: [FlowRecipe] = []
    private var blends: [FlowBlend] = []

    public init() {}

    /// The latest last.
    public var recent: [FlowRecipe] {
        lock.lock()
        defer { lock.unlock() }
        return ways
    }

    /// The ways of Flow Experimental, the latest last.
    public var recentBlends: [FlowBlend] {
        lock.lock()
        defer { lock.unlock() }
        return blends
    }

    private static func varies(_ choice: TransitionChoice, _ repeating: Bool) -> Bool {
        !repeating && choice.style == .auto && choice.mix == nil && choice.outShift == 0 && choice.inShift == 0 && choice.isAutomaticLength
            && choice.blend == nil && choice.version == nil && !choice.hasPlace && !choice.hasTempo
    }

    /// What a transition with `choice` is planned with: the ways played last for Automatic as it is, nothing for one someone
    /// moved, gave a length or picked (it plays as the editor showed it). `repeating`: the song goes into itself: always the
    /// best way, not another one each time round.
    public func recent(for choice: TransitionChoice, repeating: Bool = false) -> [FlowRecipe]? { Self.varies(choice, repeating) ? recent : nil }

    /// The same for Flow Experimental.
    public func blends(for choice: TransitionChoice, repeating: Bool = false) -> [FlowBlend]? { Self.varies(choice, repeating) ? recentBlends : nil }

    /// A transition began: what it played as, whichever Flow made it.
    public func played(_ plan: FlowPlan) {
        if let recipe = plan.recipe { played(recipe) }
        if let score = plan.score { played(score.blend) }
    }

    /// The same from `song` into `next`: a song that goes into itself varies nothing, and counts for nothing.
    public func played(_ plan: FlowPlan, from song: String, into next: String) {
        if !RepeatTransition.isRepeat(song, next) { played(plan) }
    }

    public func played(_ blend: FlowBlend) {
        lock.lock()
        defer { lock.unlock() }
        blends.append(blend)
        if blends.count > Self.remembered { blends.removeFirst() }
    }

    /// A transition of Automatic began.
    public func played(_ recipe: FlowRecipe) {
        lock.lock()
        defer { lock.unlock() }
        ways.append(recipe)
        if ways.count > Self.remembered { ways.removeFirst() }
    }

    public func clear() {
        lock.lock()
        defer { lock.unlock() }
        ways.removeAll()
        blends.removeAll()
    }
}
