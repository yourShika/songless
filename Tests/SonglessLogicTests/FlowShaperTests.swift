import Foundation
import Testing
@testable import SonglessLogic

/// The sound of Flow Experimental on made-up signals (`FlowShaper`), as windows/tests/OpenMusic.Core.Tests/
/// FlowExperimentalTests.cs checks the Windows port.
struct FlowShaperTests {
    private static let rate = 44100

    /// Interleaved stereo.
    private static func sine(_ hz: Double, _ seconds: Double, _ level: Float = 0.5) -> [Float] {
        var x = [Float](repeating: 0, count: Int(seconds * Double(rate)) * 2)
        for f in 0..<x.count / 2 {
            let y = level * Float(sin(2 * Double.pi * hz * Double(f) / Double(rate)))
            x[f * 2] = y
            x[f * 2 + 1] = y
        }
        return x
    }

    private static func rms(_ x: ArraySlice<Float>) -> Double {
        var sum = 0.0
        for v in x { sum += Double(v) * Double(v) }
        return (sum / Double(max(1, x.count))).squareRoot()
    }

    /// One piece of interleaved stereo through the shaper, as the tap hands it over.
    @discardableResult
    private static func run(_ shaper: FlowShaper, _ x: UnsafeMutablePointer<Float>, frames: Int, _ fx: FlowFX) -> Bool {
        withUnsafeTemporaryAllocation(of: UnsafeMutablePointer<Float>.self, capacity: 2) { data in
            data[0] = x
            data[1] = x + 1
            return shaper.process(data.baseAddress!, stride: 2, frames: frames, fx: fx)
        }
    }

    private static func shaped(_ x: [Float], _ fx: FlowFX, block: Int = 1024) -> [Float] {
        let shaper = FlowShaper(sampleRate: Double(rate), channels: 2)
        var y = x
        y.withUnsafeMutableBufferPointer { all in
            for f in stride(from: 0, to: all.count / 2, by: block) { run(shaper, all.baseAddress! + f * 2, frames: min(block, all.count / 2 - f), fx) }
        }
        return y
    }

    private static let used: FlowFX = {
        var fx = FlowFX()
        fx.tone = FlowTone(bass: 0.3, lowMid: 0.6, mid: 1, presence: 0.8, air: 0.5)
        fx.width = 0.6
        fx.room = 0.3
        fx.body = 0.8
        return fx
    }()

    @Test func flatIsTheSongBitForBit() {
        let x = Self.sine(440, 1)
        #expect(Self.shaped(x, .neutral) == x)
        // And again after it was used.
        let shaper = FlowShaper(sampleRate: Double(Self.rate), channels: 2)
        var y = x
        _ = y.withUnsafeMutableBufferPointer { Self.run(shaper, $0.baseAddress!, frames: 4096, Self.used) }
        #expect(shaper.isRinging)
        for _ in 0..<200 where shaper.isRinging {
            var piece = Self.sine(440, 0.05)
            _ = piece.withUnsafeMutableBufferPointer { Self.run(shaper, $0.baseAddress!, frames: $0.count / 2, .neutral) }
        }
        #expect(!shaper.isRinging)
        y = x
        let touched = y.withUnsafeMutableBufferPointer { Self.run(shaper, $0.baseAddress!, frames: $0.count / 2, .neutral) }
        #expect(!touched && y == x)
    }

    @Test(arguments: [(50.0, 0), (270, 1), (1000, 2), (3500, 3), (13000, 4)])
    func eachBandIsTurnedDownOnItsOwn(_ hz: Double, _ band: Int) {
        func level(_ i: Int) -> Float { i == band ? 0.1 : 1 }
        var fx = FlowFX()
        fx.tone = FlowTone(bass: level(0), lowMid: level(1), mid: level(2), presence: level(3), air: level(4))
        let x = Self.sine(hz, 1)
        let got = 20 * log10(Self.rms(Self.shaped(x, fx)[Self.rate...]) / Self.rms(x[Self.rate...]))
        #expect(got > -21 && got < -7, "\(got)")
        // As the formula says.
        #expect(abs(10 * log10(FlowShaper.power(fx.tone, at: hz)) - got) < 0.3)
        for (other, at) in [(50.0, 0), (1000, 2), (13000, 4)] where abs(at - band) > 1 {
            let through = 10 * log10(FlowShaper.power(fx.tone, at: other))
            #expect(through > -1.5 && through < 0.5, "\(other) Hz: \(through)")
        }
    }

