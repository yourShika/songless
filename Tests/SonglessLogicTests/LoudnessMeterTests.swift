import Foundation
import Testing
@testable import SonglessLogic

/// The loudness of a whole song. The same cases as windows/tests/OpenMusic.Core.Tests/LoudnessMeterTests.cs.
@Suite struct LoudnessMeterTests {
    /// A 1 kHz tone, `db` below full scale, in pieces of any size.
    private func add(_ seconds: Double, _ db: Double, rate: Double, channels: Int, to meter: inout LoudnessMeter) {
        let amplitude = pow(10, db / 20)
        var samples: [Float] = []
        for i in 0..<Int(seconds * rate) {
            let x = Float(amplitude * sin(2 * .pi * 1000 * Double(i) / rate))
            for _ in 0..<channels { samples.append(x) }
        }
        var at = 0
        while at < samples.count {
            let end = min(samples.count, at + 4096 * channels)
            samples[at..<end].withUnsafeBufferPointer { meter.add($0) }
            at = end
        }
    }

    /// The reference tones of the standard (EBU Tech 3341, case 1 and 2): a stereo tone at -23 dBFS is -23 LUFS.
    @Test(arguments: [44_100.0, 48_000]) func aToneIsAsLoudAsTheStandardSays(rate: Double) throws {
        for db in [-23.0, -33] {
            var meter = LoudnessMeter(rate: rate, channels: 2)
            add(5, db, rate: rate, channels: 2, to: &meter)
            #expect(abs(try #require(meter.integrated) - db) < 0.1)
            #expect(abs(try #require(meter.relativeDB) - (db + 14)) < 0.1)
        }
        // One channel plays on both speakers.
        var mono = LoudnessMeter(rate: rate, channels: 1)
        add(5, -23, rate: rate, channels: 1, to: &mono)
        #expect(abs(try #require(mono.integrated) + 23) < 0.1)
    }

    /// A quiet intro, the pauses and the silence don't make a song quieter (EBU Tech 3341, case 3).
    @Test func quietPartsDontCount() throws {
        var meter = LoudnessMeter(rate: 48_000, channels: 2)
        add(5, -36, rate: 48_000, channels: 2, to: &meter)
        add(20, -23, rate: 48_000, channels: 2, to: &meter)
        add(5, -36, rate: 48_000, channels: 2, to: &meter)
        add(5, -100, rate: 48_000, channels: 2, to: &meter)
        #expect(abs(try #require(meter.integrated) + 23) < 0.1)
    }

    @Test func silenceHasNone() {
        var meter = LoudnessMeter(rate: 48_000, channels: 2)
        #expect(meter.integrated == nil)
        meter.add(UnsafeBufferPointer(start: nil, count: 0))
        [Float](repeating: 0, count: 96_000).withUnsafeBufferPointer { meter.add($0) }
        #expect(meter.integrated == nil && meter.relativeDB == nil)
    }
}
