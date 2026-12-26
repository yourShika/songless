import Foundation

/// The hub's library was started again (its revision is lower than the one seen before): what came from it since, so what
/// it doesn't have any more is sent once more. Until the catch-up is through, the versions known before stay: a playlist
/// changed on two devices is still merged with them. Windows: `LibrarySync.CaughtUp`.
public struct HubRestart: Sendable, Equatable {
    private var times: [String: Int64] = [:]

    public init() {}

    /// Whether this device never synced with a hub: no revision of it was seen, and no library id. Its library then counts as
    /// started again, because plays carry one mark for all hubs: the ones another hub has would never go to this one.
    public static func begins(revision: Int64, library: String?) -> Bool { revision == 0 && library == nil }

    public mutating func took(_ collection: String, id: String, at time: Int64) {
        times["\(collection)/\(id)"] = time
    }

    /// The time (unix ms) of the hub's record; nil: it didn't come, so the hub has none.
    public func time(_ collection: String, id: String) -> Int64? { times["\(collection)/\(id)"] }

    /// What the hub is known to have of a collection after all: the time (or version) of each record that came, when it is
    /// earlier than the one known before. One that didn't come isn't there.
    /// - Parameter unit: the milliseconds one step of `known` stands for (1000 for versions in seconds).
    public func stillKnown(_ known: [String: Int64], in collection: String, unit: Int64 = 1) -> [String: Int64] {
        var still: [String: Int64] = [:]
        for (id, version) in known {
            if let time = times["\(collection)/\(id)"] { still[id] = min(version, time / unit) }
        }
        return still
    }
}
