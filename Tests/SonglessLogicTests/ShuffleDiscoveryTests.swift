import Foundation
import Testing
@testable import SonglessLogic

/// Shuffle & Discover: which songs it takes and where they go. The C# twin is windows/tests/OpenMusic.Core.Tests/
/// ShuffleDiscoveryTests.cs, which also runs them through the player.
@Suite struct ShuffleDiscoveryTests {
    private func places(_ text: String) -> [ShuffleDiscovery.Place] {
        text.map { $0 == "q" ? .queued : $0 == "d" ? .discovery : .own }
    }

    @Test(arguments: [
        ("oooooooo", 1, 1, [0, 1, 2]),
        ("oooooooo", 1, 2, [1, 3, 5]),
        ("oooooooo", 0, 1, [1, 2, 3]),  // a discovery is playing
        ("qqoooo", 1, 1, [2, 3, 4]),    // never between Play Next's songs
        ("dodooo", 1, 1, [4]),
        ("odododo", 2, 2, [0]),
        ("odoooo", 1, 1, [3, 4]),      // the one waiting stays the next
        ("ddd", 1, 1, []),
        ("", 2, 1, []),
    ] as [(String, Int, Int, [Int])])
    func spotsComeAfterOneOrTwoSongs(upNext: String, since: Int, gap: Int, expected: [Int]) {
        #expect(ShuffleDiscovery.spots(in: places(upNext), since: since) { gap } == expected)
    }

    @Test func theMostNamedSongComesFirstAndNeverTwice() {
        var d = ShuffleDiscovery()
        #expect(d.wantsRadio)
        #expect(d.add([song("One", "A"), song("Two", "B"), song("Three", "C")]) == 3)
        #expect(d.add([song("Three (Official Video)", "C", id: "other"), song("Four", "D")]) == 2)
        #expect(d.take(before: nil, after: nil, queue: [], heard: [])?.title == "Three")
        #expect(d.add([song("Three [Remastered]", "C")]) == 0)  // taken once, not again
        #expect(d.take(before: nil, after: nil, queue: [], heard: [])?.title == "One")
        #expect(!d.wantsRadio)
        #expect(d.take(before: nil, after: nil, queue: [], heard: []) != nil)
        #expect(d.wantsRadio)  // three taken: the next ones follow another song
    }

    @Test func leavesOutWhatTheListenerHas() {
        var d = ShuffleDiscovery()
        #expect(d.add([song("Hour Loop", "A", duration: 3600), song("Jingle", "A", duration: 12), song("Fine", "A"), song("Fine", "A")]) == 1)
        d.add([song("Queued", "B"), song("Heard", "C")])
        #expect(d.take(before: nil, after: nil, queue: [song("Queued (Lyrics)", "B", id: "x")], heard: [song("Heard", "C")])?.title == "Fine")
        #expect(d.take(before: nil, after: nil, queue: [], heard: []) == nil)
    }

    @Test func prefersAnotherArtistThanTheNeighbors() {
        var d = ShuffleDiscovery()
        d.add([song("Same", "A"), song("After", "B"), song("Other", "C")])
        #expect(d.take(before: song("x", "A"), after: song("y", "B"), queue: [], heard: [])?.title == "Other")
        #expect(d.take(before: song("x", "A"), after: song("y", "B"), queue: [], heard: [])?.title == "Same")  // nothing else left
    }

    @Test func asksEverySongOnceBeforeAgain() {
        var d = ShuffleDiscovery()
        let seeds = [song("a", "A"), song("b", "B")]
        #expect(d.nextSeed(seeds)?.title == "a")
        #expect(d.nextSeed(seeds)?.title == "b")
        #expect(d.nextSeed(seeds) == nil)
        #expect(d.nextSeed(seeds)?.title == "a")
        // Its copy plays for it by now: the same song.
        var copy = song("a", "A", id: "copy")
        copy.extra["substituteFor"] = seeds[0].id
        #expect(d.nextSeed([copy, seeds[1]])?.title == "b")
    }
}
