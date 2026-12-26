import Foundation

/// What asking for one address brought.
public enum ArtworkAnswer: Sendable {
    case file(Data)
    /// `said` is for the log: the status or the kind of error, nothing about the song.
    case failed(ArtworkFailure, said: String)
}

/// The files of covers, one `ArtworkPlan` per address for everything that shows it. New tries go out a few at a time and
/// only while somebody waits. The C# twin is windows/src/OpenMusic.Core/Support/ArtworkFiles.cs, which announces what comes
/// late instead: a view here waits in its task.
public actor ArtworkFiles {
    public enum Patience: Sendable {
        /// The first answer.
        case once
        /// Two new tries, some four seconds: for what holds something else up, like a card's Share button.
        case brief
        /// Until it is given up, most of a minute.
        case tries
        /// Also beyond that, for the network to come back: only for a task that is cancelled when its view goes.
        case view
    }

    /// New tries under way at once.
    public static let atOnce = 3
    /// Seconds before a cover that was given up is asked for when it is wanted anew.
    public static let rest: TimeInterval = 30
    private static let remembered = 500
    /// The longest wait before a new try that `.brief` still sits through.
    private static let briefly: TimeInterval = 3

    private final class Entry {
        var plan: ArtworkPlan
        var waiters: [Int: (patience: Patience, resume: CheckedContinuation<Data?, Never>)] = [:]
        var isRunning = false
        var sleep: Task<Void, Never>?
        /// The network came back meanwhile: a failure says little then.
        var again = false
        var ended = Date.distantPast

        init(_ plan: ArtworkPlan) { self.plan = plan }

        /// Gives everybody with this little patience what there is.
        func answer(_ file: Data?, to patience: Set<Patience>) {
            for (id, waiter) in waiters where patience.contains(waiter.patience) {
                waiters[id] = nil
                waiter.resume.resume(returning: file)
            }
        }
    }

    private let ask: @Sendable (URL) async -> ArtworkAnswer
    private let log: @Sendable (String) -> Void
    private let sleep: @Sendable (TimeInterval) async -> Void
    private var entries: [URL: Entry] = [:]
    /// What is being asked for now: two sizes of one cover may turn to the same third one.
    private var open: [URL: Task<ArtworkAnswer, Never>] = [:]
    private var said: Set<URL> = []
    /// What a server doesn't have, whichever size it was asked instead of.
    private var missing: Set<URL> = []
    private var lastID = 0
    private var retrying = 0
    private var line: [CheckedContinuation<Void, Never>] = []

    /// - Parameter sleep: waits so many seconds, or less when it is cancelled.
    public init(ask: @escaping @Sendable (URL) async -> ArtworkAnswer, log: @escaping @Sendable (String) -> Void = { _ in },
                sleep: @escaping @Sendable (TimeInterval) async -> Void = { try? await Task.sleep(for: .seconds($0)) }) {
        (self.ask, self.log, self.sleep) = (ask, log, sleep)
    }

    /// The cover's file (or the next best size's), or nil when it can't be had within this patience.
    /// - Parameter given: the artwork's sizes, where they are known.
    public func file(_ url: URL, given: [ArtworkImage]? = nil, patience: Patience = .once) async -> Data? {
        let entry = entries[url] ?? add(url, given)
        if entry.plan.isHopeless { return nil }
        if entry.sleep != nil, patience == .once || (patience == .brief && entry.plan.wait > Self.briefly) { return nil }
        if !entry.isRunning {
            let isOver = entry.plan.next == nil
            if isOver, Date().timeIntervalSince(entry.ended) >= Self.rest { entry.plan.startOver() }
            if entry.plan.next != nil {
                start(url, entry)
            } else if patience != .view {
                return nil
            }
        }
        lastID += 1
        let id = lastID
        return await withTaskCancellationHandler {
            await withCheckedContinuation { resume in
                if Task.isCancelled { resume.resume(returning: nil) } else { entry.waiters[id] = (patience, resume) }
            }
        } onCancel: {
            Task { await self.leave(url, id) }
        }
    }

    /// The connection is there again: what is still waited for is asked for at once.
    public func networkIsBack() {
        for (url, entry) in entries where !entry.plan.isHopeless {
            if entry.isRunning {
                entry.again = true
                entry.sleep?.cancel()
            } else {
                entry.plan.startOver()
                if !entry.waiters.isEmpty { start(url, entry) }
            }
        }
    }

    /// For the tests: how many wait for this address, and whether it is being worked on.
    func state(of url: URL) -> (waiting: Int, isRunning: Bool) {
        (entries[url]?.waiters.count ?? 0, entries[url]?.isRunning ?? false)
    }

    private func add(_ url: URL, _ given: [ArtworkImage]?) -> Entry {
        if entries.count >= Self.remembered { entries = entries.filter { $0.value.isRunning || !$0.value.waiters.isEmpty } }
        let entry = Entry(ArtworkPlan(ArtworkSizes.order(url, given: given).filter { !missing.contains($0) }))
        entries[url] = entry
        return entry
    }

    private func leave(_ url: URL, _ id: Int) {
        entries[url]?.waiters.removeValue(forKey: id)?.resume.resume(returning: nil)
    }

    private func start(_ url: URL, _ entry: Entry) {
        entry.isRunning = true
        Task(priority: .userInitiated) { await run(url, entry) }
    }

    private func run(_ url: URL, _ entry: Entry) async {
        var isRetry = false
        while true {
            while let next = entry.plan.next {
                if missing.contains(next) {
                    entry.plan.failed(.missing)
                    continue
                }
                if isRetry { await takeSlot() }
                let answer = await once(next)
                if isRetry { freeSlot() }
                switch answer {
                case .file(let file):
                    entries[url] = nil
                    entry.isRunning = false
                    entry.answer(file, to: [.once, .brief, .tries, .view])
                    return
                case .failed(let failure, let words):
                    entry.plan.failed(failure)
                    note(next, failure, words)
                }
                if entry.plan.wait > 0 { break }
            }
            if entry.again {
                entry.again = false
                entry.plan.startOver()
                if entry.plan.next != nil {
                    isRetry = true
                    continue
                }
            }
            guard entry.plan.next != nil else { break }
            let seconds = entry.plan.wait
            entry.answer(nil, to: seconds > Self.briefly ? [.once, .brief] : [.once])
            let nap = Task { [sleep] in await sleep(seconds) }
            entry.sleep = nap
            await nap.value
            entry.sleep = nil
            if entry.again {
                entry.again = false
                entry.plan.startOver()
            }
            // Nobody looks any more: the next one who does goes on from here.
            if entry.waiters.isEmpty {
                entry.isRunning = false
                return
            }
            isRetry = true
        }
        entry.isRunning = false
        entry.ended = Date()
        entry.answer(nil, to: entry.plan.isHopeless ? [.once, .brief, .tries, .view] : [.once, .brief, .tries])
    }

    private func once(_ address: URL) async -> ArtworkAnswer {
        if let running = open[address] { return await running.value }
        let task = Task(priority: .userInitiated) { [ask] in await ask(address) }
        open[address] = task
        let answer = await task.value
        open[address] = nil
        return answer
    }

    private func note(_ address: URL, _ failure: ArtworkFailure, _ words: String) {
        if failure == .missing {
            if missing.count >= Self.remembered * 4 { missing = [] }
            missing.insert(address)
        }
        if said.count >= Self.remembered { said = [] }
        // The host and what it said: an address may name the song.
        if said.insert(address).inserted { log("cover: \(failure.rawValue) at \(address.host ?? "?")\(words.isEmpty ? "" : " (\(words))")") }
    }

    private func takeSlot() async {
        if retrying < Self.atOnce { retrying += 1 } else { await withCheckedContinuation { line.append($0) } }
    }

    private func freeSlot() {
        if line.isEmpty { retrying -= 1 } else { line.removeFirst().resume() }
    }
}
