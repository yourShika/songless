#if os(macOS)
import AppKit
#else
import UIKit
#endif
import Foundation

/// Reads and writes `PlayerSnapshot` JSON. An actor, so encoding and disk I/O stay off the main actor.
public actor QueueStore {
    public nonisolated let url: URL
    /// Shared by the actor's saves and the synchronous `writeNow`, so the two can't interleave.
    private nonisolated let order = WriteOrder()

    public init(url: URL) {
        self.url = url
    }

    /// `~/Library/Application Support/OpenMusic/queue.json`
    public static var defaultURL: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? URL(fileURLWithPath: NSHomeDirectory()).appending(path: "Library/Application Support")
        return base.appending(path: ProductInfo.folderName, directoryHint: .isDirectory).appending(path: "queue.json")
    }

    /// What went wrong reading the file at the last `load()` (damaged and set aside, taken from queue.json.bak), for the
    /// notice. Nil when it read fine or there was none.
    public private(set) var loadProblem: SafeJSONFile.Problem?

    /// The saved snapshot, or nil when there is none or it's from a newer version. A damaged file (it holds the queue
    /// and History) is set aside and the last good version read instead, never written over unseen (SafeJSONFile).
    public func load() -> PlayerSnapshot? {
        let read = SafeJSONFile.read(url) { data in try (value: JSONDecoder().decode(PlayerSnapshot.self, from: data), skipped: 0) }
        loadProblem = read.problem
        if read.problem?.savesBlocked == true { order.block() }
        guard let snapshot = read.value, snapshot.version <= PlayerSnapshot.currentVersion else { return nil }
        return snapshot
    }

    public func save(_ snapshot: PlayerSnapshot) throws {
        try order.write(snapshot, to: url, generation: nil)
    }

    /// Saves unless a snapshot with a later `generation` was already written. Returns whether it wrote.
    @discardableResult
    func save(_ snapshot: PlayerSnapshot, generation: Int) throws -> Bool {
        try order.write(snapshot, to: url, generation: generation)
    }

    /// Synchronous `save(_:generation:)`, for the app going away where there's no time to hop actors.
    @discardableResult
    nonisolated func writeNow(_ snapshot: PlayerSnapshot, generation: Int) throws -> Bool {
        try order.write(snapshot, to: url, generation: generation)
    }

    public func clear() {
        order.remove(url)
    }

    /// History entries were removed on purpose: the first save of `generation` or later also replaces queue.json.bak, so
    /// a damaged file later can't bring them back from there.
    nonisolated func replaceBackup(from generation: Int) {
        order.replaceBackup(from: generation)
    }

    /// Synchronous write, for app termination where there's no time to hop actors.
    public nonisolated static func write(_ snapshot: PlayerSnapshot, to url: URL) throws {
        try writeData(JSONEncoder().encode(snapshot), to: url)
    }

    /// Atomic, keeping the version it replaces as queue.json.bak (or, with `alsoAsBackup`, this one).
    fileprivate nonisolated static func writeData(_ data: Data, to url: URL, alsoAsBackup: Bool = false) throws {
        try SafeJSONFile.write(data, to: url, alsoAsBackup: alsoAsBackup)
    }
}

/// One write at a time, and never an older snapshot over a newer one. Snapshots are numbered by `QueuePersistence`
/// on the main actor when taken, so a background save that lands after the synchronous flush is dropped.
private final class WriteOrder: @unchecked Sendable {
    private let lock = NSLock()
    private var newest = Int.min
    /// The file couldn't be opened at launch: it is left as it is until the next one.
    private var blocked = false
    /// The first generation whose save also replaces the .bak (History entries were removed before it was taken).
    private var backUpFrom = Int.max

    func replaceBackup(from generation: Int) {
        lock.lock()
        defer { lock.unlock() }
        backUpFrom = generation
    }

    func block() {
        lock.lock()
        defer { lock.unlock() }
        blocked = true
    }

    func write(_ snapshot: PlayerSnapshot, to url: URL, generation: Int?) throws -> Bool {
        let data = try JSONEncoder().encode(snapshot)
        lock.lock()
        defer { lock.unlock() }
        if blocked { return false }
        if let generation, generation <= newest { return false }
        let backUp = generation.map { $0 >= backUpFrom } ?? false
        try QueueStore.writeData(data, to: url, alsoAsBackup: backUp)
        if backUp { backUpFrom = .max }
        if let generation { newest = generation }
        return true
    }

    func remove(_ url: URL) {
        lock.lock()
        defer { lock.unlock() }
        try? FileManager.default.removeItem(at: url)
        try? FileManager.default.removeItem(at: SafeJSONFile.backupURL(for: url))
    }
}