    @Test func theBlockSizeDoesNotMatter() {
        let x = Self.sine(200, 1)
        let one = Self.shaped(x, Self.used, block: 4096)
        for block in [64, 441, 1024] {
            let other = Self.shaped(x, Self.used, block: block)
            // The settings glide in over the first block; from then on it is the same sound.
            #expect(zip(one, other).dropFirst(Self.rate).allSatisfy { abs($0 - $1) < 0.004 }, "\(block)")
        }
    }

    /// The tap gets its sound both ways: all channels in one buffer, or one buffer each.
    @Test func bothLayoutsSoundTheSame() {
        let x = Self.sine(300, 0.3), interleaved = Self.shaped(x, Self.used)
        let frames = x.count / 2
        var left = (0..<frames).map { x[$0 * 2] }, right = (0..<frames).map { x[$0 * 2 + 1] }
        let shaper = FlowShaper(sampleRate: Double(Self.rate), channels: 2)
        left.withUnsafeMutableBufferPointer { l in
            right.withUnsafeMutableBufferPointer { r in
                withUnsafeTemporaryAllocation(of: UnsafeMutablePointer<Float>.self, capacity: 2) { data in
                    for f in stride(from: 0, to: frames, by: 1024) {
                        data[0] = l.baseAddress! + f
                        data[1] = r.baseAddress! + f
                        shaper.process(data.baseAddress!, stride: 1, frames: min(1024, frames - f), fx: Self.used)
                    }
                }
            }
        }
        #expect((0..<frames).allSatisfy { left[$0] == interleaved[$0 * 2] && right[$0] == interleaved[$0 * 2 + 1] })
    }

    @Test func oneChannelAndSixWork() {
        for channels in [1, 6] {
            let shaper = FlowShaper(sampleRate: 48000, channels: channels)
            var x = (0..<4800 * channels).map { Float(sin(Double($0 / channels) * 0.05)) * 0.5 }
            x.withUnsafeMutableBufferPointer { all in
                withUnsafeTemporaryAllocation(of: UnsafeMutablePointer<Float>.self, capacity: channels) { data in
                    for c in 0..<channels { data[c] = all.baseAddress! + c }
                    shaper.process(data.baseAddress!, stride: channels, frames: 4800, fx: Self.used)
                }
            }
            #expect(x.allSatisfy { $0.isFinite && abs($0) < 1 })
        }
    }

    @Test func theRoomIsShortAndNeverLoud() {
        var room = FlowRoom(sampleRate: Double(Self.rate))
        defer { room.free() }
        var seed: UInt64 = 5
        var input = 0.0, output = 0.0
        for i in 0..<Self.rate {
            seed = seed &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
            let x = Float(seed >> 40) / Float(1 << 24) - 0.5
            let (l, r) = room.run(x, x)
            if i < Self.rate / 2 { continue }
            input += Double(x * x)
            output += Double(l * l + r * r) / 2
        }
        let loud = (output / input).squareRoot()
        #expect(loud > 0.1 && loud < 1.1, "\(loud)")
        var loudest: Float = 0
        for i in 0..<Int(Double(Self.rate) * FlowRoom.length * 1.2) {
            let (l, r) = room.run(0, 0)
            if Double(i) > Double(Self.rate) * FlowRoom.length { loudest = max(loudest, max(abs(l), abs(r))) }
        }
        #expect(loudest < 0.002, "\(loudest)")
        for _ in 0..<Self.rate * 2 { _ = room.run(0, 0) }
        room.flush()
        #expect(!room.rings)
    }

    /// One song of a plan through its effects, as the tap runs them: settings by the place anew every 5 ms, the volume in
    /// straight lines.
    private static func played(_ x: [Float], from: Double, pace: Double, block: Int = 1024, _ mix: (Double) -> FlowFX) -> [Float] {
        let shaper = FlowShaper(sampleRate: Double(rate), channels: 2)
        var y = x, ramp = GainRamp()
        y.withUnsafeMutableBufferPointer { all in
            let frames = all.count / 2, part = rate / 200
            for start in stride(from: 0, to: frames, by: block) {
                let end = min(frames, start + block)
                ramp.begin(at: from + Double(start) / Double(rate) * pace, duration: Double(end - start) / Double(rate) * pace)
                for f in stride(from: start, to: end, by: part) {
                    let count = min(part, end - f)
                    let fx = mix(from + (Double(f) + Double(count) / 2) / Double(rate) * pace)
                    run(shaper, all.baseAddress! + f * 2, frames: count, fx)
                    let gain = ramp.next(fx.gain), step = (gain.to - gain.from) / Float(count)
                    if gain.from == 1, gain.to == 1 { continue }
                    for i in 0..<count {
                        let level = gain.from + step * Float(i + 1)
                        all[(f + i) * 2] *= level
                        all[(f + i) * 2 + 1] *= level
                    }
                }
            }
        }
        return y
    }

