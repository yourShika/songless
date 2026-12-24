import Foundation

/// A guest's wish as the queue needs it.
public struct PartyWishItem: Sendable, Hashable {
    public var id: String
    /// The guest's name.
    public var guest: String
    public var track: Track
    public var votes: Int
    /// It belongs in the queue (the host said yes, or everything goes straight in).
    public var isQueued: Bool
    /// It was taken back, or the host took it out.
    public var isOut: Bool

    public init(id: String, guest: String, track: Track, votes: Int, isQueued: Bool, isOut: Bool) {
        self.id = id
        self.guest = guest
        self.track = track
        self.votes = votes
        self.isQueued = isQueued
        self.isOut = isOut
    }
}

/// Puts the wishes of a party into this player's queue, orders them by votes, and takes them out again. Who wished for
/// what is only known here, by the entries' uids: nothing of it goes into the queue that is saved or published. The
/// same as PartyWishes in the Windows app (PartyQueue.cs).
@MainActor
public final class PartyWishes {
    private let player: PlayerController
    private var entries: [String: UUID] = [:]
    private var wishes: [UUID: PartyWishItem] = [:]
    private var votes = ""
    /// Wishes that started to play: they aren't put back later.
    private var played: Set<UUID> = []
    private var current: UUID?
    /// The queue around a current song that Autoplay or Shuffle & Discover picked: it alone leaves a playlist that repeats.
    private var besidePick: Set<UUID> = []
    private var working = false

    public init(player: PlayerController) { self.player = player }

    /// Who wished for this entry. Nil for every other song.
    public func wish(of uid: UUID) -> PartyWishItem? { wishes[uid] }

    /// A party this app doesn't know yet (it was started anew while its party went on): wishes that are in the restored
    /// queue are taken as they stand there.
    public func adopt(_ list: [PartyWishItem], playing: String?) {
        guard entries.isEmpty else { return }
        for wish in list {
            let entry = wish.id == playing ? player.currentEntry.flatMap { $0.track.id == wish.track.id ? $0 : nil }
                : wish.isQueued ? player.upNext.first { $0.track.id == wish.track.id && wishes[$0.uid] == nil } : nil
            guard let entry else { continue }
            entries[wish.id] = entry.uid
            wishes[entry.uid] = wish
        }
    }

    /// The party's wishes changed, oldest first. True when the queue did.
    @discardableResult
    public func apply(_ list: [PartyWishItem]) -> Bool {
        guard !working else { return false }
        working = true
        defer { working = false }
        var changed = false
        for wish in list {
            if let uid = entries[wish.id] {
                wishes[uid] = wish
                guard wish.isOut else { continue }
                entries[wish.id] = nil
                // The one playing stays to its end.
                if player.upNext.contains(where: { $0.uid == uid }) {
                    player.remove(uid)
                    wishes[uid] = nil
                    changed = true
                }
            } else if wish.isQueued, insert(wish) {
                changed = true
            }
        }
        let votes = list.filter(\.isQueued).map { "\($0.id):\($0.votes)" }.joined(separator: ";")
        // Only when votes changed: an order the host made by hand stays until then.
        if votes != self.votes {
            self.votes = votes
            if sort(list) { changed = true }
        }
        seen()
        if let current, wishes[current] != nil { played.insert(current) }
        return changed
    }

    private func insert(_ wish: PartyWishItem) -> Bool {
        guard wish.track.isPlayable else { return false }
        let uid: UUID?
        player.picksWaitForEditor()
        if player.currentIndex == nil {
            // Nothing is loaded: the first wish starts the music.
            player.playHere([wish.track])
            uid = player.currentEntry?.uid ?? player.queue.first?.uid
        } else {
            let over = player.state == .ended
            let before = Set(player.queue.map(\.uid))
            player.insert([wish.track], atUpNextOffset: PartyQueue.place(in: slots()))
            uid = player.queue.first { !before.contains($0.uid) }?.uid
            // The queue had run out: it goes on with the wish.
            if over, let uid { player.jump(to: uid) }
        }
        guard let uid else { return false }
        entries[wish.id] = uid
        wishes[uid] = wish
        return true
    }

    private func slots() -> [PartyQueue.Slot] {
        player.upNext.map { wishes[$0.uid] != nil ? .wish : $0.isUserQueued ? .own : .other }
    }

    private func sort(_ list: [PartyWishItem]) -> Bool {
        let order = list.enumerated().filter { entries[$0.element.id] != nil }
            .sorted { ($1.element.votes, $0.offset) < ($0.element.votes, $1.offset) }.map(\.element.id)
        var moved = false
        for _ in order {
            guard let move = PartyQueue.nextMove(player.upNext.map { wishes[$0.uid]?.id }, order: order) else { break }
            player.moveUpNext(fromOffsets: IndexSet(integer: move.from), toOffset: move.to)
            moved = true
        }
        return moved
    }

    private func seen() {
        current = player.currentEntry?.uid
        besidePick = player.currentEntry?.part == .pick ? Set(player.queue.map(\.uid)) : []
    }

    /// The queue or the song changed. Another list started: the wishes still waiting come after its first song, they
    /// belong to the guests. (Taken out by hand, or Up Next cleared, they are gone.) True when some were put back.
    @discardableResult
    public func playerChanged() -> Bool {
        guard !working, let now = player.currentEntry?.uid else { return false }
        let uids = Set(player.queue.map(\.uid))
        let replaced = current.map { !uids.contains($0) && besidePick.isDisjoint(with: uids) } ?? false
        seen()
        if wishes[now] != nil { played.insert(now) }
        guard replaced else { return false }
        let lost = entries.filter { !uids.contains($0.value) && !played.contains($0.value) }.compactMap { wishes[$0.value] }
            .sorted { $0.id.count == $1.id.count ? $0.id < $1.id : $0.id.count < $1.id.count }
        guard !lost.isEmpty else { return false }
        working = true
        defer { working = false }
        for wish in lost {
            if let uid = entries.removeValue(forKey: wish.id) { wishes[uid] = nil }
            _ = insert(wish)
        }
        return true
    }

    /// The party is over: the songs stay in the queue, the names are forgotten.
    public func clear() {
        entries = [:]
        wishes = [:]
        played = []
        votes = ""
        current = nil
        besidePick = []
    }
}
