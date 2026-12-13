import Foundation

/// A converted playlist on its way to a service: the playlist exists there, and its songs go in one batch after the other.
/// Kept (in a file) until all are in, so a conversion that broke off goes on where it stopped instead of making a second
/// playlist. Windows: ConvertJob and ConvertJobs (ConvertSession.cs).
public struct PendingConversion: Codable, Hashable, Sendable {
    /// After a month nobody goes on with one.
    public static let keep: TimeInterval = 30 * 24 * 3600

    /// What is converted (the app's own key for it).
    public var source: String
    public var target: ProviderID
    /// The playlist made on the service.
    public var playlist: Playlist
    /// Every song that belongs in it, in order.
    public private(set) var tracks: [Track]
    /// How many of them, from the first, are in.
    public private(set) var done: Int
    public var date: Date
    /// So many songs after the first `done` were sent without an answer yet: they may be in the playlist. Nil: saved by a
    /// version that didn't note it.
    public private(set) var sending: Int?
    /// The account the playlist was made on; nil when the service didn't tell.
    public var account: String?

    public init(source: String, target: ProviderID, playlist: Playlist, tracks: [Track], date: Date, account: String? = nil) {
        self.source = source
        self.target = target
        self.playlist = playlist
        self.tracks = tracks
        self.done = 0
        self.date = date
        self.sending = 0
        self.account = account
    }

    public var isFinished: Bool { done >= tracks.count }

    public func isOf(_ account: String?) -> Bool { self.account == nil || self.account == account }

    public func isKept(at now: Date) -> Bool { date > now.addingTimeInterval(-Self.keep) }

    /// The songs the next request adds. Noted before it goes out: should the answer never come, the next try knows what to
    /// look for.
    public mutating func send(_ size: Int) -> [Track] {
        let batch = Array(tracks.dropFirst(max(0, done)).prefix(max(1, size)))
        sending = batch.count
        return batch
    }

    /// The request for `count` songs went through.
    public mutating func added(_ count: Int) {
        done = min(tracks.count, done + max(0, count))
        sending = 0
    }

    /// Songs of the last request may be in the playlist without our knowing: it has to be read before going on. Versions that
    /// noted nothing sent up to 100.
    public var unanswered: Int { max(0, min(sending ?? 100, tracks.count - done)) }

    /// Compares the batch that went out without an answer with what the playlist holds (`there`, every entry). Its songs that
    /// are there follow the ones already in, the others come next. Returns where each song stood before, and whether the
    /// whole batch is there.
    public mutating func check(against there: [Track]) -> (order: [Int], wholeBatch: Bool) {
        let all = Array(tracks.indices)
        let count = unanswered
        guard count > 0 else {
            sending = 0
            return (all, false)
        }
        var counts: [String: Int] = [:]
        for track in there { counts[track.id, default: 0] += 1 }
        var left = counts
        for track in tracks.prefix(done) { left[track.id, default: 0] -= 1 }
        let batch = all[done..<(done + count)]
        var arrived: Set<Int> = []
        for i in batch where left[tracks[i].id, default: 0] > 0 {
            left[tracks[i].id, default: 0] -= 1
            arrived.insert(i)
        }
        // YouTube Music keeps one copy of a song that is sent twice: with its batch there, the one copy is all there will be.
        if !arrived.isEmpty { arrived.formUnion(batch.filter { counts[tracks[$0].id] != nil }) }
        let order = Array(all.prefix(done)) + batch.filter { arrived.contains($0) } + batch.filter { !arrived.contains($0) } + Array(all.dropFirst(done + count))
        tracks = order.map { tracks[$0] }
        done += arrived.count
        sending = 0
        return (order, arrived.count == count)
    }

