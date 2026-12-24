import Foundation
import Testing
@testable import SonglessLogic

@Suite struct PlayStartTests {
    @Test func tappingASongKeepsShufflePlayStartsInOrder() {
        // The Shuffle button, and whoever asks for it.
        #expect(PlayStart.shuffle(asked: true, index: nil, count: 30) == true)
        #expect(PlayStart.shuffle(asked: false, index: 4, count: 30) == false)
        // A song tapped in a list, also the first one.
        #expect(PlayStart.shuffle(asked: nil, index: 4, count: 30) == nil)
        #expect(PlayStart.shuffle(asked: nil, index: 0, count: 30) == nil)
        // A single song from Home or Search.
        #expect(PlayStart.shuffle(asked: nil, index: nil, count: 1) == nil)
        // The big Play button.
        #expect(PlayStart.shuffle(asked: nil, index: nil, count: 30) == false)
    }

    @Test func onlyTheNewestTapPlays() {
        var tickets = PlayTickets()
        let album = tickets.take(picks: 3)
        #expect(tickets.isCurrent(album, picks: 3))
        // A song tapped in a list meanwhile plays at once: the album that arrives now is late.
        #expect(!tickets.isCurrent(album, picks: 4))
        // Another album tapped meanwhile, still loading itself.
        let other = tickets.take(picks: 3)
        #expect(!tickets.isCurrent(album, picks: 3))
        #expect(tickets.isCurrent(other, picks: 3))
        // The transition editor opens now, and one more is tapped after that.
        tickets.editorOpens()
        let later = tickets.take(picks: 3)
        #expect(tickets.isFromBeforeEditor(other) && !tickets.isFromBeforeEditor(later))
        // A link tapped before it turns out to be a playlist, which loads only now.
        let linked = tickets.take(picks: 3, goesOn: true)
        #expect(tickets.isFromBeforeEditor(linked) && tickets.isCurrent(linked, picks: 3))
    }
}
