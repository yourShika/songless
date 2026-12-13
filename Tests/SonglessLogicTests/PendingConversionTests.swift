import Foundation
import Testing
@testable import SonglessLogic

/// A converted playlist that broke off goes on where it stopped: no second playlist, no song twice, none left out. The same
/// cases as in windows/tests/OpenMusic.Core.Tests/ConvertSessionTests.cs.
@MainActor
@Suite struct PendingConversionTests {
    private static let now = utc("2026-12-12T10:00:00Z")

    private func track(_ i: Int) -> Track { song("Song \(i)", "Artist", provider: .youtubeMusic, id: "y\(i)") }
    private func ids(_ numbers: some Sequence<Int>) -> [String] { numbers.map { "y\($0)" } }

    private func conversion(_ count: Int, account: String? = nil) -> PendingConversion {
        PendingConversion(source: "spotify:pl", target: .youtubeMusic,
                          playlist: Playlist(providerID: "new", provider: .youtubeMusic, title: "Copy", isEditable: true),
                          tracks: (0..<count).map(track), date: Self.now, account: account)
    }

    /// The service's side, and what the app has written down.
    @MainActor
    private final class Service {
        struct Gone: Error {}
        var playlist: [Track] = []
        var adds: [Int] = []
        var removes = 0
        /// The adds (by number) that fail, and how many of their songs the service takes all the same.
        var failing: [Int: Int] = [:]
        var readFails = false
        var saved: PendingConversion?
        var rows: [Int] = []

        func fill() -> ConversionFill {
            ConversionFill(read: {
                if self.readFails { throw Gone() }
                return self.playlist
            }, add: { batch in
                self.adds.append(batch.count)
                if let taken = self.failing[self.adds.count] {
                    self.playlist += batch.prefix(taken)
                    throw Gone()
                }
                self.playlist += batch
            }, remove: { unwanted in
                self.removes += 1
                let ids = Set(unwanted.map(\.id))
                self.playlist.removeAll { ids.contains($0.id) }
            }, save: { job, rows in
                self.saved = job
                self.rows = rows
            })
        }

        var ids: [String] { playlist.map(\.providerID) }
    }

    private func choices(_ count: Int, rows: [Int]? = nil, change: (inout [Int: Track]) -> Void = { _ in }) -> ConversionChoices {
        var wanted = Dictionary(uniqueKeysWithValues: (0..<count).map { ($0, track($0)) })
        change(&wanted)
        return ConversionChoices(wanted: wanted.sorted { $0.key < $1.key }.map { .init(row: $0.key, track: $0.value) }, sent: rows ?? Array(0..<count))
    }

    @Test func goesThroughTheSongsInBatches() async throws {
        let service = Service()
        let job = try await service.fill().run(conversion(120), resumes: false, choices: choices(120))
        #expect(service.ids == ids(0..<120))
        #expect(service.adds == [50, 50, 20])
        #expect(job.isFinished && service.saved == job)
    }

