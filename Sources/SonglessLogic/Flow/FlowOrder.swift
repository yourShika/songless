import Foundation

// Sort for Flow: an order of a playlist in which one song goes over into the next well. Worked out from what Flow has
// measured; nothing is fetched here.
// Port: windows/src/OpenMusic.Core/Playback/Flow/FlowOrder.cs; both run Fixtures/flow-order.json.

public enum FlowOrder {
    /// What counts about one song.
    public struct Song: Hashable, Sendable {
        /// Somebody else's song than the one before is nicer to hear.
        public var artist: String
        /// The tempo at its start and at its end (only beats Flow trusts), nil: no steady beat.
        public var start: Double?
        public var end: Double?
        /// How loud it starts and ends, 0...1.
        public var startEnergy: Double
        public var endEnergy: Double
        /// 0...11 C to B major, 12...23 C to B minor. Nil: not known.
        public var key: Int?
        /// Flow hasn't heard this song yet: nothing above says anything.
        public var isMeasured: Bool

        public init(artist: String, start: Double? = nil, end: Double? = nil, startEnergy: Double = 0, endEnergy: Double = 0, key: Int? = nil, isMeasured: Bool = true) {
            self.artist = artist
            self.start = start
            self.end = end
            self.startEnergy = startEnergy
            self.endEnergy = endEnergy
            self.key = key
            self.isMeasured = isMeasured
        }

        public init(artist: String, _ info: FlowInfo?) {
            let intro = info?.intro.flatMap { $0.isTrusted ? $0 : nil }, tail = info?.tail.flatMap { $0.isTrusted ? $0 : nil }
            self.init(artist: artist, start: intro?.bpm ?? tail?.bpm, end: tail?.bpm ?? intro?.bpm, startEnergy: Self.energy(info?.intro),
                      endEnergy: Self.energy(info?.tail), isMeasured: info != nil)
        }

        private static func energy(_ grid: BeatGrid?) -> Double {
            guard let grid, !grid.energy.isEmpty else { return 0 }
            return min(1, max(0, Double(grid.energy.reduce(0, +)) / Double(grid.energy.count)))
        }
    }

    public struct Result: Hashable, Sendable {
        /// Places in the list as it was, in the new order.
        public var order: [Int]
        /// Transitions on the beat before and after, of how many.
        public var before: Int
        public var after: Int
        public var transitions: Int
        /// Songs Flow hasn't measured. They go last, as they were among each other.
        public var unmeasured: [Int]

        public var isSame: Bool { order == Array(order.indices) }
    }

    /// The new order: from each song to the one that fits best, then songs moved as long as that gets better.
    /// - Parameter keepsStart: the first song stays the first.
    public static func arrange(_ songs: [Song], keepsStart: Bool) -> Result {
        let all = Array(songs.indices)
        let unmeasured = all.filter { !songs[$0].isMeasured }
        var left = all.filter { songs[$0].isMeasured && !(keepsStart && $0 == 0) }
        var order: [Int] = []
        if keepsStart, let first = all.first {
            order = [first]
        } else if let start = quietest(left, songs) {
            order = [start]
            left.removeAll { $0 == start }
        }
        let facts = songs.map(Facts.init)
        while !left.isEmpty, let last = order.last {
            var best = 0, least = Int.max
            for (i, next) in left.enumerated() {
                let cost = cost(facts[last], facts[next])
                if cost < least { (best, least) = (i, cost) }
            }
            order.append(left.remove(at: best))
        }
        improve(&order, facts, from: keepsStart ? 1 : 0)
        order += unmeasured.filter { !(keepsStart && $0 == 0) }
        return Result(order: order, before: onBeat(all, facts), after: onBeat(order, facts), transitions: max(0, songs.count - 1), unmeasured: unmeasured)
    }

    /// A quiet song to begin with: the one that starts with the least energy, the slower one of two.
    private static func quietest(_ places: [Int], _ songs: [Song]) -> Int? {
        places.min { a, b in
            let x = steps(songs[a].startEnergy), y = steps(songs[b].startEnergy)
            if x != y { return x < y }
            let s = songs[a].start ?? 0, t = songs[b].start ?? 0
            return s != t ? s < t : a < b
        }
    }

    private static func steps(_ energy: Double) -> Int { Int((energy * 1000).rounded()) }