/// Saves the queue, position, shuffle and repeat whenever they change (debounced), and puts them back at launch,
/// paused at the saved position.
@MainActor
public final class QueuePersistence {
    public let store: QueueStore
    private weak var player: PlayerController?
    private let scheduler: any PlaybackScheduler
    private let debounce: TimeInterval
    /// While playing, the position is saved this often so a crash loses little.
    private let playingInterval: TimeInterval
    private var pending: ScheduledAction?
    private var pendingFireDate: Date?
    private var handlerID: UUID?
    private var lifecycleObservers: [NSObjectProtocol] = []
    private var saveTask: Task<Void, Never>?
    /// Numbers snapshots in the order they're taken; the store keeps only the newest.
    private var generation = 0
    private(set) var saveCount = 0

    public init(player: PlayerController, store: QueueStore, scheduler: (any PlaybackScheduler)? = nil, debounce: TimeInterval = 1.5, playingInterval: TimeInterval = 20) {
        self.player = player
        self.store = store
        self.scheduler = scheduler ?? SystemScheduler()
        self.debounce = debounce
        self.playingInterval = playingInterval
    }

    /// Load the saved snapshot into the player. Returns false when there was nothing to restore. When the listener already
    /// started something, that goes on and only History is taken over.
    @discardableResult
    public func restore() async -> Bool {
        guard let snapshot = await store.load(), let player else { return false }
        if player.current == nil {
            player.restore(snapshot)
        } else {
            player.mergePlays(snapshot.recentlyPlayed)
        }
        return true
    }

    /// Start saving on changes and on app termination.
    public func start() {
        guard handlerID == nil, let player else { return }
        handlerID = player.addChangeHandler { [weak self] change in
            self?.playerChanged(change)
        }
        // iOS suspends and later kills apps without a terminate notification, so save when going to the background too.
        lifecycleObservers = Self.lifecycleNotifications.map { name in
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.flushSynchronously() }
            }
        }
    }

    private static var lifecycleNotifications: [Notification.Name] {
        #if os(macOS)
        [NSApplication.willTerminateNotification]
        #else
        [UIApplication.willTerminateNotification, UIApplication.didEnterBackgroundNotification]
        #endif
    }

    public func stop() {
        if let handlerID { player?.removeChangeHandler(handlerID) }
        handlerID = nil
        for observer in lifecycleObservers { NotificationCenter.default.removeObserver(observer) }
        lifecycleObservers = []
        pending?.cancel()
        pending = nil
    }

    /// Save now, skipping the debounce.
    public func flush() async {
        pending?.cancel()
        pending = nil
        await saveTask?.value
        guard let snapshot = player?.snapshot() else { return }
        saveCount += 1
        generation += 1
        try? await store.save(snapshot, generation: generation)
    }

    /// History entries were just removed on purpose (Remove, Clear History): the next snapshot's save also replaces
    /// queue.json.bak, so the last version doesn't keep them.
    public func historyRemoved() {
        store.replaceBackup(from: generation + 1)
    }

    /// Waits for background saves already started. For tests.
    func waitForPendingSaves() async {
        await saveTask?.value
    }

    private func playerChanged(_ change: PlayerChange) {
        scheduleSave(after: debounce)
    }

    private func scheduleSave(after delay: TimeInterval) {
        // Throttle: the first change schedules a save and later ones ride along with it,
        // unless they need it sooner (a pause shouldn't wait for the slow while-playing save).
        let fireDate = scheduler.now.addingTimeInterval(delay)
        if pending != nil, let pendingFireDate, pendingFireDate <= fireDate { return }
        pending?.cancel()
        pendingFireDate = fireDate
        pending = scheduler.schedule(after: delay) { [weak self] in self?.saveNow() }
    }

    private func saveNow() {
        pending = nil
        pendingFireDate = nil
        guard let player else { return }
        let snapshot = player.snapshot()
        saveCount += 1
        generation += 1
        let generation = generation
        let store = store
        let previous = saveTask
        saveTask = Task {
            await previous?.value
            try? await store.save(snapshot, generation: generation)
        }
        if player.isPlaying { scheduleSave(after: playingInterval) }
    }

    /// The app is going to the background or quitting: write now. A background save still queued holds an older
    /// snapshot and is dropped when it runs.
    func flushSynchronously() {
        pending?.cancel()
        pending = nil
        guard let snapshot = player?.snapshot() else { return }
        generation += 1
        try? store.writeNow(snapshot, generation: generation)
    }
}