    @Test func aBatchThatArrivedAnywayIsNotAddedTwice() async throws {
        let service = Service()
        // The service took the first batch, but its answer got lost.
        service.failing = [1: 50]
        await #expect(throws: Service.Gone.self) { try await service.fill().run(conversion(120), resumes: false) }
        // Noted before it went out; the app is closed and opened again.
        let later = try JSONDecoder().decode(PendingConversion.self, from: JSONEncoder().encode(#require(service.saved)))
        #expect(later.done == 0 && later.sending == 50)
        _ = try await service.fill().run(later, resumes: true)
        #expect(service.ids == ids(0..<120))
    }

    @Test func songsTheListenerAddedMeanwhileDontCountAsConverted() async throws {
        let service = Service()
        service.failing = [2: 0]
        await #expect(throws: Service.Gone.self) { try await service.fill().run(conversion(120), resumes: false) }
        service.playlist += (500..<550).map(track)
        let saved = try #require(service.saved)
        #expect(saved.done == 50 && saved.sending == 50)
        _ = try await service.fill().run(saved, resumes: true)
        #expect(service.ids == ids(0..<50) + ids(500..<550) + ids(50..<120))
    }

    @Test func choicesChangedAfterABatchArrivedUnnoticed() async throws {
        let service = Service()
        service.failing = [2: 50]
        await #expect(throws: Service.Gone.self) { try await service.fill().run(conversion(120), resumes: false, choices: choices(120)) }
        let changed = choices(120, rows: service.rows) {
            $0[61] = nil
            $0[62] = track(900)
            $0[110] = nil
        }
        let job = try await service.fill().run(try #require(service.saved), resumes: true, choices: changed)
        // Skipped and exchanged songs are taken out again, and none of the rest is left out or added twice.
        #expect(job.tracks.count == 118)
        #expect(service.ids.sorted() == ids((0..<120).filter { ![61, 62, 110].contains($0) } + [900]).sorted())
        #expect(service.removes == 1)
        #expect(Set(service.rows) == Set((0..<120).filter { $0 != 61 && $0 != 110 }))
    }

    @Test func onlyTheMissingPartOfABatchIsAdded() async throws {
        let service = Service()
        // Song 3 is in the source twice.
        func wanted(_ change: (inout [Int: Track]) -> Void = { _ in }) -> ConversionChoices {
            choices(10) {
                $0[8] = track(3)
                change(&$0)
            }
        }
        let job = PendingConversion(source: "x", target: .youtubeMusic, playlist: conversion(1).playlist, tracks: wanted().wanted.map(\.track), date: Self.now)
        service.failing = [1: 4]
        await #expect(throws: Service.Gone.self) { try await service.fill().run(job, resumes: false, choices: wanted()) }
        // A song the listener put in by hand and skipped here stays.
        _ = try await service.fill().run(try #require(service.saved), resumes: true, choices: wanted { $0[2] = nil })
        #expect(service.ids == ids([0, 1, 2, 3, 4, 5, 6, 7, 9]))
        #expect(service.removes == 0)
    }

    @Test func anUnreadablePlaylistIsNotGuessedAt() async throws {
        let service = Service()
        service.failing = [1: 50]
        await #expect(throws: Service.Gone.self) { try await service.fill().run(conversion(120), resumes: false) }
        let saved = try #require(service.saved)
        service.readFails = true
        await #expect(throws: Service.Gone.self) { try await service.fill().run(saved, resumes: true) }
        // Nothing went out, and what is known stayed.
        #expect(service.playlist.count == 50)
        #expect(service.saved == saved)
        service.readFails = false
        _ = try await service.fill().run(saved, resumes: true)
        #expect(service.ids == ids(0..<120))

        // A list that never ends isn't read to its end.
        #expect(try await ConversionFill.all(([track(0)], "a")) { _ in ([], "a") } == nil)
        #expect(try await ConversionFill.all(([track(0)], "a")) { ([self.track(1)], $0 == "a" ? "b" : nil) }?.count == 3)
    }

    @Test func aJobBelongsToItsAccount() {
        #expect(conversion(1, account: "a").isOf("a"))
        #expect(!conversion(1, account: "a").isOf("b"))
        #expect(!conversion(1, account: "a").isOf(nil))
        #expect(conversion(1).isOf("b"))
    }

    @Test func oldConversionsAreForgotten() {
        let job = conversion(2)
        #expect(job.isKept(at: Self.now.addingTimeInterval(29 * 86_400)))
        #expect(!job.isKept(at: Self.now.addingTimeInterval(31 * 86_400)))
    }

    /// Saved by a version that noted neither the batch nor the account: the next songs may be there already.
    @Test func aConversionOfAnEarlierVersionGoesOn() async throws {
        let service = Service()
        service.playlist = (0..<150).map(track)
        var first = conversion(250)
        first.added(50)
        var json = try #require(JSONSerialization.jsonObject(with: JSONEncoder().encode(first)) as? [String: Any])
        json["sending"] = nil
        let old = try JSONDecoder().decode(PendingConversion.self, from: JSONSerialization.data(withJSONObject: json))
        #expect(old.sending == nil && old.unanswered == 100 && old.isOf("anyone"))
        _ = try await service.fill().run(old, resumes: true)
        #expect(service.ids == ids(0..<250))
    }
}
