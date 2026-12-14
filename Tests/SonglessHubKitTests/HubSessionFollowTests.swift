import Testing
@testable import SonglessHubKit

/// What was heard last goes on where the listener is (hub/PROTOCOL.md 9a). The hub's SessionFollowTests checks the same
/// cases.
struct HubSessionFollowTests {
    private func state(_ playedAt: Int64?, playing: Bool = false, empty: Bool = false) -> HubPlaybackState {
        HubPlaybackState(track: empty ? nil : HubTrack(id: "t", provider: "youtubeMusic", title: "T"), positionMs: 0,
                         isPlaying: playing, playedAt: playedAt)
    }

    private func source(_ playedAt: Int64?, _ others: [String: HubPlaybackState], playing: Bool = false) -> String? {
        HubSessionFollow.source(isPlaying: playing, playedAt: playedAt, others: others)
    }

    @Test func theDeviceUsedLastIsGoneOnWith() {
        #expect(source(100, ["pc": state(300), "tv": state(200)]) == "pc")
        #expect(source(nil, ["pc": state(300)]) == "pc")
        #expect(source(400, ["pc": state(300)]) == nil)
        #expect(source(300, ["pc": state(300)]) == nil)
        #expect(source(100, ["pc": state(300), "tv": state(200, playing: true)]) == nil)
        #expect(source(100, ["pc": state(300)], playing: true) == nil)
        #expect(source(100, ["pc": state(300, empty: true), "tv": state(nil)]) == nil)
        #expect(source(100, ["b": state(300), "a": state(300)]) == "a")
    }

    @Test func aPausedDeviceIsHeldForAWhile() {
        let holds = HubSessionFollow.holdsMs
        #expect(HubSessionFollow.holds(state(0, playing: true), since: 0, now: 10_000_000))
        #expect(HubSessionFollow.holds(state(1000), since: 0, now: 1000 + holds - 1))
        #expect(!HubSessionFollow.holds(state(1000), since: 0, now: 1000 + holds))
        #expect(HubSessionFollow.holds(state(1000), since: 5000, now: 1000 + holds))
    }

    @Test func aWindowIsFoundInTheQueue() {
        #expect(HubSessionFollow.place(in: ["a", "b", "c", "d"], of: ["b", "c"], index: 1) == 2)
        #expect(HubSessionFollow.place(in: ["a", "b", "a", "c"], of: ["a", "c"], index: 1) == 3)
        #expect(HubSessionFollow.place(in: ["a", "b", "c"], of: ["b", "d"], index: 0) == nil)
        #expect(HubSessionFollow.place(in: ["a"], of: ["a", "b"], index: 0) == nil)
        #expect(HubSessionFollow.place(in: ["a"], of: ["a"], index: 1) == nil)
        #expect(HubSessionFollow.place(in: ["a"], of: [], index: 0) == nil)
    }

    @Test func onlyWhatTheListenerDoesCountsAsUse() {
        var clock = HubSessionClock(playedAt: 50)
        func seen(_ song: String, _ queue: String, _ at: Int64, _ playing: Bool, _ now: Int64) -> Bool {
            clock.seen(song: song, queue: queue, positionMs: at, isPlaying: playing, now: now)
        }
        #expect(!seen("a", "q", 10_000, false, 1000))
        #expect(clock.playedAt == 50)
        #expect(!seen("a", "q", 10_900, false, 1100))
        #expect(seen("a", "q", 20_000, false, 1200))
        #expect(seen("a", "r", 20_000, false, 1300))
        #expect(seen("b", "r", 0, false, 1400))
        #expect(clock.playedAt == 1400)
        #expect(seen("b", "r", 0, true, 1500))
        #expect(seen("b", "r", 0, true, 1600))
        #expect(seen("b", "r", 0, false, 1700))
        #expect(!seen("b", "r", 0, false, 1800))
        #expect(clock.playedAt == 1700)
        clock.took(song: "c", queue: "s", positionMs: 5000, playedAt: 900)
        #expect(!seen("c", "s", 5000, false, 1900))
        #expect(clock.playedAt == 900)
        let emptied = clock.cleared(now: 2000), again = clock.cleared(now: 2100)
        #expect(emptied && !again)
        #expect(clock.playedAt == 2000)
        var fresh = HubSessionClock()
        let moved = fresh.cleared(now: 10)
        #expect(!moved)
    }
}