    @Test func aTransitionHasNoHoleNoClickAndLeavesTheNextSongAsItIs() throws {
        var seen: Set<FlowBlend> = []
        for c in try FlowExperimentalTests.cases() {
            for blend in FlowBlend.allCases where !seen.contains(blend) {
                let plan = try #require(FlowExperimentalTests.plan(c, FlowTaste(intensity: 100), choice: TransitionChoice(blend: blend)))
                guard plan.reasons.contains(.kept) else { continue }
                seen.insert(blend)
                check(plan, blend)
            }
        }
        #expect(seen.count >= 11, "\(seen)")
    }

    private func check(_ plan: FlowPlan, _ blend: FlowBlend) {
        let rate = Self.rate, seconds = plan.length + 3
        // Two steady chords that have nothing to do with each other, as loud as each other.
        func chord(_ notes: [Double]) -> [Float] {
            var sum = [Float](repeating: 0, count: Int(seconds * Double(rate)) * 2)
            for hz in notes { for (i, x) in Self.sine(hz, seconds, 0.12).enumerated() { sum[i] += x } }
            return sum
        }
        let a = chord([55, 220, 330, 1100, 3300, 8000]), b = chord([65.4, 261, 392, 1300, 3900, 9100])
        let outA = Self.played(a, from: plan.outStart - 1, pace: 1) { plan.atA($0) }
        let outB = Self.played(b, from: plan.inStart - plan.rate, pace: plan.rate) { plan.atB($0) }
        let mix = zip(outA, outB).map { $0 + $1 }, whole = Self.rms(a[...]), window = rate / 5 * 2
        var least = 9.0, most = 0.0
        for i in stride(from: 0, through: mix.count - window, by: window / 2) {
            let level = Self.rms(mix[i..<i + window])
            (least, most) = (min(least, level), max(most, level))
        }
        func bend(_ x: [Float], _ i: Int) -> Float { abs(x[i] - 2 * x[i - 2] + x[i - 4]) }
        var step: Float = 0, usualA: Float = 0, usualB: Float = 0, peak: Float = 0
        for i in 4..<mix.count {
            step = max(step, bend(mix, i))
            usualA = max(usualA, bend(a, i))
            usualB = max(usualB, bend(b, i))
            peak = max(peak, abs(mix[i]))
        }
        // (a bridge meets the other song's level first, a separation may breathe)
        #expect(least > whole * (blend == .bridge ? 0.35 : 0.5), "\(blend): a hole of \(20 * log10(least / whole)) dB")
        // (an ending that dies away has the next song under it: these chords don't die away)
        #expect(most < whole * (blend == .outro ? 1.42 : 1.3), "\(blend): \(20 * log10(most / whole)) dB too loud")
        #expect(step <= (usualA + usualB) * 1.02, "\(blend): a click of \(step) (songs \(usualA + usualB))")
        #expect(peak < 1.45, "\(blend): peak \(peak)")
        // After it, B is itself, sample for sample, and A is gone.
        let after = Int((1 + plan.length + 1.6) * Double(rate)) * 2
        #expect(outB[after...] == b[after...], "\(blend)")
        #expect(Self.rms(outA[(Int((1 + plan.length + 0.1) * Double(rate)) * 2)...]) < 1e-6, "\(blend)")
    }

    /// Ended early (a seek, a skip): the next song goes back to itself within the glide, without a click.
    @Test func endingEarlyDoesNotClick() throws {
        let songs = try #require(try FlowExperimentalTests.cases().first)
        let plan = try #require(FlowExperimentalTests.plan(songs, FlowTaste(intensity: 100)))
        let x = Self.sine(220, 2), from = plan.inStart, cut = from + min(0.5, plan.length / 2) * plan.rate
        let held = plan.atB(cut)
        let out = Self.played(x, from: from, pace: plan.rate) { $0 < cut ? plan.atB($0) : held.glide(toNeutral: ($0 - cut) / 0.08) }
        var step: Float = 0, usual: Float = 0
        for i in 4..<x.count {
            step = max(step, abs(out[i] - 2 * out[i - 2] + out[i - 4]))
            usual = max(usual, abs(x[i] - 2 * x[i - 2] + x[i - 4]))
        }
        #expect(step < usual * 1.6 + 0.002, "\(step), the song \(usual)")
        #expect(out[(x.count / 4 * 3)...] == x[(x.count / 4 * 3)...])
    }
}
