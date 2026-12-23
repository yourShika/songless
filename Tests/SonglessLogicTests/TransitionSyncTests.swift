import Foundation
import Testing
@testable import SonglessLogic

/// Flow's transitions on the hub (collection "transition", hub/PROTOCOL.md 7a): the ledger's newest-wins rules, no echo,
/// removals and transitions from before the ledger. The C# twin is windows/tests/OpenMusic.Core.Tests/
/// TransitionSyncTests.cs; both read Fixtures/transition-sync.json.
@Suite struct TransitionSyncTests {
    private static let t0: Int64 = 1_773_518_400_000
    private let echo = TransitionChoice(style: .echo, beats: 4, outShift: -2)
    private let blend = TransitionChoice(style: .blend, beats: 16)
    private let cut = TransitionChoice(style: .cut, beats: 8)

    /// A record from another device: its id, time, and the transition (nil: a reset).
    private typealias Incoming = (id: String, at: Int64, choice: TransitionChoice?)

    /// PlaybackSettings' two lists with a ledger watching them, as HubTransitions does on the iPhone (a class, so
    /// `#expect` can call what changes it).
    private final class Device {
        var songs: [String: TransitionChoice] = [:]
        var pairs: [String: TransitionChoice] = [:]
        var ledger = TransitionLedger()
        var now: Int64 = TransitionSyncTests.t0
        var sent = 0

        init(songs: [String: TransitionChoice] = [:], pairs: [String: TransitionChoice] = [:], ledger: TransitionLedger = TransitionLedger()) {
            self.songs = songs
            self.pairs = pairs
            self.ledger = ledger
            look()
        }

        func look() {
            if ledger.observe(songs: songs, pairs: pairs, now: now) { sent += 1 }
        }

        func set(_ choice: TransitionChoice?, after song: String) {
            songs[song] = choice
            if choice != nil, songs.count > TransitionLedger.maxSongs, let first = songs.keys.first(where: { $0 != song }) { songs[first] = nil }
            look()
        }

        func set(_ choice: TransitionChoice?, pair: String) {
            pairs[pair] = choice
            look()
        }

        /// Another device's records, as HubTransitions.apply hands them on. Returns how many were taken.
        @discardableResult
        func receive(_ records: [Incoming]) -> Int {
            look()
            let before = songs.count
            var taken = 0
            for record in records {
                guard let outcome = ledger.receive(id: record.id, updatedAt: record.at, deleted: record.choice == nil, choice: record.choice)
                else { continue }
                taken += 1
                switch outcome.kind {
                case .song: songs[outcome.key] = outcome.choice
                case .pair: pairs[outcome.key] = outcome.choice
                }
            }
            while songs.count > max(TransitionLedger.maxSongs, before), let first = songs.keys.first(where: { key in
                !records.contains { $0.id == TransitionLedger.id(.song, key) }
            }) {
                songs[first] = nil
            }
            look()
            return taken
        }

        func pending(_ known: [String: Int64] = [:]) -> [TransitionLedger.Record] {
            ledger.pending(known: known, songs: songs, pairs: pairs)
        }
    }

    // MARK: The shared fixture

    private struct Fixture: Decodable {
        struct Record: Decodable {
            var collection: String
            var id: String
            var updatedAt: Int64
            var deleted: Bool?
            var data: TransitionChoice?
        }
        struct Rule: Decodable {
            var name: String
            var updatedAt: Int64
            var deleted: Bool
            var changed: Int64?
            var removed: Int64?
            var takes: Bool
        }
        var records: [Record]
        var rules: [Rule]
    }

    private func shared() throws -> Fixture {
        try JSONDecoder().decode(Fixture.self, from: fixture("transition-sync"))
    }

    @Test func theRulesMatchThePCs() throws {
        let rules = try shared().rules
        #expect(rules.count >= 10)
        for rule in rules {
            let takes = TransitionLedger.takes(updatedAt: rule.updatedAt, deleted: rule.deleted, changed: rule.changed, removed: rule.removed)
            #expect(takes == rule.takes, "\(rule.name)")
        }
    }

