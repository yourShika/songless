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

    public init() {}

    /// The latest last.
    public var recent: [FlowRecipe] {
        lock.lock()
        defer { lock.unlock() }
        return ways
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
    }
}
