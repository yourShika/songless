import Foundation
import Testing
@testable import SonglessLogic

/// The `.songless` file, what goes out and what is taken from somebody else's. The Windows twin is
/// windows/tests/OpenMusic.Core.Tests/SharedPlaylistTests.cs; both read Fixtures/songless-file.json.
@Suite struct SharedPlaylistTests {
    private let root: [String: Any]
    init() throws { root = try #require(JSONSerialization.jsonObject(with: fixture("songless-file")) as? [String: Any]) }

    private func json(_ value: Any) throws -> Data { try JSONSerialization.data(withJSONObject: value, options: [.sortedKeys]) }

    @Test func received() throws {
        for c in try #require(root["cases"] as? [[String: Any]]) {
            let name = c["name"] as? String ?? ""
            let data = try c["raw"].map { Data(($0 as? String ?? "").utf8) } ?? json(c["file"] ?? [:])
            if let error = c["error"] as? String {
                do {
                    _ = try SharedPlaylist.read(data)
                    Issue.record("\(name): opened")
                } catch {
                    #expect("\(error)" == (c["error"] as? String), "\(name)")
                }
                _ = error
                continue
            }
            let expect = try #require(c["expect"] as? [String: Any])
            let file = try SharedPlaylist.read(data)
            #expect(file.title == expect["title"] as? String, "\(name)")
            #expect(file.about == expect["about"] as? String, "\(name)")
            #expect(file.tracks.map(\.id) == expect["tracks"] as? [String], "\(name)")
            #expect(file.skipped == expect["skipped"] as? Int, "\(name)")
            #expect(file.flow == expect["flow"] as? Bool, "\(name)")
            #expect(file.transitions.keys.sorted() == expect["transitions"] as? [String], "\(name)")
            #expect((file.cover != nil) == expect["cover"] as? Bool, "\(name)")
        }
    }

    /// What is written is what the other app writes for the same playlist.
    @Test func writtenAgainIsTheSame() throws {
        let golden = try json(#require(root["golden"]))
        let file = try SharedPlaylist.read(golden)
        let again = try file.encoded(created: utc("2026-12-12T18:00:00Z"))
        #expect(try JSONSerialization.jsonObject(with: again) as? NSDictionary == JSONSerialization.jsonObject(with: golden) as? NSDictionary)
    }

    @Test func songsAreCleaned() throws {
        for c in try #require(root["clean"] as? [[String: Any]]) {
            let track = try JSONDecoder().decode(Track.self, from: json(#require(c["track"])))
            let expect = try JSONDecoder().decode(Track.self, from: json(#require(c["expect"])))
            #expect(SharedPlaylist.clean(track) == expect, "\(c["name"] ?? "")")
        }
    }

    @Test func transitionsBetweenItsSongs() throws {
        let make = try #require(root["make"] as? [String: Any])
        func choices(_ key: String) throws -> [String: TransitionChoice] {
            try #require(make[key] as? [String: String]).mapValues { TransitionChoice(style: try #require(TransitionStyle(rawValue: $0)), beats: 4) }
        }
        let mix = Mix(title: "T", tracks: try #require(make["songs"] as? [String]).map { song($0, "X", id: $0) })
        let file = SharedPlaylist(mix, flow: true, songs: try choices("own"), pairs: try choices("pairs"))
        #expect(file.transitions == (try choices("expect")))
        #expect(file.flow)
        #expect(file.id == mix.id)
    }

    @Test func tooLarge() {
        #expect(throws: SharedPlaylist.ReadError.tooLarge) { try SharedPlaylist.read(Data(count: SharedPlaylist.maxBytes + 1)) }
    }
}
