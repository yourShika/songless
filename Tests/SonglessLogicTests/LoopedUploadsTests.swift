import Foundation
import Testing
@testable import SonglessLogic

/// Port: windows/tests/OpenMusic.Core.Tests/LoopedUploadTests.cs.
@Suite struct LoopedUploadsTests {
    /// A song's loudness: verses and choruses of its own, the same for the same seed.
    private func song(_ seed: UInt64, count: Int = 5000) -> [Double] {
        var state = seed &* 0x9E37_79B9_7F4A_7C15 | 1
        func random() -> Double {
            state ^= state << 13; state ^= state >> 7; state ^= state << 17
            return Double(state % 10_000) / 10_000
        }
        var level = 60.0
        return (0..<count).map { i in
            if i % 23 == 0 { level = 30 + random() * 90 }
            return level + random() * 25
        }
    }

    private func waveform(_ song: [Double], passes: Double) -> [Double] {
        (0..<1800).map { song[Int(Double($0) * passes / 1800 * Double(song.count)) % song.count].rounded() }
    }

    @Test(arguments: [(5, 640.026, 128.0), (4, 675.396, 168.8), (2, 601.0, 300.5)])
    func aSongUploadedSeveralTimesInOneFileIsFound(passes: Int, length: Double, pass: Double) throws {
        let found = try #require(LoopedUploads.pass(in: waveform(song(UInt64(passes)), passes: Double(passes)), length: length))
        #expect(abs(found - pass) < 0.1)
    }

    @Test func aSetAndSilenceAndShortSongsPlayThrough() {
        #expect(LoopedUploads.pass(in: waveform(song(1), passes: 1), length: 3600) == nil)
        #expect(LoopedUploads.pass(in: Array(repeating: 0, count: 1800), length: 700) == nil)
        #expect(LoopedUploads.pass(in: Array(repeating: 120, count: 1800), length: 700) == nil)
        #expect(LoopedUploads.pass(in: waveform(song(1), passes: 4), length: 400) == nil)
    }

    @Test func whoWritesItInTheTitleMeansTheRepeats() {
        #expect(LoopedUploads.mayLoop(length: 640, title: "On Me"))
        #expect(!LoopedUploads.mayLoop(length: 128, title: "On Me"))
        for title in ["On Me (1 hour)", "Sponsor 10h", "Rain sounds LOOP", "Jolie Jolie [10 minut]"] {
            #expect(!LoopedUploads.mayLoop(length: 900, title: title), "\(title)")
        }
    }

    @Test func whatWasFoundIsKept() {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("looped-\(UUID().uuidString).json")
        defer { try? FileManager.default.removeItem(at: file) }
        let store = LoopedUploads(file: file)
        store.put("soundcloud:1", pass: 128)
        store.put("soundcloud:3", pass: 99, keep: false)
        store.put("soundcloud:2", pass: nil)
        #expect(store.pass(of: "soundcloud:3") == 99)
        let again = LoopedUploads(file: file)
        #expect(again.pass(of: "soundcloud:1") == 128)
        #expect(again.pass(of: "soundcloud:2") == nil)
        #expect(again.knows("soundcloud:2"))
        #expect(!again.knows("soundcloud:3"))
    }
}
