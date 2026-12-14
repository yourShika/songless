import Foundation

/// A queue something new replaced, kept with its place, so it can be taken up again where it was left
/// ("Earlier Queues" in Playing Next). Port: windows/src/OpenMusic.Core/Playback/EarlierQueues.cs, the same JSON.
public struct EarlierQueue: Codable, Sendable, Equatable, Identifiable {
    public var id: UUID
    public var queue: [QueueEntry]
    public var currentIndex: Int
    public var position: TimeInterval
    public var shuffle: Bool
    /// Shuffle & Discover; only written when it was on.
    public var discover: Bool?
    /// The order before shuffling (uids), so shuffle can still be turned off.
    public var originalOrder: [UUID]?
    public var savedAt: Date

    /// The song it was left at.
    public var current: QueueEntry? { queue.indices.contains(currentIndex) ? queue[currentIndex] : nil }

    /// The album, playlist or radio it came from: the one most of its songs share, nil when there is none.
    public var source: PlaybackContext? {
        let own = queue.filter { !$0.isAutoplay }
        var counts: [PlaybackContext: Int] = [:]
        for entry in own { if let context = entry.context { counts[context, default: 0] += 1 } }
        guard let best = counts.max(by: { $0.value < $1.value }), best.value * 2 >= own.count else { return nil }
        return best.key
    }

    var outline: QueueOutline { Self.outline(queue, at: currentIndex) }

    static func outline(_ entries: [QueueEntry], at index: Int = 0) -> QueueOutline {
        QueueOutline(songs: entries.map { entry in
            QueueOutline.Song(id: entry.track.settingsID,
                              source: entry.context.flatMap { c in c.id.map { "\(c.kind.rawValue)|\(c.provider?.rawValue ?? "")|\($0)" } },
                              isAutoplay: entry.isAutoplay, isUserQueued: entry.isUserQueued, isDiscovery: entry.isDiscovery)
        }, currentIndex: index)
    }
}

extension PlayerController {
    /// The queue was started in a Private Session, or the listener added songs to it in one: it isn't offered anywhere as a
    /// place to go on from.
    public var isQueuePrivate: Bool { queueIsPrivate || isPrivate }

    /// Takes one earlier queue out of the list.
    public func forgetEarlierQueue(_ id: UUID) {
        guard earlierQueues.contains(where: { $0.id == id }) else { return }
        earlierQueues.removeAll { $0.id == id }
        onEarlierQueuesChanged?(earlierQueues)
    }

    /// Empties the list of earlier queues.
    public func clearEarlierQueues() {
        guard !earlierQueues.isEmpty else { return }
        earlierQueues = []
        onEarlierQueuesChanged?(earlierQueues)
    }

    /// The kept queues as saved, at launch. A queue replaced before they were read stays, as the newest. True when there
    /// was one: the list isn't as saved then.
    @discardableResult
    public func setEarlierQueues(_ kept: [EarlierQueue]) -> Bool {
        let newer = earlierQueues, outlines = newer.map(\.outline)
        let saved = kept.filter { old in
            guard old.current != nil else { return false }
            let old = old.outline
            return !outlines.contains { old.isSameList(as: $0) }
        }
        earlierQueues = Array((newer + saved).prefix(QueueOutline.limit))
        return !newer.isEmpty
    }

    /// Before something new (`replacement`) takes the queue's place: keeps the queue as it is, unless it was one song,
    /// the same list, or started in a Private Session.
    func keepEarlierQueue(replacedBy replacement: [QueueEntry], tell: Bool = true, offers: Bool = true) {
        guard !queueIsPrivate, let at = currentIndex else { return }
        let state = snapshot()
        var outline = EarlierQueue.outline(state.queue, at: at)
        let next = EarlierQueue.outline(replacement)
        outline.isInLongSong = ContinueListening.isLongPlace(position: state.position, length: duration ?? currentEntry?.track.duration)
        let new = EarlierQueue(id: UUID(), queue: state.queue, currentIndex: at, position: state.position, shuffle: state.shuffle,
                               discover: state.discover, originalOrder: state.originalOrder, savedAt: state.savedAt)
        guard let kept = QueueOutline.keeping(outline, replacedBy: next, inPrivate: isPrivate, in: earlierQueues, as: new, outline: \.outline) else { return }
        earlierQueues = kept
        guard tell else { return }
        onEarlierQueuesChanged?(kept)
        if offers, outline.isMissed(replacedBy: next) { onQueueReplaced?(new) }
    }
}

/// Reads and writes the kept queues (earlier-queues.json beside queue.json).
public final class EarlierQueueStore: Sendable {
    private let file: PlayerFile<[EarlierQueue]>

    public init(url: URL) { file = PlayerFile(url: url) }

    public static var defaultURL: URL { QueueStore.defaultURL.deletingLastPathComponent().appending(path: "earlier-queues.json") }

    /// The saved queues and what went wrong reading them.
    public func load() async -> (queues: [EarlierQueue], problem: SafeJSONFile.Problem?) {
        let read = await file.load()
        return (read.value ?? [], read.problem)
    }

    /// Saves in the background; a queue taken out on purpose isn't left in the .bak either.
    public func save(_ queues: [EarlierQueue]) { file.save(queues) }
}
