import Foundation
import Testing
@testable import SonglessLogic

private func date(_ seconds: Int64) -> Date { Date(timeIntervalSince1970: TimeInterval(seconds)) }

/// One playlist changed on two devices, versions and deleted playlists that are kept, and versions in whole seconds.
/// The Windows twin is windows/tests/OpenMusic.Core.Tests/MixMergeTests.cs; both read Fixtures/mix-merge.json.
@Suite struct MixMergeTests {
    private struct Cases: Decodable {
        struct Version: Decodable {
            var version: Int64
            var title: String
            var about: String?
            var cover: String?
            var pinned: Int64?
            var songs: [String]

            func mix(_ id: UUID) -> Mix {
                var mix = Mix(id: id, title: title, tracks: songs.map { song($0, id: $0) }, created: date(1))
                mix.updated = date(version)
                mix.about = about
                mix.cover = cover.map { Data($0.utf8) }
                mix.pinned = pinned.map(date)
                return mix
            }
        }
        struct Merge: Decodable {
            var name: String
            var base: Version?
            var local: Version
            var remote: Version
            var now: Int64
            var expect: Version
        }
        struct Arrival: Decodable {
            var name: String
            var known: Int64
            var madeFrom: Int64?
            var own: Bool
            var local: Version?
            var remote: Version
            var expect: String
        }
        /// A change by an app that doesn't know parts.
        struct OldApp: Decodable {
            var name: String
            var songParts: Int
            var coverPart: Bool
            var coverApart: Bool?
            var madeFrom: Int64?
            var common: Version
            var local: Version
            var remote: Version
            var now: Int64
            var unseen: String
            var arrival: String
            var expect: Version?
        }
        struct Replaced: Decodable {
            struct Step: Decodable {
                var now: Int64
                var from: Version
                var to: Version
                var fromHub: Bool
            }
            var name: String
            var steps: [Step]
            /// The songs of the versions kept, the newest first.
            var expect: [String]
        }
        struct Dated: Decodable {
            var name: String
            var version: Int64
            var known: Int64
            var hubNow: Int64
            var expect: Int64
        }
        var merges: [Merge]
        var arrivals: [Arrival]
        var oldApps: [OldApp]
        var replaced: [Replaced]
        var versions: [Dated]
    }

    private let id = UUID()

