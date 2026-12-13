import Testing
@testable import SonglessLogic

/// The same cases as windows/tests/OpenMusic.Core.Tests/EarlierQueueTests.cs, for the rules alone.
struct EarlierQueueRulesTests {
    private func list(_ name: String, _ count: Int, source: String? = nil, queued: Int = 0, autoplay: Int = 0, at index: Int = 0) -> QueueOutline {
        QueueOutline(songs: (0..<count).map { .init(id: "\(name)\($0)", source: source) }
            + (0..<queued).map { .init(id: "mine\($0)", isUserQueued: true) }
            + (0..<autoplay).map { .init(id: "auto\($0)", isAutoplay: true) }, currentIndex: index)
    }

    private func keep(_ current: QueueOutline, _ next: QueueOutline, in kept: [QueueOutline] = []) -> [QueueOutline]? {
        QueueOutline.keeping(current, replacedBy: next, in: kept, as: current, outline: { $0 })
    }

    @Test func oneSongOrAutoplayAloneIsNoQueueToComeBackTo() {
        #expect(keep(list("a", 1), list("b", 3)) == nil)
        #expect(keep(list("a", 1, autoplay: 20), list("b", 3)) == nil)
        #expect(keep(list("a", 2), list("b", 1))?.count == 1)
    }

    @Test func theSameListAgainIsNotKept() {
        #expect(keep(list("a", 5), list("a", 5, at: 3)) == nil)
        // A long playlist starts again with its first page only.
        #expect(keep(list("a", 5, source: "playlist|x"), list("a", 2, source: "playlist|x")) == nil)
        // Without a source to go by, other songs are another list.
        #expect(keep(list("a", 5), list("a", 2)) != nil)
        // With songs of the listener's own in it, it is kept.
        #expect(keep(list("a", 5, source: "playlist|x", queued: 1), list("a", 5, source: "playlist|x")) != nil)
    }

    @Test func onlyTheLastFiveAndNoListTwice() {
        var kept: [QueueOutline] = []
        let lists = ["a", "b", "c", "d", "e", "f", "g"].map { list($0, 2) }
        for (old, new) in zip(lists, lists.dropFirst()) { kept = keep(old, new, in: kept) ?? kept }
        #expect(kept.map { $0.songs[0].id } == ["f0", "e0", "d0", "c0", "b0"])
        // "e" starts again: it's the queue now, and "g" is the newest earlier one.
        kept = keep(lists[6], lists[4], in: kept) ?? kept
        #expect(kept.map { $0.songs[0].id } == ["g0", "f0", "d0", "c0", "b0"])
    }

    @Test func aListStartedInAPrivateSessionStaysAnEarlierQueue() {
        let old = list("b", 3, at: 1)
        let kept = QueueOutline.keeping(list("a", 3), replacedBy: list("b", 3), inPrivate: true, in: [old], as: list("a", 3), outline: { $0 })
        #expect(kept == [list("a", 3), old])
        // Outside of one it is the queue now.
        #expect(keep(list("a", 3), list("b", 3), in: [old]) == [list("a", 3)])
    }

    @Test func theWayBackIsOfferedOnlyWhenSomethingWasLost() {
        // Another list chosen on purpose.
        #expect(!list("a", 3).isMissed(replacedBy: list("b", 3)))
        // One song in the place of a list that wasn't over, and of one that was.
        #expect(list("a", 3).isMissed(replacedBy: list("b", 1)))
        #expect(!list("a", 3, at: 2).isMissed(replacedBy: list("b", 1)))
        #expect(!list("a", 3, autoplay: 5, at: 2).isMissed(replacedBy: list("b", 1)))
        // Songs of the listener's own still waited, or had played.
        #expect(list("a", 3, queued: 1).isMissed(replacedBy: list("b", 3)))
        #expect(!list("a", 3, queued: 1, at: 3).isMissed(replacedBy: list("b", 3)))
    }

    @Test func aStandInCountsAsTheSongItStandsFor() {
        var track = Track(providerID: "yt", provider: .youtubeMusic, title: "A")
        #expect(track.settingsID == "youtubeMusic:yt")
        track.extra["substituteFor"] = "spotify:s1"
        #expect(track.settingsID == "spotify:s1")
    }
}
