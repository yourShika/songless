import Foundation
import SonglessLogic
import Testing
@testable import SonglessHubKit

/// The shared match of the listener's own files. The Windows twin is windows/tests/OpenMusic.Core.Tests/OwnLinkTests.cs;
/// both read Fixtures/shared-records.json, own.
@MainActor
@Suite struct OwnRecordsTests {
    private struct Cases: Decodable {
        struct Local: Decodable { var song: ServiceSong?, none: Bool?, by: String, at: Int64 }
        struct Shared: Decodable { var updatedAt: Int64, data: OwnLink }
        struct Expect: Decodable { var link: String?, by: String?, writes: Bool, mayLookUp: Bool }
        struct Case: Decodable { var name: String, local: Local?, shared: Shared?, removedAt: Int64?, expect: Expect }
        var own: [Case]
    }

    private func match(_ local: Cases.Local?) -> OwnMatch? { local.map { OwnMatch(song: $0.song?.track, byHand: $0.by == "hand", at: $0.at) } }

    private func check(_ match: OwnMatch?, _ expect: Cases.Expect, _ name: String) {
        #expect(match.map { $0.song?.id ?? "none" } == expect.link, "\(name)")
        #expect(match.map { $0.byHand ? "hand" : "auto" } == expect.by, "\(name)")
        #expect((match == nil) == expect.mayLookUp, "\(name)")
    }

    @Test func aChosenMatchGoesBeforeAFoundOne() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: SharedRecordsTests.fixture("shared-records")).own
        #expect(cases.count >= 19)
        for c in cases {
            let (match, writes) = OwnLink.settled(here: match(c.local), shared: c.shared.flatMap { $0.data.match(changedAt: $0.updatedAt) }, removedAt: c.removedAt)
            check(match, c.expect, c.name)
            #expect(writes == c.expect.writes, "\(c.name)")
        }
    }

    /// The same through a real collection.
    @Test func theCollectionSettlesTheSame() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: SharedRecordsTests.fixture("shared-records")).own
        for c in cases {
            let store = SharedRecordStore(directory: nil, now: { 1_798_009_000_000 }), own = store[.own]
            if let shared = c.shared { own.take(["local:a": .init(shared.data, at: shared.updatedAt)]) }
            if let removed = c.removedAt {
                own.take(["local:a": .init(OwnLink(OwnMatch(song: nil, byHand: false, at: 1), at: 1000), at: 1000)])
                own.take(["local:a": .init(nil, at: removed)])
            }
            check(own.settle("local:a", here: match(c.local)), c.expect, c.name)
            #expect((own.changedAt("local:a") == 1_798_009_000_000) == c.expect.writes, "\(c.name)")
            // Once settled it stays that way.
            check(own.settle("local:a", here: match(c.local)), c.expect, c.name)
        }
    }

    @Test func aRecordSaysNothingAboutTheFile() throws {
        let store = SharedRecordStore(directory: nil, now: { 5000 }), own = store[.own]
        let song = Track(providerID: "1", provider: .youtubeMusic, title: "Testton 1", artists: [ArtistRef(name: "Testkünstler")], duration: 201,
                         artwork: Artwork(url: URL(string: "https://i.ytimg.com/vi/x/hqdefault.jpg")))
        #expect(own.set(OwnMatch(song: song, byHand: false, at: 5), for: "local:a") == .saved)
        #expect(own.match("local:a") == OwnMatch(song: song, byHand: false, at: 5))
        let data = try JSONEncoder().encode(#require(own["local:a"]))
        let fields = try #require(try JSONSerialization.jsonObject(with: data) as? [String: Any])
        #expect(Set(fields.keys) == ["song", "by", "at"])
        // No match, on purpose; one that is found later leaves it alone.
        own.set(OwnMatch(song: nil, byHand: true, at: 6), for: "local:a")
        #expect(own.set(OwnMatch(song: song, byHand: false, at: 7), for: "local:a") == .unchanged)
        #expect(own.match("local:a")?.song == nil && own.match("local:a")?.byHand == true)
    }

    @Test func aPrivateSessionSharesOnlyWhatIsChosen() {
        let store = SharedRecordStore(directory: nil, now: { 5000 }), own = store[.own]
        store.isPrivate = { true }
        let song = Track(providerID: "1", provider: .soundcloud, title: "Testton 1")
        #expect(own.set(OwnMatch(song: song, byHand: false, at: 5), for: "local:a") == .paused)
        #expect(own.set(OwnMatch(song: song, byHand: true, at: 5), for: "local:a") == .saved)
    }

    /// A song that came from another device, whose file never was here.
    @Test func whatASongBroughtAlongCountsLast() {
        let store = SharedRecordStore(directory: nil, now: { 5000 }), own = store[.own]
        let song = Track(providerID: "a", provider: .local, title: "Testton 1", extra: [OwnShare.linkKey: "youtubeMusic:1"])
        #expect(own.match(of: song, here: nil)?.song?.id == "youtubeMusic:1")
        let there = Track(providerID: "2", provider: .youtubeMusic, title: "Testton 1")
        own.set(OwnMatch(song: there, byHand: true, at: 5), for: song.id)
        #expect(own.match(of: song, here: nil)?.song?.id == "youtubeMusic:2")
        own.remove(song.id)
        #expect(own.match(of: song, here: nil) == nil)
        #expect(own.match(of: there, here: nil) == nil)
    }
}
