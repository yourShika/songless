import Foundation
import Testing
@testable import SonglessLogic

@Suite struct SystemSearchIndexTests {
    private let now = Date(timeIntervalSince1970: 1_790_000_000)

    private func song(_ id: String, _ artist: String, artistID: String? = nil, album: String? = nil, provider: ProviderID = .spotify) -> Track {
        Track(providerID: id, provider: provider, title: "Song \(id)", artists: [ArtistRef(id: artistID, name: artist)],
              album: album.map { AlbumRef(id: $0, title: "Album \($0)") })
    }

    private func entries(_ mixes: [Mix] = [], downloads: [Track] = [], plays: [Track] = [], allowed: @escaping (ProviderID) -> Bool = { _ in true }) -> [SystemSearchIndex.Entry] {
        SystemSearchIndex.entries(mixes: mixes, downloads: downloads, plays: plays.map { PlayRecord(track: $0, at: now, seconds: 100) }, now: now, allowed: allowed)
    }

    @Test func whatIsInIt() {
        let mix = Mix(title: "Road Trip", tracks: [song("1", "Queen"), song("2", "Queen"), song("3", "Sanah")])
        let found = entries([mix], downloads: [song("1", "Queen", album: "a"), song("4", "Queen", album: "a"), song("5", "Sanah", album: "b"), song("6", "Sanah")],
                            plays: [song("1", "Queen", artistID: "q"), song("2", "Queen"), song("3", "Sanah"), song("3", "Sanah")])
        #expect(found.map(\.title) == ["Road Trip", "Album a", "Queen"])
        #expect(found[0].keywords == ["Queen", "Sanah"])
        #expect(found[0].songs == 3)
        #expect(found[1].artist == "Queen")
        #expect(found[1].page == .album(provider: .spotify, id: "a"))
        // Sanah has no page in any play.
        #expect(found[2].page == .artist(provider: .spotify, id: "q"))
    }

    @Test func aServiceThatIsSignedOutIsGone() {
        let found = entries(downloads: [song("1", "Queen", album: "a"), song("4", "Queen", album: "a")],
                            plays: [song("1", "Queen", artistID: "q"), song("1", "Queen", artistID: "q")], allowed: { $0 != .spotify })
        #expect(found.isEmpty)
    }

    @Test func identifiersComeBack() {
        for page: SystemSearchIndex.Page in [.mix(UUID()), .album(provider: .youtubeMusic, id: "MPREb|x"), .artist(provider: .soundcloud, id: "12")] {
            #expect(SystemSearchIndex.Page(identifier: page.identifier) == page)
        }
        for wrong in ["", "mix", "mix|1", "album|nothere|1", "album|spotify", "song|spotify|1"] {
            #expect(SystemSearchIndex.Page(identifier: wrong) == nil)
        }
    }

    @Test func onlyChangesAreWritten() {
        var mix = Mix(title: "Road Trip", tracks: [song("1", "Queen")])
        let other = Mix(title: "Gym", tracks: [])
        let first = entries([mix, other])
        let indexed = Dictionary(uniqueKeysWithValues: first.map { ($0.page.identifier, $0.stamp) })
        #expect(SystemSearchIndex.changes(from: indexed, to: first).update.isEmpty)
        #expect(SystemSearchIndex.changes(from: indexed, to: first).remove.isEmpty)
        mix.title = "Road Trip 2"
        let (update, remove) = SystemSearchIndex.changes(from: indexed, to: entries([mix]))
        #expect(update.map(\.title) == ["Road Trip 2"])
        #expect(remove == [SystemSearchIndex.Page.mix(other.id).identifier])
        #expect(SystemSearchIndex.changes(from: indexed, to: []).remove.count == 2)
    }
}