    private struct Facts {
        var artist: String
        /// log2 of the tempo.
        var start: Double?
        var end: Double?
        var startEnergy: Double
        var endEnergy: Double
        var key: Int?
        var isMeasured: Bool

        init(_ song: Song) {
            artist = song.artist
            start = song.start.flatMap { $0 > 0 ? log2($0) : nil }
            end = song.end.flatMap { $0 > 0 ? log2($0) : nil }
            startEnergy = song.startEnergy
            endEnergy = song.endEnergy
            key = song.key
            isMeasured = song.isMeasured
        }
    }

    /// How far apart two tempos are (log2), one counted in halves or doubles when that is closer, as `FlowPlanner` does.
    private static func distance(_ a: Facts, _ b: Facts) -> Double? {
        guard let x = a.end, let y = b.start else { return nil }
        return min(abs(x - y), abs(x - y - 1), abs(x - y + 1))
    }

    /// Whether Flow would play this transition on the beat (`FlowPlanner.maxBend`).
    private static func isOnBeat(_ a: Facts, _ b: Facts) -> Bool {
        guard let x = a.end, let y = b.start else { return false }
        return [x - y, x - y - 1, x - y + 1].min { abs($0) < abs($1) }.map { abs(exp2($0) - 1) <= FlowPlanner.maxBend } ?? false
    }

    private static func onBeat(_ order: [Int], _ facts: [Facts]) -> Int {
        zip(order, order.dropFirst()).reduce(0) { $0 + (isOnBeat(facts[$1.0], facts[$1.1]) ? 1 : 0) }
    }

    /// What a transition costs, in whole numbers so that both apps pick the same:
    /// - tempo: 12 for each percent or so, 2000 more when the beats can't be matched, 2500 without a beat on one side
    /// - energy: up to 2000 for quiet into loud or loud into quiet
    /// - the same artist again: 1200; a key that clashes: 600
    private static func cost(_ a: Facts, _ b: Facts) -> Int {
        var cost = 0.0
        if let distance = distance(a, b) {
            cost += distance * 8000 + (isOnBeat(a, b) ? 0 : 2000)
        } else {
            cost += 2500
        }
        cost += min(2000, abs(a.endEnergy - b.startEnergy) * 6000)
        if !a.artist.isEmpty, a.artist == b.artist { cost += 1200 }
        if let x = a.key, let y = b.key, !fit(x, y) { cost += 600 }
        return Int(cost.rounded())
    }

    /// Keys that sound well one after the other: the same, its relative minor or major, a fifth up or down.
    static func fit(_ a: Int, _ b: Int) -> Bool {
        func place(_ key: Int) -> (wheel: Int, minor: Bool) {
            let minor = key >= 12
            // A minor key sits where its relative major does, three semitones up.
            let major = minor ? (key - 12 + 3) % 12 : key % 12
            return (major * 7 % 12, minor)
        }
        let x = place(a), y = place(b)
        let apart = min((x.wheel - y.wheel + 12) % 12, (y.wheel - x.wheel + 12) % 12)
        return x.minor == y.minor ? apart <= 1 : apart == 0
    }

    /// Takes a song out and puts it where it costs less, while that helps. Long lists skip it: it grows with the square,
    /// and the first pass already found neighbors for nearly all of them.
    private static func improve(_ order: inout [Int], _ facts: [Facts], from first: Int) {
        guard order.count > 2, order.count <= 600 else { return }
        func link(_ a: Int?, _ b: Int?) -> Int {
            guard let a, let b else { return 0 }
            return cost(facts[a], facts[b])
        }
        for _ in 0..<4 {
            var moved = false
            for i in first..<order.count {
                let song = order[i], before = i > 0 ? order[i - 1] : nil, after = i + 1 < order.count ? order[i + 1] : nil
                let gain = link(before, song) + link(song, after) - link(before, after)
                guard gain > 0 else { continue }
                var rest = order
                rest.remove(at: i)
                var best = i, least = gain
                for j in first...rest.count where j != i {
                    let left = j > 0 ? rest[j - 1] : nil, right = j < rest.count ? rest[j] : nil
                    let loss = link(left, song) + link(song, right) - link(left, right)
                    if loss < least { (best, least) = (j, loss) }
                }
                guard best != i else { continue }
                rest.insert(song, at: best)
                order = rest
                moved = true
            }
            if !moved { return }
        }
    }
}
