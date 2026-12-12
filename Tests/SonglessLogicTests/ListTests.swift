import Foundation
import Testing
@testable import SonglessLogic

private struct Offline: Error {}

/// The rest of a long playlist: every page, tried again when one fails, and an honest end.
@MainActor
@Suite struct PagedLoadTests {
    @Test func loadsEveryPage() async {
        let load = await PagedLoad<Int>.rest(after: "1", maxPages: 40, pause: .zero) { token in
            let n = Int(token)!
            return ([n * 10, n * 10 + 1], n < 3 ? "\(n + 1)" : nil)
        }
        #expect(load.items == [10, 11, 20, 21, 30, 31])
        #expect(load.isComplete && load.next == nil)
    }

    @Test func aFailingPageIsTriedAgain() async {
        var asked = 0
        let load = await PagedLoad<Int>.rest(after: "a", maxPages: 40, retries: 2, pause: .zero) { _ in
            asked += 1
            if asked < 3 { throw Offline() }
            return ([1], nil)
        }
        #expect(load.isComplete && load.items == [1])
        #expect(asked == 3)
    }

    @Test func aPageThatKeepsFailingSaysSoAndWhere() async {
        var asked: [String] = []
        let load = await PagedLoad<Int>.rest(after: "1", maxPages: 40, retries: 1, pause: .zero) { token in
            asked.append(token)
            if token == "2" { throw Offline() }
            return ([1], "2")
        }
        #expect(load.end == .failed && load.items == [1] && load.next == "2")
        #expect(asked == ["1", "2", "2"])
    }

    @Test func theLimitIsNotSilent() async {
        let load = await PagedLoad<Int>.rest(after: "0", maxPages: 3, pause: .zero) { ([0], "\(Int($0)! + 1)") }
        #expect(load.end == .limit && load.items.count == 3 && load.next == "3")
    }

    @Test func aTokenHandedOutTwiceEndsTheList() async {
        let load = await PagedLoad<Int>.rest(after: "x", maxPages: 40, pause: .zero) { _ in ([1], "x") }
        #expect(load.isComplete && load.items == [1])
    }

    @Test func nothingLeft() async {
        let load = await PagedLoad<Int>.rest(after: nil, maxPages: 40) { _ in throw Offline() }
        #expect(load.isComplete && load.items.isEmpty)
    }

    @Test func cancelledWorkIsNotTriedAgain() async {
        var tries = 0
        await #expect(throws: CancellationError.self) {
            try await Retry.run(3, pause: .zero) { tries += 1; throw CancellationError() }
        }
        #expect(tries == 1)
    }
}

/// The download row under an album or playlist.
@Suite struct CollectionDownloadsTests {
    @Test func aFailedSongIsNotDownloading() {
        let row = CollectionDownloads(Array(repeating: .saved, count: 11) + [.failed])
        #expect(row.state == .onlyFailuresLeft)
        #expect(row.done == 11 && row.failed == 1 && row.busy == 0 && row.count == 12)
    }

    @Test func states() {
        #expect(CollectionDownloads([.saved, .saved]).state == .downloaded)
        #expect(CollectionDownloads([.saved, .waiting, .failed]).state == .downloading)
        #expect(CollectionDownloads([.saved, .none]).state == .open)
        #expect(CollectionDownloads([.none, .failed]).state == .open)
    }

    @Test func notDownloadedWhilePagesAreMissing() {
        let row = CollectionDownloads(Array(repeating: .saved, count: 100), isPartial: true, total: 500)
        #expect(row.state == .open && row.count == 500)
        #expect(CollectionDownloads([.saved], isPartial: true).count == nil)
        // The service counted fewer than are loaded.
        #expect(CollectionDownloads([.saved, .saved], isPartial: true, total: 1).count == 2)
    }
}

/// Likes, playlists and downloads are about the song that was chosen, not the copy that plays.
@Suite struct ChosenSongTests {
    @Test func aStandInIsTheSongItStandsInFor() {
        let copy = Track(providerID: "yt1", provider: .youtubeMusic, title: "Glass Harbor", artists: [ArtistRef(id: "UC1", name: "Nova")],
                         album: AlbumRef(id: "MPRE1", title: "Tides"), duration: 200, isExplicit: true,
                         extra: ["substituteFor": "spotify:sp1", "substituteFrom": "spotify", "setVideoId": "x", "downloaded": "1",
                                 WebLink.key: "https://open.spotify.com/track/sp1"])
        let song = copy.chosen
        #expect(song.id == "spotify:sp1" && song.title == "Glass Harbor" && song.isExplicit && song.isPlayable)
        // The copy's links lead to the other service's pages.
        #expect(song.artists == [ArtistRef(name: "Nova")] && song.album == AlbumRef(title: "Tides"))
        #expect(song.extra == [WebLink.key: "https://open.spotify.com/track/sp1"])
        #expect(song.chosen == song)
        #expect(MediaItem.track(copy).chosen == .track(song))
    }

