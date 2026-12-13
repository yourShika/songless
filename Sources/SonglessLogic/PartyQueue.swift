/// Where the wishes of a party's guests stand in Up Next. The same rules as PartyQueue.cs in the Windows app (shared
/// cases: party-queue.json).
public enum PartyQueue {
    /// What an entry of Up Next is to a party.
    public enum Slot: String, Sendable, Decodable {
        /// The list's own song, autoplay's, Shuffle & Discover's.
        case other
        /// The host queued it.
        case own
        case wish
    }

    /// The place for a new wish: behind the last wish; without one, behind what the host queued to play next.
    public static func place(in upNext: [Slot]) -> Int {
        if let last = upNext.lastIndex(of: .wish) { return last + 1 }
        return upNext.prefix { $0 == .own }.count
    }

    /// The next step to bring the wishes into `order`: move the entry at `from` to `to`. Nil when they are. `upNext` has
    /// each entry's wish, nil for others; those keep their order.
    public static func nextMove(_ upNext: [String?], order: [String]) -> (from: Int, to: Int)? {
        let slots = upNext.indices.filter { upNext[$0].map(order.contains) ?? false }
        let wanted = order.filter { upNext.contains($0) }
        for (slot, wish) in zip(slots, wanted) where upNext[slot] != wish {
            guard let from = slots.first(where: { upNext[$0] == wish }) else { return nil }
            return (from, slot)
        }
        return nil
    }
}
