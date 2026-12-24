import Foundation
import Testing
@testable import SonglessHubKit

/// Songless playlists as records: one each, in parts when they are large. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/MixRecordsTests.cs, with the same records.
@Suite struct HubMixRecordsTests {
    private let id = "6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162"

    private func tracks(_ count: Int, _ prefix: String = "s", long: Int = 0) -> [HubTrack] {
        (0..<count).map { HubTrack(id: "\(prefix)\($0)", provider: "spotify", title: "Song \($0)" + String(repeating: "x", count: long), durationMs: 200_000) }
    }

    private func mix(_ tracks: [HubTrack], cover: Data? = nil) -> HubSharedMix {
        HubSharedMix(title: "Road Trip", tracks: tracks, created: 1_765_000_000_250, updated: 1_765_396_795_000, about: "For the car", cover: cover,
                     pinned: 1_765_396_700_000, base: 1_765_396_000_000)
    }

    private func pack(_ mix: HubSharedMix, had: HubMixParts = HubMixParts()) throws -> [HubLibraryRecord] {
        guard case .records(let records) = try HubMixRecords.pack(mix, id: id, had: had) else { throw HubError("tooLarge") }
        return records
    }

    private func unpack(_ records: [HubLibraryRecord], into inbox: inout HubMixInbox) -> HubSharedMix? {
        var result: HubSharedMix?
        for record in records {
            if record.collection == HubMixRecords.partCollection { inbox.take(part: record) }
            if record.collection == HubMixRecords.collection, !record.isDeleted, case .mix(let mix) = inbox.take(mix: record) { result = mix }
        }
        return result
    }

    @Test func anOrdinaryPlaylistIsOneRecord() throws {
        let mix = mix(tracks(3), cover: Data([1, 2, 3]))
        let records = try pack(mix)
        #expect(records.map(\.collection) == ["mix"])
        #expect(records[0].updatedAt == 1_765_396_795_000)
        var inbox = HubMixInbox()
        #expect(unpack(records, into: &inbox) == mix)
        // An app from before says nothing about versions and parts.
        let old = HubLibraryRecord(collection: "mix", id: id, updatedAt: 1, data: .object(["title": .string("Old"), "tracks": .array([]),
                                                                                            "created": .number(1), "updated": .number(1)]))
        #expect(unpack([old], into: &inbox)?.base == nil)
    }

    @Test func aCoverThatDoesNotFitGoesOnItsOwn() throws {
        let cover = Data(repeating: 0x41, count: 330_000)
        let mix = mix(tracks(2400), cover: cover)
        let records = try pack(mix)
        #expect(records.map(\.id) == ["\(id)/cover", id])
        // The record an app from before reads: the whole playlist, only without the cover.
        let bare = try #require(try records[1].data?.decode(HubSharedMix.self))
        #expect(bare.title == "Road Trip" && bare.tracks.count == 2400 && bare.cover == nil && bare.coverApart == true)
        var inbox = HubMixInbox()
        #expect(unpack(records, into: &inbox) == mix)
        // Without that part (a hub that lost it) it still arrives, and says that its cover is missing.
        var empty = HubMixInbox()
        let without = try #require(unpack([records[1]], into: &empty))
        #expect(without.cover == nil && without.coverApart == true && without.tracks.count == 2400)
    }

    @Test func aLargePlaylistGoesInParts() throws {
        let mix = mix(tracks(9000), cover: Data(repeating: 0x41, count: 200_000))
        let records = try pack(mix)
        let sizes = records.map { $0.data.map(HubMixRecords.size) ?? 0 }
        #expect(sizes.allSatisfy { $0 <= HubMixRecords.maxData })
        #expect(records.last?.collection == "mix")
        #expect(records.filter { $0.collection == "mix.part" }.count >= 3)
        // No title: an app from before skips the record and keeps the playlist it has.
        guard case .object(let manifest) = try #require(records.last?.data) else { throw HubError("shape") }
        #expect(manifest["title"] == nil && manifest["name"] == .string("Road Trip") && manifest["count"] == .number(9000))
        var inbox = HubMixInbox()
        #expect(unpack(records, into: &inbox) == mix)
        #expect(inbox.incomplete.isEmpty)
    }

    @Test func missingPartsAreAskedForOnce() throws {
        let mix = mix(tracks(9000))
        let records = try pack(mix)
        var inbox = HubMixInbox()
        // The first part was seen before a restart.
        #expect(unpack(Array(records.dropFirst()), into: &inbox) == nil)
        #expect(inbox.incomplete == [id])
        #expect(unpack(records, into: &inbox) == mix)
        #expect(inbox.incomplete.isEmpty)
        // Parts of another version don't count.
        var stale = records
        stale[0].updatedAt -= 1000
        #expect(unpack(stale, into: &inbox) == nil)
        inbox.giveUp()
        #expect(inbox.incomplete.isEmpty)
    }

