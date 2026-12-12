import Foundation
import Testing
@testable import SonglessLogic

/// Share Links and Other Versions, with the cases both apps read (`share-links.json`, `song-versions.json`).
@Suite struct ShareLinksTests {
    private func cases(_ name: String) throws -> [String: Any] {
        try #require(JSONSerialization.jsonObject(with: fixture(name)) as? [String: Any])
    }

    @Test func songlessLinks() throws {
        let all = try cases("share-links")
        for item in try #require(all["songless"] as? [[String: String]]) {
            let page = try #require(URL(string: item["page"]!)), link = ShareLinks.songless(for: page, words: item["words"]!)
            #expect(link == item["link"])
            let url = try #require(URL(string: link))
            let read = try #require(ShareLinks.play(in: url))
            #expect(read.page == item["page"])
            #expect(read.words == item["words"])
        }
        for link in try #require(all["notPlaying"] as? [String]) {
            let url = try #require(URL(string: link))
            #expect(ShareLinks.play(in: url) == nil, "\(link)")
        }
    }

    @Test func allLinksAsText() throws {
        for item in try #require(cases("share-links")["text"] as? [[String: Any]]) {
            let links = try #require(item["links"] as? [[Any]]).map {
                ShareLinks.Link(service: ProviderID(rawValue: $0[0] as! String)!, url: URL(string: $0[1] as! String)!, isSure: $0[2] as! Bool)
            }
            let text = ShareLinks.text(title: item["title"] as! String, links: links, songless: item["songless"] as? String, unsure: item["unsure"] as! String)
            #expect(text.components(separatedBy: "\n") == item["lines"] as? [String])
        }
    }

    @Test func albumsElsewhere() throws {
        func album(_ list: [Any], _ id: String) -> Album {
            Album(providerID: id, provider: .spotify, title: list[0] as! String, artists: [ArtistRef(name: list[1] as! String)], trackCount: list[2] as? Int)
        }
        for item in try #require(cases("share-links")["albums"] as? [[String: Any]]) {
            let candidates = (item["candidates"] as! [[Any]]).enumerated().map { album($0.element, String($0.offset)) }
            let found = ShareLinks.album(candidates, for: album(item["album"] as! [Any], "a"), trackCount: nil)
            #expect(found.flatMap { Int($0.album.providerID) } == item["found"] as? Int, "\(item["name"]!)")
            #expect((found?.isSure ?? false) == item["sure"] as? Bool, "\(item["name"]!)")
        }
    }

    private func track(_ list: [Any], _ provider: ProviderID) -> Track {
        let artists = (list[2] as! String).components(separatedBy: ", ").map { ArtistRef(name: $0) }
        return Track(providerID: list[0] as! String, provider: provider, title: list[1] as! String, artists: artists, duration: Double(list[3] as! Int))
    }

    @Test func versionsInGroups() throws {
        let all = try cases("song-versions")
        for item in try #require(all["cases"] as? [[String: Any]]) {
            let hits = (item["hits"] as! [[[Any]]]).enumerated().map { service in service.element.map { track($0, ProviderID.allCases[service.offset]) } }
            let sections = SongVersions.sections(hits, for: track(item["song"] as! [Any], .youtubeMusic))
            let groups = Dictionary(uniqueKeysWithValues: sections.map { ($0.group.rawValue, $0.tracks.map(\.providerID)) })
            #expect(groups == item["groups"] as? [String: [String]], "\(item["name"]!)")
            #expect(sections.map(\.group) == SongVersions.Group.allCases.filter { groups[$0.rawValue] != nil })
        }
        for item in try #require(all["queries"] as? [[String: Any]]) {
            let more = (item["more"] as? String).flatMap(SongVersions.Group.init(rawValue:))
            #expect(SongVersions.query(for: track(item["song"] as! [Any], .spotify), more: more) == item["query"] as? String)
        }
    }
}
