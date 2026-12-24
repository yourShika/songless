import Foundation

/// The transition's capsule on the progress bar in motion: what of it is on screen at a moment. It is told where the capsule
/// belongs (`show`) and goes there from what is on screen then, so any movement can be cut off by the next one without a
/// jump. Mostly one capsule, or none; two while an old one goes as another comes. Without a clock or a screen of its own.
public struct FlowMarkStage: Sendable, Equatable {
    /// Where the capsule belongs, and which one it is: that of the song on the bar, out of it or (`begun`) into it.
    public struct Target: Sendable, Equatable {
        public var song: String
        public var begun: Bool
        public var place: FlowMarkMotion.Place

        public init(song: String, begun: Bool, place: FlowMarkMotion.Place) {
            self.song = song
            self.begun = begun
            self.place = place
        }
    }

    /// One capsule as it is drawn.
    public struct Picture: Sendable, Equatable, Identifiable {
        public let id: Int
        public let song: String
        public let begun: Bool
        /// `open` is how far it has grown: its height.
        public let place: FlowMarkMotion.Place
        /// 0 clear, 1 full. The line is there under it by as much as is missing.
        public let opacity: Double
        /// How far the glint has come (0...1), while it runs.
        public let glint: Double?

        /// The others that are there more than this one. Where two lie on each other the line under them is as faint as the
        /// stronger one makes it: a new one, still clear, doesn't bring the line back over the old one.
        public func stronger(of pictures: [Picture]) -> [Picture] {
            pictures.filter { ($0.opacity, $0.id) > (opacity, id) }
        }
    }

    /// A smaller change (pt) than anyone sees isn't a movement: the engine plans again several times a second, and its places
    /// tremble.
    static let still = 0.5

    /// A number on its way.
    private struct Way: Sendable, Equatable {
        enum Curve: Sendable { case easeIn, easeOut, linear }
        var from: Double
        var to: Double
        var began = 0.0
        var seconds = 0.0
        var curve = Curve.linear

        init(_ value: Double) { (from, to) = (value, value) }

        var ends: Double { began + seconds }

        func at(_ now: Double) -> Double {
            guard now < ends else { return to }
            let p = max(0, (now - began) / seconds)
            let eased = switch curve {
            case .easeIn: FlowMarkMotion.easeIn(p)
            case .easeOut: FlowMarkMotion.easeOut(p)
            case .linear: p
            }
            return from + (to - from) * eased
        }

        mutating func go(to new: Double, at now: Double, in length: Double, _ curve: Curve) {
            from = at(now)
            to = new
            began = now
            seconds = length
            self.curve = curve
        }
    }

    private struct Capsule: Sendable, Equatable {
        let id: Int
        let song: String
        let begun: Bool
        var from: FlowMarkMotion.Place
        var to: FlowMarkMotion.Place
        var moved = -Double.infinity
        var grown: Way
        var opacity: Way
        /// Folded, it stands at its left end instead of about its middle.
        var fromStart: Bool
        var glintAt: Double?
        var goes = false

        func place(at now: Double) -> FlowMarkMotion.Place {
            FlowMarkMotion.move(from: from, to: to, progress: (now - moved) / FlowMarkMotion.moveSeconds)
        }

        var ends: Double {
            if goes { return opacity.ends }
            return max(moved + FlowMarkMotion.moveSeconds, grown.ends, opacity.ends, glintAt.map { $0 + FlowMarkMotion.glintSeconds } ?? 0)
        }

        func isGone(at now: Double) -> Bool { goes && now >= opacity.ends }

        /// Full size, clear to full; or grown out of the line.
        mutating func come(at now: Double, calm: Bool) {
            goes = false
            if calm {
                if grown.to < 1 { grown = Way(1) }
                opacity.go(to: 1, at: now, in: FlowMarkMotion.calmSeconds, .linear)
            } else {
                grown.go(to: 1, at: now, in: FlowMarkMotion.comeSeconds, .easeOut)
                opacity.go(to: 1, at: now, in: FlowMarkMotion.comeSeconds, .easeOut)
            }
        }

        mutating func go(at now: Double, in seconds: Double, calm: Bool) {
            let seconds = calm ? min(seconds, FlowMarkMotion.calmSeconds) : seconds
            // On its way out already, and there sooner.
            if goes, opacity.ends <= now + seconds { return }
            goes = true
            if let at = glintAt, at > now { glintAt = nil }
            opacity.go(to: 0, at: now, in: seconds, calm ? .linear : .easeIn)
            guard !calm else { return }
            // About its middle; one still growing keeps the point it grows from, or it would jump.
            if grown.at(now) >= 1 { fromStart = false }
            grown.go(to: 0, at: now, in: seconds, .easeIn)
        }