    @Test func mergesAsTheSharedCasesSay() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("mix-merge"))
        #expect(cases.merges.count >= 17)
        for c in cases.merges {
            let merged = MixMerge.merge(base: c.base.map { MixSnapshot($0.mix(id)) }, local: c.local.mix(id), remote: c.remote.mix(id), now: date(c.now))
            let expected = c.expect.mix(id)
            #expect(merged.tracks.map(\.providerID) == c.expect.songs, "\(c.name)")
            #expect(merged.title == expected.title && merged.about == expected.about && merged.cover == expected.cover
                && merged.pinned == expected.pinned, "\(c.name)")
            #expect(merged.version == c.expect.version, "\(c.name)")
        }
    }

    @Test func arrivalsAsTheSharedCasesSay() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("mix-merge"))
        #expect(cases.arrivals.count >= 10)
        for c in cases.arrivals {
            let arrival = MixMerge.arrival(of: c.remote.mix(id), madeFrom: c.madeFrom, own: c.own, local: c.local?.mix(id), known: c.known)
            #expect(arrival.rawValue == c.expect, "\(c.name)")
        }
    }

    @Test func anAppWithoutPartsLosesNothingItDidNotHave() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("mix-merge")).oldApps
        #expect(cases.count >= 10)
        for c in cases {
            let common = MixSnapshot(c.common.mix(id)), local = c.local.mix(id), remote = c.remote.mix(id)
            let unseen = MixMerge.unseen(by: remote, madeFrom: c.madeFrom, coverApart: c.coverApart == true, songParts: c.songParts, coverPart: c.coverPart)
            #expect(unseen.rawValue == c.unseen, "\(c.name)")
            let arrival = MixMerge.arrival(of: remote, madeFrom: c.madeFrom, own: false, local: local, known: c.common.version, unseen: unseen)
            #expect(arrival.rawValue == c.arrival, "\(c.name)")
            guard let expected = c.expect?.mix(id) else { continue }
            let merged = MixMerge.merge(base: MixMerge.base(common, for: remote, unseen: unseen), local: local, remote: remote, now: date(c.now))
            #expect(merged.hasSameContent(as: expected) && merged.version == expected.version, "\(c.name): \(merged.tracks.map(\.providerID))")
        }
    }

    @Test func replacedVersionsAsTheSharedCasesSay() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("mix-merge")).replaced
        #expect(cases.count >= 5)
        for c in cases {
            var kept: [KeptMix] = []
            for step in c.steps { kept = KeptMix.replacing(step.from.mix(id), with: step.to.mix(id), in: kept, fromHub: step.fromHub, now: date(step.now)) }
            #expect(KeptMix.versions(of: id, in: kept).map { $0.mix.tracks.map(\.providerID).joined(separator: " ") } == c.expect, "\(c.name)")
            #expect(try Mix.decoder.decode([KeptMix].self, from: Mix.encoder.encode(kept)) == kept)
        }
    }

    @Test func aDateAheadOfTheHubIsCorrected() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("mix-merge")).versions
        #expect(cases.count >= 6)
        for c in cases { #expect(Mix.version(c.version, after: c.known, hubNow: c.hubNow) == c.expect, "\(c.name)") }
    }

    @Test func aVersionIsAlwaysLaterThanTheOneBefore() {
        #expect(Mix.later(than: date(100), now: date(200)) == date(200))
        // The same second, and a clock that is behind.
        #expect(Mix.later(than: date(100), now: date(100).addingTimeInterval(0.9)) == date(101))
        #expect(Mix.later(than: date(100).addingTimeInterval(0.5), now: date(40)) == date(101))
        #expect(Mix.later(than: .distantPast, now: date(200)) == date(200))
    }

    @Test func snapshotsKeepWhatMergingNeeds() throws {
        var mix = Mix(title: "Road", tracks: [song("A", id: "a")], created: date(5))
        mix.cover = Data("one".utf8)
        let snapshot = MixSnapshot(mix)
        // FNV-1a of "one"; the Windows test has the same.
        #expect(snapshot.cover == "1a08aa1921ca5caf")
        #expect(snapshot.songs == ["youtubeMusic:a"])
        #expect(try JSONDecoder().decode(MixSnapshot.self, from: JSONEncoder().encode(snapshot)) == snapshot)
        mix.cover = Data()
        #expect(MixSnapshot(mix).cover == nil)
    }

    // MARK: Kept for a month

    private func mix(_ songs: String..., id: UUID) -> Mix { Mix(id: id, title: "Road", tracks: songs.map { song($0, id: $0) }, created: date(1)) }

    @Test func deletedPlaylistsAreKeptForAMonth() throws {
        let other = UUID()
        var kept = KeptMix.deleting(mix("a", id: id), in: [], now: date(0))
        kept = KeptMix.deleting(mix("b", id: other), in: kept, now: date(86_400))
        #expect(KeptMix.deleted(kept).map(\.mix.id) == [other, id])
        // Deleted again after it was restored: once, with what it had then.
        kept = KeptMix.deleting(mix("a", "c", id: id), in: kept, now: date(2 * 86_400))
        #expect(KeptMix.deleted(kept).map(\.mix.id) == [id, other])
        #expect(KeptMix.deleted(kept)[0].mix.tracks.count == 2)
        #expect(KeptMix.deleted(kept)[0].daysLeft(now: date(2 * 86_400)) == 30)
        #expect(KeptMix.current(kept, now: date(31 * 86_400 + 1)).map(\.mix.id) == [id])
        #expect(KeptMix.current(kept, now: date(32 * 86_400)).isEmpty)
        #expect(try Mix.decoder.decode([KeptMix].self, from: Mix.encoder.encode(kept)) == kept)
    }

    @Test func replacedVersionsAreKeptOncePerBurst() {
        let a = mix("a", id: id), ab = mix("a", "b", id: id), abc = mix("a", "b", "c", id: id)
        // A pin or a new date alone is no other version.
        #expect(KeptMix.replacing(a, with: a, in: [], fromHub: true, now: date(0)).isEmpty)
        var kept = KeptMix.replacing(a, with: ab, in: [], fromHub: true, now: date(0))
        // Song after song arriving: what was there before them is kept, not each step.
        kept = KeptMix.replacing(ab, with: abc, in: kept, fromHub: true, now: date(60))
        #expect(KeptMix.versions(of: id, in: kept).map(\.mix.tracks.count) == [1])
        // Changes made here are kept whatever came before, but not twice.
        kept = KeptMix.replacing(ab, with: abc, in: kept, fromHub: false, now: date(61))
        kept = KeptMix.replacing(ab, with: abc, in: kept, fromHub: false, now: date(62))
        #expect(KeptMix.versions(of: id, in: kept).map(\.mix.tracks.count) == [2, 1])
        // At most ten, the oldest go.
        for n in 0..<12 {
            kept = KeptMix.replacing(mix("n\(n)", id: id), with: a, in: kept, fromHub: true, now: date(Int64(1000 * (n + 1))))
        }
        let versions = KeptMix.versions(of: id, in: kept)
        #expect(versions.count == 10)
        #expect(versions.first?.mix.tracks.first?.providerID == "n11")
        #expect(versions.last?.mix.tracks.first?.providerID == "n2")
    }
}

