import Foundation
import Testing
@testable import SonglessLogic

@Suite struct DonatedLinkTests {
    @Test func everyLinkPlaysAgain() throws {
        func command(_ source: DonatedLink.Source) throws -> SonglessCommand? {
            let url = try #require(DonatedLink.link(for: source).flatMap(URL.init(string:)))
            #expect(DonatedLink.isPlayable(url))
            return SonglessCommand.parse(url)
        }
        #expect(try command(.liked) == .liked(shuffle: true))
        #expect(try command(.downloads) == .downloads(shuffle: true))
        #expect(try command(.playlist(name: "Rock & Roll + 100 %?", service: .spotify, id: nil)) == .mix(name: "Rock & Roll + 100 %?", service: .spotify, shuffle: false))
        #expect(try command(.artist(name: "Simon & Garfunkel")) == .playSearch("artist Simon & Garfunkel"))
        let own = try #require(DonatedLink.link("playlist", ["name": "A+B"]).flatMap(URL.init(string:)))
        #expect(SonglessCommand.parse(own) == .playlist(name: "A+B", shuffle: false))
        let request = try #require(MusicRequest("artist Simon & Garfunkel"))
        #expect(request.kind == .artist)
        #expect(request.name == "Simon & Garfunkel")
        #expect(DonatedLink.link(for: nil) == nil)
        #expect(DonatedLink.link(for: .artist(name: "")) == nil)
    }

    @Test func aServicesPlaylistIsTheVerySame() throws {
        func url(_ id: String?) throws -> URL {
            try #require(DonatedLink.link(for: .playlist(name: "Chill & Hits", service: .spotify, id: id)).flatMap(URL.init(string:)))
        }
        let playlist = try #require(DonatedLink.playlist(in: try url("37i9+dQ/Z=F&1")))
        #expect(playlist.providerID == "37i9+dQ/Z=F&1")
        #expect(playlist.provider == .spotify)
        #expect(playlist.title == "Chill & Hits")
        // The name still finds it, for a playlist that can't be had anymore.
        #expect(SonglessCommand.parse(try url("37i9")) == .mix(name: "Chill & Hits", service: .spotify, shuffle: false))
        #expect(DonatedLink.isPlayable(try url("37i9")))
        // Two of the same name are two suggestions.
        #expect(try url("a") != url("b"))
        // Links from before, and typed ones, only have the name.
        #expect(DonatedLink.playlist(in: try url(nil)) == nil)
        #expect(DonatedLink.playlist(in: try url("")) == nil)
        #expect(DonatedLink.playlist(in: try #require(URL(string: "songless://liked?id=1"))) == nil)
    }

    @Test func otherLinksAreNotPlayed() throws {
        for link in ["songless://open?url=https://example.com", "songless://search?q=x", "songless://pair?code=1", "https://example.com"] {
            #expect(!DonatedLink.isPlayable(try #require(URL(string: link))))
        }
    }
}
