import Foundation
import Testing
@testable import SonglessLogic

/// The Windows twin is windows/tests/OpenMusic.Core.Tests/SoundPictureTests.cs; both read Fixtures/sound-picture.json.
@Suite struct SoundPictureTests {
    private struct Cases: Decodable {
        struct Case: Decodable {
            var name: String
            var head: BeatGrid?
            var tail: BeatGrid?
            var duration: Double
            var hasBeat: Bool
            /// Time, pulse, level, drift.
            var frames: [[Double]]
        }
        var cases: [Case]
    }

    @Test func frames() throws {
        for c in try JSONDecoder().decode(Cases.self, from: fixture("sound-picture")).cases {
            let picture = SoundPicture.make(head: c.head, tail: c.tail, duration: c.duration)
            #expect(picture.hasBeat == c.hasBeat, "\(c.name)")
            for f in c.frames {
                let frame = picture.frame(at: f[0])
                for (value, wanted) in zip([frame.pulse, frame.level, frame.drift], f.dropFirst()) {
                    #expect(abs(value - wanted) < 0.0001, "\(c.name) at \(f[0])")
                }
            }
        }
    }

    /// Whatever was measured, the picture stays within its bounds.
    @Test func staysInBounds() {
        let grid = BeatGrid(bpm: 174, firstBeat: 0.2, barPhase: 3, confidence: 1, energy: [0, 0, 0])
        let picture = SoundPicture.make(head: grid, tail: grid, duration: 90)
        for i in 0..<1000 {
            let frame = picture.frame(at: Double(i) * 0.1 - 1)
            #expect((0...1).contains(frame.pulse) && (0...1).contains(frame.level))
        }
        #expect(SoundPicture.make(head: grid, tail: nil, duration: .nan) == .calm)
    }
}
