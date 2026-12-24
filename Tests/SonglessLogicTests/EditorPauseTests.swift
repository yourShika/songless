import Foundation
import Testing
@testable import SonglessLogic

/// The music while the transition editor is open. (Results first in a `let`: `#expect` can't call a mutating function.)
struct EditorPauseTests {
    private let editor = UUID()

    private func opened(plays: Bool = true, inGroup: Bool = false) -> EditorPause {
        var pause = EditorPause()
        let pauses = pause.opened(editor, plays: plays, inGroup: inGroup)
        #expect(pauses == (plays && !inGroup))
        return pause
    }

    @Test func theMusicPausesWhileTheEditorIsOpenAndPlaysOnAfterIt() {
        var pause = opened()
        let playsOn = pause.closed(editor)
        #expect(playsOn)
        #expect(pause == EditorPause())
    }

    @Test func pausedBeforeItStaysPaused() {
        var pause = opened(plays: false)
        let playsOn = pause.closed(editor)
        #expect(!playsOn)
    }

    @Test func afterThePreviewItStaysSilent() {
        var pause = opened()
        for _ in 0..<3 {
            pause.previewAsked()
            let pauses = pause.previewStarts(plays: false, inGroup: false)
            let playsOn = pause.previewEnded(inGroup: false)
            #expect(!pauses && !playsOn)
        }
        // One that failed before it began.
        pause.previewAsked()
        let playsOn = pause.previewEnded(inGroup: false)
        #expect(!playsOn && pause.givesBack)
        let after = pause.closed(editor)
        #expect(after)
    }

    @Test func playDuringEditingWins() {
        var pause = opened()
        pause.previewAsked()
        _ = pause.previewStarts(plays: false, inGroup: false)
        let ends = pause.musicPlays()
        #expect(ends && !pause.isPreviewing && !pause.isQuiet)
        // It plays already: nothing to give back, and nothing starts what was paused since.
        let again = pause.closed(editor)
        #expect(!again)
    }

    @Test func playWhileThePreviewLoadsEndsItToo() {
        var pause = opened(plays: false)
        pause.previewAsked()
        let ends = pause.musicPlays()
        #expect(ends)
    }

    @Test func aPreviewAfterPlayPausesTheMusicOnceMore() {
        var pause = opened(plays: false)
        _ = pause.musicPlays()
        pause.previewAsked()
        let pauses = pause.previewStarts(plays: true, inGroup: false)
        let atItsEnd = pause.previewEnded(inGroup: false)
        #expect(pauses && !atItsEnd && pause.isQuiet)
        let after = pause.closed(editor)
        #expect(after)
    }

    @Test func pauseDuringEditingStays() {
        var pause = opened()
        let ends = pause.musicPaused()
        #expect(!ends)
        let playsOn = pause.closed(editor)
        #expect(!playsOn)

        // During the preview: that ends as well.
        pause = opened()
        pause.previewAsked()
        let endsPreview = pause.musicPaused()
        #expect(endsPreview)
    }

    @Test func aCallThatEndsStartsNothingUntilTheEditorCloses() {
        // The call had paused the music, then the editor opened.
        var pause = opened(plays: false)
        let waits = pause.wouldGoOn()
        #expect(waits)
        let after = pause.closed(editor)
        #expect(after)
        // Without the editor, or once the listener plays the music, it goes on as ever.
        let closed = pause.wouldGoOn()
        #expect(!closed)
        pause = opened()
        _ = pause.musicPlays()
        let playing = pause.wouldGoOn()
        #expect(!playing)
    }

    @Test func inAGroupOnlyThePreviewPauses() {
        var pause = opened(inGroup: true)
        #expect(!pause.isQuiet)
        pause.previewAsked()
        let pauses = pause.previewStarts(plays: true, inGroup: true)
        let playsOn = pause.previewEnded(inGroup: true)
        #expect(pauses && playsOn)
        // The group had paused before: nothing starts it.
        _ = pause.previewStarts(plays: false, inGroup: true)
        let paused = pause.previewEnded(inGroup: true)
        #expect(!paused)
        let after = pause.closed(editor)
        #expect(!after)
    }

    @Test func theSameEditorMaySayItTwiceAndAnOldOneNothing() {
        var pause = opened()
        // Shown again after something covered it.
        let again = pause.opened(editor, plays: false, inGroup: false)
        #expect(!again && pause.givesBack)
        // The next editor opened before the last one was gone.
        let next = UUID()
        _ = pause.opened(next, plays: false, inGroup: false)
        let old = pause.closed(editor)
        #expect(!old && pause.isQuiet)
        let last = pause.closed(next)
        #expect(last)
    }

    @Test func theNextEditorPausesWhatTheListenerPlayedInTheLastOne() {
        var pause = opened()
        _ = pause.musicPlays()
        let next = UUID()
        let pauses = pause.opened(next, plays: true, inGroup: false)
        #expect(pauses && pause.isQuiet)
        let after = pause.closed(next)
        #expect(after)
    }

    @Test func musicStartedOnAnotherDeviceMeanwhileStaysThere() {
        var pause = opened()
        let moved = pause.closed(editor, elsewhere: true)
        #expect(!moved)
        // It played there before as well: nothing the listener did since.
        _ = pause.opened(editor, plays: true, inGroup: false, elsewhere: true)
        let both = pause.closed(editor, elsewhere: true)
        #expect(both)
    }
}