        mutating func move(to new: FlowMarkMotion.Place, at now: Double) {
            if !Self.differ(new, to) {
                to = new
            } else {
                from = place(at: now)
                to = new
                moved = now
            }
        }

        static func differ(_ a: FlowMarkMotion.Place, _ b: FlowMarkMotion.Place) -> Bool {
            abs(a.start - b.start) >= still || abs(a.end - b.end) >= still
        }
    }

    private var capsules: [Capsule] = []
    private var lastID = 0

    /// At rest from the start: a player that opens shows what there is.
    public init(_ target: Target? = nil) { settle(target) }

    /// When everything that moves has arrived.
    public var ends: Double { capsules.map(\.ends).max() ?? -.infinity }

    /// What is on screen at `now` (s, any clock that only goes forward); infinity: everything has arrived.
    public func pictures(at now: Double) -> [Picture] {
        capsules.filter { !$0.isGone(at: now) }.map { capsule in
            let whole = capsule.place(at: now)
            let glint = capsule.glintAt.map { (now - $0) / FlowMarkMotion.glintSeconds }
            return Picture(id: capsule.id, song: capsule.song, begun: capsule.begun,
                           place: FlowMarkMotion.between(FlowMarkMotion.folded(whole, fromStart: capsule.fromStart), whole, capsule.grown.at(now)),
                           opacity: capsule.opacity.at(now), glint: glint.flatMap { $0 > 0 && $0 < 1 ? $0 : nil })
        }
    }

    /// The capsule belongs there now (nil: nowhere), with `song` on the bar. The same again changes nothing. `calm`: Reduce
    /// Motion.
    public mutating func show(_ target: Target?, song: String?, at now: Double, calm: Bool = false) {
        capsules.removeAll { $0.isGone(at: now) }
        let kept = target.flatMap { target in
            capsules.lastIndex {
                $0.song == target.song && $0.begun == target.begun && (!calm || !Capsule.differ($0.to, target.place))
            }
        }
        for i in capsules.indices where i != kept {
            // The bar jumps: to another song, or to the start of one that repeats.
            let jumps = capsules[i].song != song || (target?.begun == true && !capsules[i].begun)
            capsules[i].go(at: now, in: jumps ? FlowMarkMotion.skipSeconds : FlowMarkMotion.goSeconds, calm: calm)
        }
        guard let target else { return }
        if let kept {
            capsules[kept].move(to: target.place, at: now)
            if capsules[kept].goes { capsules[kept].come(at: now, calm: calm) }
        } else {
            var new = capsule(target, visible: false, calm: calm)
            new.come(at: now, calm: calm)
            // It begins: from its left end, and a glint once it is there.
            if target.begun, !calm { new.glintAt = now + FlowMarkMotion.comeSeconds }
            capsules.append(new)
        }
    }

    /// Straight to the end: another width of the bar, nobody looking.
    public mutating func settle(_ target: Target?) {
        capsules = target.map { [capsule($0, visible: true, calm: true)] } ?? []
    }

    private mutating func capsule(_ target: Target, visible: Bool, calm: Bool) -> Capsule {
        lastID += 1
        return Capsule(id: lastID, song: target.song, begun: target.begun, from: target.place, to: target.place,
                       grown: Way(visible || calm ? 1 : 0), opacity: Way(visible ? 1 : 0), fromStart: target.begun)
    }
}

/// The time `FlowMarkStage` is drawn by. It stands still while nothing moves, and a stall of the app doesn't let it leap: the
/// player is at its busiest just as the next song begins, and a capsule that is to grow then would be there at once.
public struct FlowMarkClock: Sendable, Equatable {
    /// The longest step from one frame to the next (s).
    public static let longestStep = 0.05

    /// The time of the frame drawn last.
    public private(set) var time = 0.0
    private var last: Double?

    public init() {}

    /// The next frame, at `real` on the system's clock.
    public mutating func frame(at real: Double) -> Double {
        if let last { time += min(Self.longestStep, max(0, real - last)) }
        last = real
        return time
    }

    /// Everything has arrived (`FlowMarkStage.ends`).
    public mutating func rest(after ends: Double) {
        time = max(time, ends)
        last = nil
    }
}
