import Foundation
import Observation
import Testing
@testable import OpenMusicCore

@MainActor
@Suite(.serialized)
struct FlowPreviewTests {
    /// The editor's page asks whether the preview plays, and only its playhead where it is: the page isn't to be drawn for
    /// every step of it.
    @Test func whetherItPlaysDoesNotChangeWithItsPosition() async throws {
        let stream = PlayableStream(url: try AudioFixture.tone(seconds: 12))
        let plan = try #require(FlowPlanner.fallbackFade(aEnd: 8, earliest: 0, inStart: 0))
        let preview = FlowPreview()
        preview.play(plan, a: stream, b: stream, before: 2, after: 2, volume: 0)
        #expect(preview.isPlaying && preview.isStarting)
        #expect(await waitUntil { preview.position != nil })
        #expect(preview.isPlaying && !preview.isStarting)

        final class Counter: @unchecked Sendable { var count = 0 }
        let changes = Counter()
        withObservationTracking { _ = preview.isPlaying } onChange: { changes.count += 1 }
        let start = try #require(preview.position)
        #expect(await waitUntil { (preview.position ?? start) > start + 0.3 })
        #expect(changes.count == 0)

        preview.stop()
        #expect(changes.count == 1)
        #expect(!preview.isPlaying && preview.position == nil)
    }
}
