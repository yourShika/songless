import Foundation
import Testing
@testable import SonglessLogic

/// Repeat One with a transition (the same cases as windows/tests/OpenMusic.Core.Tests).
@Suite struct RepeatTransitionTests {
    @Test func theSongItselfIsPreparedOnlyForRepeatOneOnItsOwn() {
        #expect(RepeatTransition.preparesItself(repeatOne: true, inSync: false, stopsAfterThisSong: false))
        // Repeat All or off: the next song, as ever.
        #expect(!RepeatTransition.preparesItself(repeatOne: false, inSync: false, stopsAfterThisSong: false))
        // In sync the group starts the song again; the sleep timer stops after it.
        #expect(!RepeatTransition.preparesItself(repeatOne: true, inSync: true, stopsAfterThisSong: false))
        #expect(!RepeatTransition.preparesItself(repeatOne: true, inSync: false, stopsAfterThisSong: true))
    }

    @Test func aSongFollowedByItselfIsARepeat() {
        #expect(RepeatTransition.isRepeat("abc", "abc"))
        #expect(!RepeatTransition.isRepeat("abc", "abd"))
    }

    @Test func theLogSaysItIsARepeat() {
        #expect("Song → " + RepeatTransition.incoming("Song", repeat: true) == "Song → Song (repeat)")
        #expect(RepeatTransition.incoming("Other", repeat: false) == "Other")
    }

    @Test func aSongThatEndsAtOnceAfterRepeatingIsNotRepeatedAgain() {
        let start = Date(timeIntervalSince1970: 1_000_000)
        #expect(!RepeatTransition.endedAtOnce(repeatedAt: nil, now: start))
        #expect(RepeatTransition.endedAtOnce(repeatedAt: start, now: start.addingTimeInterval(1.9)))
        #expect(!RepeatTransition.endedAtOnce(repeatedAt: start, now: start.addingTimeInterval(2)))
        #expect(!RepeatTransition.endedAtOnce(repeatedAt: start, now: start.addingTimeInterval(240)))
    }

    @Test func noneIsTheOnlyModeWithoutATransitionIntoItself() {
        // What the engine checks before it goes into the song's own start (`AVPlaybackEngine.mayGoInto`).
        #expect(TransitionMode(flow: false, crossfadeSeconds: 0) == .none)
        #expect(TransitionMode(flow: false, crossfadeSeconds: 0.5) == .none)
        #expect(TransitionMode(flow: false, crossfadeSeconds: 6) == .crossfade)
        #expect(TransitionMode(flow: true, crossfadeSeconds: 0) == .flow)
    }

    @Test func aSongFollowedByItselfIsNeverKeptTogether() {
        let album = AlbumRef(id: "album", title: "Album")
        let track = Track(providerID: "a", provider: .youtubeMusic, title: "Song", album: album, trackNumber: 3)
        let next = Track(providerID: "b", provider: .youtubeMusic, title: "Next", album: album, trackNumber: 4)
        #expect(GaplessAlbum.keepsTogether(track, next, inOrder: true, repeating: false))
        #expect(!GaplessAlbum.keepsTogether(track, track, inOrder: true, repeating: true))
        #expect(!GaplessAlbum.keepsTogether(track, track, inOrder: false, repeating: true))
        // The same song queued twice in a row, on an album that plays in its order: two of its songs, as ever.
        #expect(GaplessAlbum.keepsTogether(track, track, inOrder: true, repeating: false))
        #expect(!GaplessAlbum.keepsTogether(track, track, inOrder: false, repeating: false))
    }

    @Test func itGoesIntoItselfWithFlowOrACrossfade() {
        #expect(RepeatTransition.goesIntoItself(flowForPair: true, crossfadeSeconds: 0))
        #expect(RepeatTransition.goesIntoItself(flowForPair: false, crossfadeSeconds: 10))
        #expect(RepeatTransition.goesIntoItself(flowForPair: false, crossfadeSeconds: 1))
        // A crossfade under a second is none: the song starts over at its end.
        #expect(!RepeatTransition.goesIntoItself(flowForPair: false, crossfadeSeconds: 0.5))
        #expect(!RepeatTransition.goesIntoItself(flowForPair: false, crossfadeSeconds: 0))
    }
}
