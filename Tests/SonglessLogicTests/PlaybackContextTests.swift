import Foundation
import Testing
@testable import SonglessLogic

/// Which page the playing mark belongs to: Fixtures/queue-order.json, `sources`. Windows and Android have the same cases.
@Suite struct PlaybackContextTests {
    private struct Cases: Decodable { var sources: [Source] }
    private struct Source: Decodable {
        var name: String
        var playing: PlaybackContext?
        var page: PlaybackContext?
        var marks: Bool
    }

    @Test func thePlayingMarkBelongsToThePageThatPlays() throws {
        let cases = try JSONDecoder().decode(Cases.self, from: fixture("queue-order")).sources
        #expect(!cases.isEmpty)
        for one in cases {
            #expect(PlaybackContext.marks(playing: one.playing, on: one.page) == one.marks, "\(one.name)")
            // Neither side is the special one, where both are known.
            if let playing = one.playing, let page = one.page {
                #expect(page.isSameSource(as: playing) == one.marks, "\(one.name), the other way round")
            }
        }
    }

    /// The label and the kept queues still tell two titles apart.
    @Test func theSameSourceIsNotAnEqualContext() {
        let old = PlaybackContext(kind: .playlist, id: "mix:1", title: "Old name"), new = PlaybackContext(kind: .playlist, id: "mix:1", title: "New name")
        #expect(old != new)
        #expect(old.isSameSource(as: new))
    }

    /// Saved queues and the History hold it: the JSON stays as it was in OpenMusicCore.
    @Test func readsAndWritesTheSavedForm() throws {
        let saved = #"{"id":"1","kind":"playlist","provider":"spotify","title":"P"}"#
        let context = try JSONDecoder().decode(PlaybackContext.self, from: Data(saved.utf8))
        #expect(context == PlaybackContext(kind: .playlist, id: "1", title: "P", provider: .spotify))
        let encoder = JSONEncoder()
        encoder.outputFormatting = .sortedKeys
        #expect(String(decoding: try encoder.encode(context), as: UTF8.self) == saved)
    }
}
