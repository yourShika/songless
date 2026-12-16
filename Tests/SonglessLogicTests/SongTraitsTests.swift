import Foundation
import Testing
@testable import SonglessLogic

/// Key and energy from Flow's measurements (SongTraitsTests.cs checks the same).
struct SongTraitsTests {
    /// A key's own profile, turned to start on its tonic.
    private func chroma(tonic: Int, minor: Bool) -> [Double] {
        let profile = minor ? SongTraits.minor : SongTraits.major
        return (0..<12).map { profile[(($0 - tonic) % 12 + 12) % 12] }
    }

    @Test func namesTheKeyOnTheWheel() {
        #expect(SongTraits.key(chroma: chroma(tonic: 0, minor: false)).map(SongTraits.camelot) == "8B")   // C major
        #expect(SongTraits.key(chroma: chroma(tonic: 9, minor: true)).map(SongTraits.camelot) == "8A")    // A minor
        #expect(SongTraits.key(chroma: chroma(tonic: 7, minor: false)).map(SongTraits.camelot) == "9B")   // G major
        #expect(SongTraits.key(chroma: chroma(tonic: 11, minor: false)).map(SongTraits.camelot) == "1B")  // B major
        #expect(SongTraits.key(chroma: chroma(tonic: 2, minor: true)).map(SongTraits.camelot) == "7A")    // D minor
        #expect(SongTraits.key(chroma: [Double](repeating: 1, count: 12)) == nil)
        #expect(SongTraits.key(chroma: [Double](repeating: 0, count: 12)) == nil)
    }

    @Test func readsAndFitsCamelotKeys() {
        #expect(SongTraits.key(camelot: " 8 a ") == 7)
        #expect(SongTraits.key(camelot: "12B") == 23)
        #expect(SongTraits.key(camelot: "13A") == nil)
        #expect(SongTraits.key(camelot: "B") == nil)
        let eight = SongTraits.key(camelot: "8A")!
        let fits = (0..<24).filter { SongTraits.fits(eight, $0) }.map(SongTraits.camelot)
        #expect(Set(fits) == ["7A", "8A", "9A", "8B"])
        #expect(SongTraits.fits(SongTraits.key(camelot: "12A")!, SongTraits.key(camelot: "1A")!))
        for key in 0..<24 {
            let (note, minor) = SongTraits.tonic(key)
            #expect(SongTraits.wheel(tonic: note, minor: minor) == key)
        }
    }

    @Test func keyAndEnergyOfAMeasurement() {
        let notes = Data(chroma(tonic: 9, minor: true).map { UInt8($0 / 6.33 * 255) })
        func grid(_ bpm: Double, _ level: Float, top: UInt8) -> BeatGrid {
            BeatGrid(bpm: bpm, firstBeat: 0, barPhase: 0, confidence: 0.9, energy: [Float](repeating: level, count: 16),
                     bands: Data((0..<16).flatMap { _ in [UInt8(120), 90, top] }), chroma: notes)
        }
        let fast = FlowInfo(intro: grid(172, 0.3, top: 150), tail: grid(172, 0.3, top: 150), lead: 0, length: 200, loudness: 5)
        let calm = FlowInfo(intro: grid(72, 0.05, top: 10), tail: grid(72, 0.05, top: 10), lead: 0, length: 200, loudness: -8)
        #expect(SongTraits.key(of: fast).map(SongTraits.camelot) == "8A")
        let high = SongTraits.energy(of: fast)!, low = SongTraits.energy(of: calm)!
        #expect(high >= 80 && low <= 20, "\(high) \(low)")
        #expect(SongTraits.energy(of: FlowInfo(intro: nil, tail: nil, lead: 0, length: nil)) == nil)
    }
}