    @Test func theRecordsReadAsThePCWritesThem() throws {
        let records = try shared().records
        let device = Device()
        var incoming: [Incoming] = records.map { record in
            (id: record.id, at: record.updatedAt, choice: record.deleted == true ? nil : record.data)
        }
        incoming.append((id: "song:spotify:c", at: 1, choice: cut))  // older than the removal before it
        let taken = device.receive(incoming)
        #expect(taken == 3)
        #expect(device.songs["youtubeMusic:yt1"] == echo)
        let pair = try #require(device.pairs["youtubeMusic:a>spotify:b"])
        #expect(pair.style == .blend && pair.beats == 8 && pair.inShift == 4)
        #expect(pair.mix?.volume == .overlap)
        #expect(pair.mix?.customEQ?.a.points.count == 2)
        #expect(device.songs["spotify:c"] == nil)
        #expect(device.ledger.removals["song:spotify:c"] == 1_773_518_520_000)
        #expect(device.sent == 0)
        // The record's data is the TransitionChoice JSON the backup keeps.
        let data = try JSONEncoder().encode(echo)
        #expect(try JSONDecoder().decode(TransitionChoice.self, from: data) == echo)
        let backup = #"{"youtubeMusic:yt1":{"style":"echo","beats":4,"outShift":-2}}"#
        #expect(try JSONDecoder().decode([String: TransitionChoice].self, from: Data(backup.utf8))["youtubeMusic:yt1"] == echo)
    }