/// Plays taken out of the statistics, here and on other devices. The Windows twin is PlayRemovalsTests.cs; both read
/// Fixtures/play-removals.json.
@Suite struct PlayRemovalsTests {
    private struct Cases: Decodable {
        struct Step: Decodable {
            var now: Int64
            var remove: [String]?
            var restore: [String]?
            var clear: Bool?
            var remoteRemoval: String?
            var at: Int64?
            var remoteClear: Int64?
        }
        struct Accept: Decodable {
            var play: String
            var version: Int64?
            var counts: Bool
        }
        struct Case: Decodable {
            var name: String
            var log: [String]
            var steps: [Step]
            var expectLog: [String]
            var expectCleared: Int64?
            var expectRemoved: [String]
            var expectUnsynced: [String]
            var accepts: [Accept]?
        }
        var cases: [Case]
    }

    /// "a@1000", or "a@1000/5001" when put back.
    private func play(_ text: String) -> PlayRecord {
        let parts = text.split(separator: "/")
        let id = parts[0].split(separator: "@")
        var play = PlayRecord(track: song(String(id[0]), id: String(id[0])), at: date(Int64(id[1])!), seconds: 100)
        if parts.count > 1 { play.restored = date(Int64(parts[1])!) }
        return play
    }

    private func text(_ play: PlayRecord) -> String {
        "\(play.track.providerID)@\(play.second)" + (play.restored.map { "/\(Int64($0.timeIntervalSince1970))" } ?? "")
    }

    private func short(_ id: String) -> String { id.replacingOccurrences(of: "youtubeMusic:", with: "") }

