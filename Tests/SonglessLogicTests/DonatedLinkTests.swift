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
        #expect(try command(.playlist(name: "Rock & Roll + 100 %?", service: .spotify)) == .mix(name: "Rock & Roll + 100 %?", service: .spotify, shuffle: false))
        #expect(try command(.artist(name: "Simon & Garfunkel")) == .playSearch("artist Simon & Garfunkel"))
        let own = try #require(DonatedLink.link("playlist", ["name": "A+B"]).flatMap(URL.init(string:)))
        #expect(SonglessCommand.parse(own) == .playlist(name: "A+B", shuffle: false))
        let request = try #require(MusicRequest("artist Simon & Garfunkel"))
        #expect(request.kind == .artist)
        #expect(request.name == "Simon & Garfunkel")
        #expect(DonatedLink.link(for: nil) == nil)
        #expect(DonatedLink.link(for: .artist(name: "")) == nil)
    }

    @Test func otherLinksAreNotPlayed() throws {
        for link in ["songless://open?url=https://example.com", "songless://search?q=x", "songless://pair?code=1", "https://example.com"] {
            #expect(!DonatedLink.isPlayable(try #require(URL(string: link))))
        }
    }
}