    /// What the editor keeps for a pair (the way, and which Flow) goes along, and a change of only that is a change.
    @Test func aKeptWayOfFlowIsCarried() throws {
        let kept = TransitionChoice(blend: .harmonic, version: .experimental)
        let phone = Device()
        phone.set(TransitionChoice(), pair: "spotify:a>spotify:b")
        phone.now += 1
        phone.set(kept, pair: "spotify:a>spotify:b")
        #expect(phone.sent == 2)
        let record = try #require(phone.pending().first)
        #expect(record.updatedAt == Self.t0 + 1)
        // As it travels.
        let data = try JSONEncoder().encode(try #require(record.choice))
        let there = Device()
        #expect(there.receive([(id: record.id, at: record.updatedAt, choice: try JSONDecoder().decode(TransitionChoice.self, from: data))]) == 1)
        #expect(there.pairs["spotify:a>spotify:b"] == kept)
        #expect(there.sent == 0)
    }

    @Test func recordIDsNameTheKind() {
        #expect(TransitionLedger.id(.song, "youtubeMusic:x") == "song:youtubeMusic:x")
        #expect(TransitionLedger.id(.pair, "youtubeMusic:x>spotify:y") == "pair:youtubeMusic:x>spotify:y")
        #expect(TransitionLedger.parse("pair:a>b")?.kind == .pair)
        #expect(TransitionLedger.parse("pair:a>b")?.key == "a>b")
        #expect(TransitionLedger.parse("song:youtubeMusic:x")?.key == "youtubeMusic:x")
        #expect(TransitionLedger.parse("mood:x") == nil)
        #expect(TransitionLedger.parse("song:") == nil)
        #expect(TransitionLedger.parse("song") == nil)
    }

    // MARK: Changes here

    @Test func changesAndResetsHereGetTheirTimeAndGoOut() {
        let device = Device()
        device.set(echo, after: "youtubeMusic:a")
        device.now += 1000
        device.set(blend, pair: "youtubeMusic:a>youtubeMusic:b")
        #expect(device.sent == 2)
        #expect(device.ledger.changes["song:youtubeMusic:a"] == Self.t0)
        #expect(device.pending().map(\.id) == ["song:youtubeMusic:a", "pair:youtubeMusic:a>youtubeMusic:b"])

        // A reset is a removal, later than the change it undoes, even when the clock went back.
        device.now = Self.t0 - 5000
        device.set(nil, after: "youtubeMusic:a")
        #expect(device.ledger.changes["song:youtubeMusic:a"] == nil)
        #expect(device.ledger.removals["song:youtubeMusic:a"] == Self.t0 + 1)
        let removal = device.pending(["pair:youtubeMusic:a>youtubeMusic:b": Self.t0 + 1000])
        #expect(removal == [TransitionLedger.Record(id: "song:youtubeMusic:a", updatedAt: Self.t0 + 1, choice: nil)])

        // Set again: a change after the removal, and the removal is gone.
        device.now = Self.t0 + 2000
        device.set(cut, after: "youtubeMusic:a")
        #expect(device.ledger.changes["song:youtubeMusic:a"] == Self.t0 + 2000)
        #expect(device.ledger.removals["song:youtubeMusic:a"] == nil)

        // Looking again without a change sends nothing.
        let before = device.sent
        device.look()
        #expect(device.sent == before)
    }

    @Test func transitionsFromBeforeTheLedgerGoOutOnceWithTheOldestTime() {
        let device = Device(songs: ["youtubeMusic:old": echo], pairs: ["youtubeMusic:a>youtubeMusic:b": blend])
        #expect(device.ledger.changes["song:youtubeMusic:old"] == TransitionLedger.legacyStamp)
        #expect(device.ledger.changes["pair:youtubeMusic:a>youtubeMusic:b"] == TransitionLedger.legacyStamp)
        var known: [String: Int64] = [:]
        let pending = device.pending(known)
        #expect(pending.count == 2 && pending.allSatisfy { $0.updatedAt == TransitionLedger.legacyStamp })
        for record in pending { known[record.id] = record.updatedAt }
        #expect(device.pending(known).isEmpty)

        // Another device's change of it, from any time since, wins (the catch-up comes before the send).
        #expect(device.receive([("song:youtubeMusic:old", Self.t0, cut)]) == 1)
        #expect(device.songs["youtubeMusic:old"] == cut)

        // The next launch keeps the times it saved.
        var again = TransitionLedger(changes: device.ledger.changes, removals: device.ledger.removals)
        let changed = again.observe(songs: device.songs, pairs: device.pairs, now: Self.t0 + 99)
        #expect(!changed)
        #expect(again.changes["song:youtubeMusic:old"] == Self.t0)
    }

    @Test func aLaunchForgetsTimesOfTransitionsThatAreGone() {
        let saved = TransitionLedger(changes: ["song:youtubeMusic:gone": Self.t0], removals: ["song:youtubeMusic:back": Self.t0])
        let device = Device(songs: ["youtubeMusic:back": echo], ledger: saved)
        #expect(device.ledger.changes["song:youtubeMusic:gone"] == nil)
        #expect(device.ledger.removals["song:youtubeMusic:gone"] == nil)
        // Set again while nothing watched, after its reset: a change of now, later than the reset.
        #expect(device.ledger.changes["song:youtubeMusic:back"] == Self.t0 + 1)
        #expect(device.ledger.removals["song:youtubeMusic:back"] == nil)
    }

    // MARK: Another device's changes

    @Test func newerRecordsWinOlderOnesAreDropped() {
        let device = Device()
        device.set(echo, after: "youtubeMusic:a")
        #expect(device.receive([("song:youtubeMusic:a", Self.t0 - 1, cut)]) == 0)
        #expect(device.songs["youtubeMusic:a"] == echo)
        #expect(device.receive([("song:youtubeMusic:a", Self.t0 + 10, cut)]) == 1)
        #expect(device.songs["youtubeMusic:a"] == cut)
        #expect(device.ledger.changes["song:youtubeMusic:a"] == Self.t0 + 10)

        // A newer edit here wins over what came in, even with this device's clock behind.
        device.set(blend, after: "youtubeMusic:a")
        #expect(device.ledger.changes["song:youtubeMusic:a"] == Self.t0 + 11)
        #expect(device.receive([("song:youtubeMusic:a", Self.t0 + 10, cut)]) == 0)
        #expect(device.songs["youtubeMusic:a"] == blend)
    }

    @Test func onATieTheHubsCopyAndRemovalsWin() {
        let device = Device()
        device.set(echo, after: "youtubeMusic:a")
        device.set(echo, after: "youtubeMusic:b")
        #expect(device.receive([("song:youtubeMusic:a", Self.t0, cut)]) == 1)
        #expect(device.songs["youtubeMusic:a"] == cut)
        #expect(device.receive([("song:youtubeMusic:b", Self.t0, nil)]) == 1)
        #expect(device.songs["youtubeMusic:b"] == nil)
        #expect(device.receive([("song:youtubeMusic:b", Self.t0, blend)]) == 0)
        #expect(device.songs["youtubeMusic:b"] == nil)
    }

    @Test func aRemovalResetsTheTransitionHereAndIsKept() {
        let device = Device()
        device.set(echo, pair: "youtubeMusic:a>youtubeMusic:b")
        #expect(device.receive([("pair:youtubeMusic:a>youtubeMusic:b", Self.t0 + 5, nil)]) == 1)
        #expect(device.pairs.isEmpty)
        #expect(device.ledger.removals["pair:youtubeMusic:a>youtubeMusic:b"] == Self.t0 + 5)
        // A device that was away sends its older one: it stays reset.
        #expect(device.receive([("pair:youtubeMusic:a>youtubeMusic:b", Self.t0 + 1, echo)]) == 0)
        #expect(device.pairs.isEmpty)
        // A removal of one this device never had is remembered, so an older copy can't bring it.
        #expect(device.receive([("song:spotify:never", Self.t0, nil)]) == 1)
        #expect(device.receive([("song:spotify:never", Self.t0 - 1, echo)]) == 0)
        #expect(device.songs["spotify:never"] == nil)
    }

    @Test func whatCameFromTheHubIsntSentBack() {
        let device = Device()
        device.receive([
            ("song:youtubeMusic:a", Self.t0, echo),
            ("pair:youtubeMusic:a>youtubeMusic:b", Self.t0 + 1, blend),
            ("song:youtubeMusic:c", Self.t0 + 2, nil),
            ("mood:x", Self.t0, echo),
        ])
        #expect(device.songs["youtubeMusic:a"] == echo)
        #expect(device.pairs["youtubeMusic:a>youtubeMusic:b"] == blend)
        #expect(device.sent == 0)
        // What the hub was known to have: each record it sent.
        let known = ["song:youtubeMusic:a": Self.t0, "pair:youtubeMusic:a>youtubeMusic:b": Self.t0 + 1, "song:youtubeMusic:c": Self.t0 + 2]
        #expect(device.pending(known).isEmpty)
        #expect(!device.ledger.tracks("mood:x"))
        // An unreadable record changes nothing.
        let unreadable = device.ledger.receive(id: "song:youtubeMusic:a", updatedAt: Self.t0 + 9, deleted: false, choice: nil)
        #expect(unreadable == nil)

        // The same record again (a catch-up from an older revision) changes nothing.
        device.receive([("song:youtubeMusic:a", Self.t0, echo)])
        #expect(device.sent == 0)
        #expect(device.pending(known).isEmpty)

        // An edit here goes out, and only that one.
        device.set(cut, after: "youtubeMusic:a")
        #expect(device.sent == 1)
        #expect(device.pending(known).map(\.id) == ["song:youtubeMusic:a"])
    }

    @Test func theCapsPushOutTheOldestWithoutResettingThemElsewhere() {
        var songs: [String: TransitionChoice] = [:]
        for i in 0..<TransitionLedger.maxSongs { songs["youtubeMusic:s\(i)"] = echo }
        let device = Device(songs: songs)
        #expect(device.receive([("song:youtubeMusic:new", Self.t0, cut)]) == 1)
        #expect(device.songs.count == TransitionLedger.maxSongs)
        #expect(device.songs["youtubeMusic:new"] == cut)
        #expect(device.ledger.removals.isEmpty)
        #expect(device.ledger.changes.count == TransitionLedger.maxSongs)

        // An edit here past the cap: the pushed-out one isn't sent as a reset.
        device.set(blend, after: "youtubeMusic:mine")
        #expect(device.ledger.removals.isEmpty)
        #expect(!device.pending().contains { $0.choice == nil })
    }

    @Test func overTheCapAResetIsStillAResetEverywhere() {
        var songs: [String: TransitionChoice] = [:]
        for i in 0..<TransitionLedger.maxSongs { songs["youtubeMusic:s\(i)"] = echo }
        let device = Device(songs: songs)
        // A restored backup joins its transitions without the cap.
        for i in 0..<500 { device.songs["youtubeMusic:b\(i)"] = blend }
        device.look()
        #expect(device.songs.count == TransitionLedger.maxSongs + 500)

        // Set back to the default: a reset the other devices take too, though the list is still over the cap.
        device.now += 1
        device.set(nil, after: "youtubeMusic:s3")
        #expect(device.ledger.removals["song:youtubeMusic:s3"] == Self.t0 + 1)
        #expect(device.pending().contains { $0.id == "song:youtubeMusic:s3" && $0.choice == nil })

        // One set here takes off the oldest to make room: not a reset.
        device.now += 1
        device.set(cut, after: "youtubeMusic:mine")
        #expect(device.ledger.removals.count == 1)
        #expect(device.songs.count == TransitionLedger.maxSongs + 499)

        // Records from another device past the cap: what makes room for them isn't a reset either.
        #expect(device.receive([("song:youtubeMusic:theirs", Self.t0 + 3, echo)]) == 1)
        #expect(device.songs.count == TransitionLedger.maxSongs + 499)
        #expect(device.songs["youtubeMusic:theirs"] == echo)
        #expect(device.ledger.removals.count == 1)
    }

    @Test func removalsAreCapped() {
        let device = Device()
        let removals: [Incoming] = (0..<(TransitionLedger.maxRemovals + 10)).map { i in
            (id: "song:youtubeMusic:r\(i)", at: Self.t0 + Int64(i), choice: nil)
        }
        device.receive(removals)
        #expect(device.ledger.removals.count == TransitionLedger.maxRemovals)
        #expect(device.ledger.removals["song:youtubeMusic:r0"] == nil)
        #expect(device.ledger.removals["song:youtubeMusic:r\(TransitionLedger.maxRemovals + 9)"] != nil)
    }

    @Test func idsTheHubWouldRefuseStayHere() {
        let device = Device()
        device.set(echo, after: "youtubeMusic:" + String(repeating: "x", count: 300))
        device.set(echo, after: "youtubeMusic:short")
        #expect(device.pending().map(\.id) == ["song:youtubeMusic:short"])
    }
}