    @Test func aHubThatStartedAgainGetsRemovalsItDoesNotHave() {
        var removals = PlayRemovals()
        let log = [play("a@1000"), play("b@2000")]
        removals.remove([log[0]], now: date(5000))
        removals.remove([log[1]], now: date(5000))
        removals.markSynced(removals.unsynced)
        #expect(removals.unsynced.isEmpty)
        let there = log[0].id
        removals.hubStartedOver { $0 == there ? 5000 : nil }
        #expect(removals.unsynced.map(\.id) == [log[1].id])
        // It still has the play itself, from before the removal: that is no removal.
        removals.markSynced(removals.unsynced)
        removals.hubStartedOver { $0 == there ? 1000 : 5000 }
        #expect(removals.unsynced.map(\.id) == [there])
        #expect(removals.unsyncedClear == nil)

        removals.clear([], now: date(6000))
        removals.markClearSynced(6000)
        removals.hubStartedOver { _ in 6000 }
        #expect(removals.unsyncedClear == nil)
        removals.hubStartedOver { _ in nil }
        #expect(removals.unsyncedClear == 6000)
        // An earlier clear there isn't this one.
        removals.markClearSynced(6000)
        removals.hubStartedOver { _ in 5999 }
        #expect(removals.unsyncedClear == 6000)
    }

    @Test func whatTheNewLibraryHasIsStillKnown() {
        var restart = HubRestart()
        restart.took("mix", id: "A", at: 5_000)
        restart.took("mix", id: "B", at: 4_000)
        restart.took("play", id: "C", at: 4_000)
        #expect(restart.stillKnown(["A": 5, "B": 9, "C": 7], in: "mix", unit: 1000) == ["A": 5, "B": 4])
        #expect(restart.time("play", id: "C") == 4_000)
        #expect(restart.time("mix", id: "C") == nil)
    }

    @Test func removalsAsTheSharedCasesSay() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("play-removals")).cases
        #expect(cases.count >= 12)
        for c in cases {
            var log = c.log.map(play)
            var removals = PlayRemovals()
            for step in c.steps {
                let now = date(step.now)
                var gone: [PlayRecord] = []
                if let ids = step.remove {
                    gone = log.filter { play in ids.contains { $0 == "\(play.track.providerID)@\(play.second)" } }
                    removals.remove(gone, now: now)
                }
                if step.clear == true {
                    gone = log
                    removals.clear(log, now: now)
                }
                if let ids = step.restore { for id in ids { PlayRecord.insert(removals.restoring(play(id), now: now), into: &log) } }
                if let id = step.remoteRemoval { gone = removals.applyRemoval(id: "youtubeMusic:" + id, at: step.at!, log: log, now: now) }
                if let before = step.remoteClear { gone = removals.applyClear(before: before, log: log, now: now) }
                log.removeAll { play in gone.contains { $0.id == play.id } }
            }
            #expect(log.map(text) == c.expectLog, "\(c.name)")
            #expect(removals.cleared == c.expectCleared, "\(c.name)")
            #expect(removals.removed.map { short($0.id) + "=\($0.removed)" } == c.expectRemoved, "\(c.name)")
            #expect(removals.unsynced.map { short($0.id) } == c.expectUnsynced, "\(c.name)")
            for a in c.accepts ?? [] {
                let p = play(a.play)
                #expect(removals.accepts(song: p.track.id, at: p.second, version: a.version ?? p.second) == a.counts, "\(c.name): \(a.play)")
            }
            // A whole log at once, as at launch.
            #expect(removals.accepted(c.log.map(play)) == c.log.map(play).filter(removals.accepts), "\(c.name)")
            #expect(try JSONDecoder().decode(PlayRemovals.self, from: JSONEncoder().encode(removals)) == removals)
        }
    }

    @Test func whatTheHubHasIsNotSentAgain() {
        var removals = PlayRemovals()
        removals.remove([play("a@1000"), play("b@2000")], now: date(5000))
        let first = removals.unsynced
        // Removed again (put back meanwhile) while the first removal was on its way: the later one still goes.
        removals.remove([play("a@1000/5001")], now: date(5000))
        removals.markSynced(first)
        #expect(removals.unsynced.map(\.removed) == [5001])
        removals.clear([], now: date(6000))
        #expect(removals.unsynced.isEmpty)
        #expect(removals.unsyncedClear == 6000)
        removals.markClearSynced(5999)
        #expect(removals.unsyncedClear == 6000)
        removals.markClearSynced(6000)
        #expect(removals.unsyncedClear == nil)
    }
}