    @Test func anOrdinarySongIsItself() {
        let plain = song("Song", "Artist", extra: ["setVideoId": "x"])
        #expect(plain.chosen == plain)
        let odd = song("Song", "Artist", extra: ["substituteFor": "nowhere:1"])
        #expect(odd.chosen == odd)
    }
}

@Suite struct ListOrderTests {
    private func shelf(_ title: String, _ provider: ProviderID, id: String? = nil, songs: [String] = ["a"]) -> Shelf {
        Shelf(id: id ?? title, title: title, style: .carousel, items: songs.map { .track(song($0, "Artist", provider: provider)) })
    }

    @Test func shownShelvesStayAndNewOnesFollow() {
        let shown = [shelf("Trending", .youtubeMusic, id: "ytm-0-Trending"), shelf("Gone", .soundcloud), shelf("Charts", .soundcloud)]
        let fresh = [shelf("Quick picks", .youtubeMusic, id: "ytm-0-Quick picks"),
                     shelf("Trending", .youtubeMusic, id: "ytm-1-Trending", songs: ["b"]),
                     shelf("Recently Played", .spotify), shelf("Charts", .soundcloud)]
        let out = fresh.keepingOrder(of: shown)
        #expect(out.map(\.title) == ["Trending", "Charts", "Quick picks", "Recently Played"])
        #expect(out[0] == fresh[1], "with the new songs")
        #expect(fresh.keepingOrder(of: []) == fresh)
    }

    @Test func theSameTitleFromTwoServices() {
        let shown = [shelf("Charts", .soundcloud, id: "s"), shelf("Charts", .spotify, id: "p")]
        let fresh = [shelf("Charts", .spotify, id: "p"), shelf("Charts", .soundcloud, id: "s")]
        #expect(fresh.keepingOrder(of: shown).map(\.id) == ["s", "p"])
    }

    @Test func removedSongsGoBackWhereTheyWere() {
        let all = ["A", "B", "C", "D", "E"].map { song($0, "X", id: $0) }
        let removed = [(offset: 3, track: all[3]), (offset: 1, track: all[1])]
        let left = [all[0], all[2], all[4]]
        #expect(Mix.puttingBack(removed, into: left) == all)
        #expect(Mix.puttingBack([(offset: 9, track: all[1])], into: left).last == all[1], "the list got shorter meanwhile")
        #expect(Mix.puttingBack([(offset: 0, track: all[2])], into: left) == left, "added again meanwhile")
    }

    @Test func songsAreFoundWhereTheyAreNow() {
        let all = ["A", "B", "C"].map { song($0, "X", id: $0) }
        // Another device put a song on top since the menu of B was opened.
        let mix = Mix(title: "M", tracks: [song("N", "X", id: "N")] + all)
        #expect(mix.places(of: [all[1]]).map(\.offset) == [2])
        #expect(mix.places(of: [all[2], all[0]]).map(\.offset) == [1, 3])
        #expect(mix.places(of: [song("Gone", "X", id: "G")]).isEmpty)
    }

    @Test func libraryEdits() {
        let a = MediaItem.track(song("A", "X", provider: .youtubeMusic)), b = MediaItem.track(song("B", "X", provider: .spotify))
        let new = MediaItem.track(song("N", "X", provider: .spotify))
        #expect(LibraryEdit(new, added: true).applied(to: [a, b]) == [a, new, b], "first of its service")
        #expect(LibraryEdit(new, added: true).applied(to: [a]) == [a, new])
        #expect(LibraryEdit(b, added: true).applied(to: [a, b]) == [a, b])
        #expect(LibraryEdit(a, added: false).applied(to: [a, b]) == [b])
        #expect(LibraryEdit(new, added: true).belongs(in: .likedSongs) && LibraryEdit(new, added: true).belongs(in: .songs))
        #expect(!LibraryEdit(a, added: true).belongs(in: .songs) && !LibraryEdit(a, added: true).belongs(in: .albums))
        #expect(![LibraryKind.playlists, .albums, .artists].contains { LibraryEdit(a, added: true).belongs(in: $0) }, "a like leaves the saved things alone")
    }
}

@Suite struct LikedIndexTests {
    private let now = utc("2026-12-12T12:00:00Z")
    private func likes(_ names: String...) -> [Track] { names.map { song($0, "Artist", id: $0) } }
    private func known(_ names: String..., account: String = "me", read: String = "2026-12-11T12:00:00Z") -> LikedIndex.Service {
        LikedIndex.Service(account: account, tracks: names.map { song($0, "Artist", id: $0) }, complete: true, read: utc(read))
    }
    private func names(_ service: LikedIndex.Service) -> String { service.tracks.map(\.title).joined() }