    /// The choices as they are now (`wanted`, by the source's rows, in its order): what is in the playlist stays first, the
    /// rest follows. `rows`: the row behind each song. A song of a batch that had arrived after all (`wholeBatch`), but was
    /// skipped or exchanged since, is unwanted and has to be taken out again; with only a part of the batch there, the
    /// listener may have put those songs in by hand, and they stay.
    public mutating func choose(_ wanted: [ConversionChoices.Row], rows: [Int], wholeBatch: Bool) -> (rows: [Int], unwanted: [Track]) {
        let choice = Dictionary(wanted.map { ($0.row, $0.track) }, uniquingKeysWith: { first, _ in first })
        let there = Array(zip(rows, tracks).prefix(done))
        let kept = there.filter { choice[$0.0]?.id == $0.1.id }
        var unwanted: [Track] = []
        if kept.count < there.count, wholeBatch {
            // Removing takes out every copy of a song: one that a kept row has as well stays.
            var seen = Set(kept.map(\.1.id))
            unwanted = there.filter { choice[$0.0]?.id != $0.1.id }.map(\.1).filter { seen.insert($0.id).inserted }
        }
        let inside = Set(kept.map(\.0))
        let rest = wanted.filter { !inside.contains($0.row) }
        tracks = kept.map(\.1) + rest.map(\.track)
        done = kept.count
        return (kept.map(\.0) + rest.map(\.row), unwanted)
    }
}

/// What the listener chose on the review page, and what of it was sent.
public struct ConversionChoices: Sendable {
    public struct Row: Sendable {
        /// The song's place in the source (a playlist can hold a song twice).
        public var row: Int
        public var track: Track
        public init(row: Int, track: Track) {
            self.row = row
            self.track = track
        }
    }

    public var wanted: [Row]
    /// The rows behind the conversion's songs, in its order.
    public var sent: [Int]

    public init(wanted: [Row], sent: [Int]) {
        self.wanted = wanted
        self.sent = sent
    }
}

/// Adds a conversion's songs, a batch at a time.
@MainActor
public struct ConversionFill {
    /// Songs added per request.
    public static let batchSize = 50

    /// Every entry of the playlist as it is on the service now, or an error when it can't be read to its end: guessing would
    /// add songs twice or leave some out.
    public var read: @MainActor () async throws -> [Track]
    public var add: @MainActor ([Track]) async throws -> Void
    public var remove: @MainActor ([Track]) async throws -> Void
    /// The conversion as it is now and the rows behind its songs: to be written down.
    public var save: @MainActor (PendingConversion, [Int]) -> Void

    public init(read: @escaping @MainActor () async throws -> [Track], add: @escaping @MainActor ([Track]) async throws -> Void,
                remove: @escaping @MainActor ([Track]) async throws -> Void, save: @escaping @MainActor (PendingConversion, [Int]) -> Void) {
        self.read = read
        self.add = add
        self.remove = remove
        self.save = save
    }

    /// `resumes`: a batch that went out without an answer is looked for in the playlist first, as it may have arrived all the
    /// same, and what is still to come follows the choices as they are now.
    public func run(_ start: PendingConversion, resumes: Bool, choices: ConversionChoices? = nil, batch size: Int = batchSize) async throws -> PendingConversion {
        var job = start
        var rows = choices?.sent ?? []
        if resumes {
            let check = job.check(against: job.unanswered > 0 ? try await read() : [])
            if let choices {
                let change = job.choose(choices.wanted, rows: check.order.compactMap { choices.sent.indices.contains($0) ? choices.sent[$0] : nil },
                                        wholeBatch: check.wholeBatch)
                if !change.unwanted.isEmpty { try await remove(change.unwanted) }
                rows = change.rows
            }
        }
        save(job, rows)
        while !job.isFinished {
            try Task.checkCancellation()
            let batch = job.send(size)
            save(job, rows)
            try await add(batch)
            job.added(batch.count)
            save(job, rows)
        }
        return job
    }

    /// Every page of a list, from the first one on; nil when it names the same page twice and so never ends.
    public static func all(_ first: (tracks: [Track], next: String?), more: @MainActor (String) async throws -> (tracks: [Track], next: String?)) async throws -> [Track]? {
        var tracks = first.tracks
        var next = first.next
        var used: Set<String> = []
        while let token = next {
            guard used.insert(token).inserted else { return nil }
            let page = try await more(token)
            tracks += page.tracks
            next = page.next
        }
        return tracks
    }
}
