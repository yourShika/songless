import Foundation
import Testing
@testable import SonglessLogic

/// Which songs stay while a playlist repeats (twin of PlaylistRepeatTests.cs).
@Suite struct PlaylistRepeatTests {
    private struct Cases: Decodable {
        struct Entry: Decodable {
            var name: String
            var kind: String?
            var id: String?
            var provider: String?
            var isAutoplay: Bool?
            var isDiscovery: Bool?
            var isUserQueued: Bool?
            var origin: String?
            var part: String
        }
        struct Queue: Decodable {
            var name: String
            var parts: [String]
            var plays: Bool
        }
        struct Order: Decodable {
            var name: String
            var ranks: [Int]
            var leading: Int
        }
        var entries: [Entry]
        var queues: [Queue]
        var orders: [Order]
    }

    private static func cases() throws -> Cases {
        let url = try #require(Bundle.module.url(forResource: "playlist-repeat", withExtension: "json", subdirectory: "Fixtures"))
        return try JSONDecoder().decode(Cases.self, from: Data(contentsOf: url))
    }

    private static func part(_ name: String) throws -> PlaylistRepeat.Part {
        try #require(["listener": .listeners, "pick": .pick, "playlist": .playlist, "other": .other][name])
    }

    @Test func everyEntryIsWhatItIs() throws {
        for entry in try Self.cases().entries {
            let part = PlaylistRepeat.part(kind: entry.kind, id: entry.id, hasProvider: entry.provider != nil,
                                           isPick: entry.isAutoplay == true || entry.isDiscovery == true,
                                           isUserQueued: entry.isUserQueued == true, origin: entry.origin)
            #expect(part == (try Self.part(entry.part)), "\(entry.name)")
        }
    }

    /// Another device takes an entry for the same as this one.
    @Test(arguments: [PlaylistRepeat.Part.listeners, .pick, .playlist, .other])
    func theOriginSaysTheSameElsewhere(_ part: PlaylistRepeat.Part) {
        #expect(PlaylistRepeat.part(kind: nil, id: nil, hasProvider: false, isPick: false, isUserQueued: false, origin: part.origin) == part)
    }

    @Test func aPlaylistPlaysWhenMostOfTheQueueIsOne() throws {
        for queue in try Self.cases().queues {
            #expect(PlaylistRepeat.plays(try queue.parts.map(Self.part)) == queue.plays, "\(queue.name)")
        }
    }

    @Test func theSongsBeforeTheShuffleAreStillInOrder() throws {
        for order in try Self.cases().orders {
            #expect(PlaylistRepeat.leadingInOrder(order.ranks) == order.leading, "\(order.name)")
        }
    }
}
