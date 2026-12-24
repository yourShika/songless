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

    /// The listener's own files stay here; the songs matched with them go out in their place.
    @Test func ownSongsAreNeverInIt() throws {
        let cases = try #require(root["ownSongs"] as? [[String: Any]])
        #expect(cases.count >= 10)
        func track(_ id: String) throws -> Track {
            let parts = id.split(separator: ":").map(String.init)
            return song("Song", "X", provider: try #require(ProviderID(rawValue: parts[0])), id: parts[1])
        }
        for c in cases {
            let name = c["name"] as? String ?? "", expect = try #require(c["expect"] as? [String: Any])
            func choices(_ list: Any?) throws -> [String: TransitionChoice] {
                try #require(list as? [String: String]).mapValues { TransitionChoice(style: try #require(TransitionStyle(rawValue: $0)), beats: 4) }
            }
            let links = try #require(c["links"] as? [String: Any]).compactMapValues { $0 as? String }.mapValues { try track($0) }
            let mix = Mix(title: "T", tracks: try #require(c["songs"] as? [String]).map(track))
            let file = SharedPlaylist(mix, flow: true, songs: try choices(c["own"]), pairs: try choices(c["pairs"])) { own in
                links[own.id].map { link in
                    var link = link
                    link.title = own.title
                    return link
                }
            }
            #expect(file.tracks.map(\.id) == expect["tracks"] as? [String], "\(name)")
            #expect(file.notIncluded == expect["notIncluded"] as? Int, "\(name)")
            #expect(file.transitions == (try choices(expect["transitions"])), "\(name)")
            #expect(file.transitionsLeftOut == expect["transitionsLeftOut"] as? Bool, "\(name)")
            #expect(try !String(decoding: file.encoded(), as: UTF8.self).contains("local"), "\(name)")
        }
    }

    /// Never more than the app keeps, and never one of the listener's own to make room for them.
    @Test func transitionsTakenBesideOnesOwn() throws {
        let take = try #require(root["take"] as? [String: Any])
        func choices(_ list: Any?) throws -> [String: TransitionChoice] {
            let pairs = try #require(list as? [String: String]).map { key, style in
                let ids = key.split(separator: ">").map { "youtubeMusic:" + $0 }
                return (ids.joined(separator: ">"), TransitionChoice(style: try #require(TransitionStyle(rawValue: style)), beats: 4))
            }
            return Dictionary(uniqueKeysWithValues: pairs)
        }
        let file = SharedPlaylist(id: UUID(), title: "T", tracks: try #require(take["songs"] as? [String]).map { song($0, "X", id: $0) },
                                  transitions: try choices(take["file"]))
        for c in try #require(take["cases"] as? [[String: Any]]) {
            let taken = file.transitions(beside: try choices(c["own"]), replacing: try #require(c["replaced"] as? Bool), limit: try #require(c["limit"] as? Int))
            let keys = taken.keys.map { $0.replacingOccurrences(of: "youtubeMusic:", with: "") }.sorted()
            #expect(keys == c["expect"] as? [String], "\(c["name"] ?? "")")
            #expect(taken.values.allSatisfy { $0.style == .echo })
        }
    }

    /// Every pair of 80 songs has one: the ones between neighbours and as many others as the app keeps come in.
    @Test func tooManyTransitions() throws {
        let ids = (0..<80).map { "s\($0)" }
        let tracks = ids.map { #"{"providerID":"\#($0)","provider":"youtubeMusic","title":"\#($0)","artists":[],"isExplicit":false,"isPlayable":true,"extra":{}}"# }
        let pairs = ids.flatMap { a in ids.filter { $0 != a }.map { b in #""youtubeMusic:\#(a)>youtubeMusic:\#(b)":{"style":"echo","beats":4}"# } }
        let text = #"{"songless":"playlist","title":"T","tracks":["# + tracks.joined(separator: ",") + #"],"transitions":{"# + pairs.joined(separator: ",") + "}}"
        let file = try SharedPlaylist.read(Data(text.utf8))
        #expect(pairs.count == 6320 && file.transitions.count == SharedPlaylist.maxTransitions)
        let neighbours = zip(ids, ids.dropFirst()).filter { file.transitions["youtubeMusic:\($0)>youtubeMusic:\($1)"] != nil }
        #expect(neighbours.count == 79)
    }

    @Test func tooLarge() {
        #expect(throws: SharedPlaylist.ReadError.tooLarge) { try SharedPlaylist.read(Data(count: SharedPlaylist.maxBytes + 1)) }
    }
}