    @Test func partsNotNeededAnyMoreAreRemoved() throws {
        var had = HubMixParts()
        for record in try pack(mix(tracks(20_000), cover: Data(repeating: 0x41, count: 600))) {
            if let (mix, key) = HubMixRecords.part(record) {
                #expect(mix == id)
                had.take(key, deleted: record.isDeleted)
            }
        }
        #expect(had.songs >= 3 && had.cover)
        let smaller = try pack(mix(tracks(9000)), had: had)
        let gone = smaller.filter(\.isDeleted).map(\.id)
        #expect(gone.contains("\(id)/cover") && gone.contains("\(id)/\(had.songs - 1)"))
        #expect(smaller.last?.id == id)
        let small = try pack(mix(tracks(3)), had: had)
        #expect(small.filter(\.isDeleted).count == had.songs + 1)
        let removal = HubMixRecords.removal(id: id, at: 5000, had: had)
        #expect(removal.count == had.songs + 2)
        #expect(removal.allSatisfy { $0.isDeleted && $0.updatedAt == 5000 })
        for record in removal { if let (_, key) = HubMixRecords.part(record) { had.take(key, deleted: true) } }
        #expect(had.isEmpty)
    }

    @Test func aPlaylistTooLargeEvenInPartsStaysHere() throws {
        guard case .tooLarge = try HubMixRecords.pack(mix(tracks(3, long: 450_000)), id: id) else {
            Issue.record("expected too large")
            return
        }
    }

    /// `gone`: which own songs a playlist lost on purpose (`OwnPlaylists`), the cases of own-playlists.json (`wire`).
    @Test func removedOwnSongsTravelAlong() throws {
        struct Cases: Decodable {
            struct Case: Decodable { var name: String, gone: [String]?, data: HubJSON }
            var wire: [Case]
        }
        let cases = try JSONDecoder().decode(Cases.self, from: SharedRecordsTests.fixture("own-playlists")).wire
        #expect(cases.count >= 4)
        for c in cases {
            guard case .object(let data) = c.data else { throw HubError("shape") }
            var inbox = HubMixInbox()
            if let parts = data["parts"] {
                guard case .number(let parts) = parts else { throw HubError("shape") }
                for i in 0..<Int(parts) {
                    let songs = try HubJSON.from(tracks(450, "p\(i)-"))
                    inbox.take(part: HubLibraryRecord(collection: "mix.part", id: "\(id)/\(i)", updatedAt: 2_000_000, data: .object(["tracks": songs])))
                }
            }
            guard case .mix(let mix) = inbox.take(mix: HubLibraryRecord(collection: "mix", id: id, updatedAt: 2_000_000, data: c.data)) else {
                Issue.record("\(c.name): not read")
                continue
            }
            #expect(mix.gone == c.gone, "\(c.name)")
            // And out again: the same field, or none.
            let sent = try pack(mix)
            guard case .object(let again) = try #require(sent.last?.data) else { throw HubError("shape") }
            #expect(again["gone"] == c.gone.map { .array($0.map { .string($0) }) }, "\(c.name)")
            #expect(unpack(sent, into: &inbox) == mix, "\(c.name)")
        }
        // In parts, and with the cover on its own, it is in the `mix` record too.
        for (count, cover) in [(9000, 0), (2400, 330_000)] {
            var large = mix(tracks(count), cover: cover > 0 ? Data(repeating: 0x41, count: cover) : nil)
            large.gone = ["local:a"]
            let records = try pack(large)
            var inbox = HubMixInbox()
            #expect(records.count > 1 && unpack(records, into: &inbox) == large)
        }
    }

    @Test func readsThePCsParts() throws {
        // As MixRecords.cs writes them (the Windows test reads the same).
        let part = #"{"collection":"mix.part","id":"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162/0","updatedAt":1765396795000,"data":{"tracks":[{"id":"a","provider":"spotify","title":"A","artists":[]}]},"revision":7}"#
        let manifest = #"{"collection":"mix","id":"6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162","updatedAt":1765396795000,"data":{"name":"Big","parts":1,"count":1,"created":1765000000250,"updated":1765396795000,"base":1765396000000},"revision":8}"#
        var inbox = HubMixInbox()
        let mix = unpack(try [part, manifest].map { try JSONDecoder().decode(HubLibraryRecord.self, from: Data($0.utf8)) }, into: &inbox)
        #expect(mix?.title == "Big" && mix?.tracks.map(\.id) == ["a"] && mix?.base == 1_765_396_000_000)
    }
}
