import Testing
@testable import SonglessLogic

/// A song another device sent is answered once it plays here, and at once when something here paused it (merge of the
/// audit 2026-12-20 packages; C#: HandoffStartTests).
struct HandoffStepTests {
    @Test func itAnswersOncePlayingOrCued() {
        #expect(HandoffStep.decide(.playing, isPlaying: true, play: true) == .playing)
        #expect(HandoffStep.decide(.paused, isPlaying: false, play: false) == .cued)
        #expect(HandoffStep.decide(.failed, isPlaying: false, play: true) == .failed)
    }

    @Test func whatStillLoadsToPlayIsWaitedFor() {
        #expect(HandoffStep.decide(.loading, isPlaying: true, play: true) == nil)
        #expect(HandoffStep.decide(.loading, isPlaying: false, play: false) == nil)
        #expect(HandoffStep.decide(.other, isPlaying: false, play: true) == nil)
    }

    /// A call took the sound while it loaded, or right after: it won't play, so the other device must not be paused.
    @Test func pausedHereAlthoughItShouldPlay() {
        #expect(HandoffStep.decide(.paused, isPlaying: false, play: true) == .paused)
        #expect(HandoffStep.decide(.loading, isPlaying: false, play: true) == .paused)
    }
}