    @Test func theFirstWalkReadsEverything() {
        var walk = LikedWalk(nil, account: "me", now: now)
        #expect(walk.isWhole)
        #expect(walk.take(likes("A", "B"), asked: nil, next: "2") == "2")
        #expect(names(walk.service(now: now)) == "AB" && !walk.service(now: now).complete)
        #expect(walk.take(likes("C"), asked: "2", next: nil) == nil)
        let done = walk.service(now: now)
        #expect(names(done) == "ABC" && done.complete && done.read == now)
    }

    @Test func laterOnlyTheNewOnes() {
        var walk = LikedWalk(known("B", "C", "D", "E", "F"), account: "me", now: now)
        #expect(!walk.isWhole)
        #expect(walk.take(likes("A", "B"), asked: nil, next: "2") == "2", "A is new: look on")
        #expect(walk.take(likes("C", "D"), asked: "2", next: "3") == nil, "met the known list")
        let done = walk.service(now: now)
        #expect(names(done) == "ABCDEF" && done.complete && done.read == utc("2026-12-11T12:00:00Z"))
    }

    @Test func aSongUnlikedElsewhereLeaves() {
        var walk = LikedWalk(known("A", "B", "C", "D", "E"), account: "me", now: now)
        #expect(walk.take(likes("A", "C"), asked: nil, next: "2") == nil)
        #expect(names(walk.service(now: now)) == "ACDE")
    }

    @Test func aSongLikedAgainDropsNothing() {
        var walk = LikedWalk(known("A", "B", "C", "D", "E", "F", "G", "H"), account: "me", now: now)
        // G, B and A were liked again: all known and in order, but C to F are missing between them.
        #expect(walk.take(likes("A", "B", "G"), asked: nil, next: "2") == "2")
        #expect(walk.take(likes("C", "D", "E"), asked: "2", next: "3") == nil)
        #expect(names(walk.service(now: now)) == "ABGCDEFH")
        var other = LikedWalk(known("A", "B", "C", "D", "E", "F", "G", "H"), account: "me", now: now)
        #expect(other.take(likes("H", "A"), asked: nil, next: "2") == "2", "out of order: look on")
        #expect(other.take(likes("B", "C"), asked: "2", next: "3") == nil)
        #expect(names(other.service(now: now)) == "HABCDEFG")
    }

    @Test func aBrokenWalkKeepsWhatIsKnown() {
        var first = LikedWalk(nil, account: "me", now: now)
        _ = first.take(likes("A", "B"), asked: nil, next: "2")
        let half = first.service(now: now)
        #expect(!half.complete && half.read == nil)
        #expect(LikedWalk(half, account: "me", now: now).isWhole, "it starts over next time")

        var weekly = LikedWalk(known("B", "C", "D", read: "2026-12-01T12:00:00Z"), account: "me", now: now)
        #expect(weekly.isWhole)
        _ = weekly.take(likes("A", "B"), asked: nil, next: "2")
        let kept = weekly.service(now: now)
        #expect(names(kept) == "ABCD" && kept.complete)
    }

    @Test func anotherAccountStartsEmpty() {
        let walk = LikedWalk(known("A", account: "someone"), account: "me", now: now)
        #expect(walk.isWhole && walk.service(now: now).tracks.isEmpty && walk.service(now: now).account == "me")
        var index = LikedIndex()
        index[.youtubeMusic] = known("A", account: "someone")
        #expect(index.ids(for: [.youtubeMusic: "me"]).isEmpty)
        #expect(index.ids(for: [.youtubeMusic: "someone"]) == ["youtubeMusic:A"])
        #expect(index.ids(for: [:]).isEmpty, "signed out")
    }

    @Test func nothingLikedAnyMore() {
        var walk = LikedWalk(known("A", "B"), account: "me", now: now)
        #expect(walk.take([], asked: nil, next: nil) == nil)
        #expect(walk.service(now: now).tracks.isEmpty)
    }

    @Test func likesMadeHere() {
        var service = known("A", "B")
        service.apply(song("N", "Artist", id: "N"), liked: true)
        service.apply(song("B", "Artist", id: "B"), liked: true)
        service.apply(song("A", "Artist", id: "A"), liked: false)
        #expect(names(service) == "NB")
    }

    @Test func savedAndRead() throws {
        var index = LikedIndex()
        index[.spotify] = known("A", "B")
        let copy = try JSONDecoder().decode(LikedIndex.self, from: JSONEncoder().encode(index))
        #expect(copy == index)
    }
}
