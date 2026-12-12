import Foundation
import Testing
@testable import SonglessLogic

/// Songs out of text and screenshots. The Windows twin is windows/tests/OpenMusic.Core.Tests/SongListTextTests.cs; both
/// read Fixtures/song-lists.json (made-up songs, places as text recognition gives them).
@Suite struct SongListTextTests {
    private struct Cases: Decodable {
        struct Song: Decodable { var artist: String; var title: String; var duration: Double?; var album: String; var link: String }
        struct Line: Decodable { var text: String; var x: Double; var y: Double; var width: Double; var height: Double }
        struct Case: Decodable {
            var name: String
            var text: String?
            var lines: [Line]?
            var titleFirst: Bool?
            var listName: String?
            var songs: [Song]
            var wanted: [PlaylistFileEntry] {
                songs.map { PlaylistFileEntry(title: $0.title, artist: $0.artist, album: $0.album, duration: $0.duration, link: $0.link) }
            }
        }
        var texts: [Case]
        var pictures: [Case]
    }

    private let cases: Cases
    init() throws { cases = try JSONDecoder().decode(Cases.self, from: fixture("song-lists")) }

    @Test func texts() {
        for c in cases.texts {
            let found = SongListText.parse(c.text ?? "", titleFirst: c.titleFirst ?? false)
            #expect(found.songs == c.wanted, "\(c.name)")
            #expect(found.name == c.listName, "\(c.name)")
        }
    }

    @Test func pictures() {
        for c in cases.pictures {
            let found = SongListText.parse((c.lines ?? []).map { SeenLine(text: $0.text, x: $0.x, y: $0.y, width: $0.width, height: $0.height) })
            #expect(found.songs == c.wanted, "\(c.name)")
            #expect(found.name == c.listName, "\(c.name)")
        }
    }

    /// The lines shown for checking read back as the same songs.
    @Test func textReadsBack() {
        let songs = [PlaylistFileEntry(title: "Paper Moon", artist: "Blue Foxes", duration: 185), PlaylistFileEntry(title: "Nacht - Live", artist: "Duo X"),
                     PlaylistFileEntry(title: "Regen"), PlaylistFileEntry(title: "B", artist: "A")]
        #expect(SongListText.parse(SongListText.text(of: songs)).songs == songs)
        #expect(SongListText.joined(songs, Array(songs.dropFirst())).count == 4)
    }

    /// Stats with an imported history: what only has a name is looked up, the rest stays; and no name without a song gets
    /// into a playlist.
    @Test func onlyNamesAreLookedUp() {
        let named = ImportedSong(provider: .spotify, trackID: nil, title: "Regen", artist: "Anna", album: nil).track
        let known = song("Paper Moon", "Blue Foxes", id: "y1")
        #expect(known.lookedUp(on: .spotify) == known)
        let listed = named.lookedUp(on: .youtubeMusic)
        #expect(listed.isListed && listed.listedID == nil && listed.title == "Regen" && listed.artistLine == "Anna")
        #expect(Mix.songs([named, known, listed, known]) == [known])
    }

    /// Only the copy iOS made in the app's own Documents/Inbox may be deleted, never a file of the listener's.
    @Test func onlyTheAppsOwnInboxHoldsCopies() throws {
        let base = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: base) }
        let documents = base.appendingPathComponent("App/Documents", isDirectory: true)
        let drive = base.appendingPathComponent("Drive/Inbox", isDirectory: true)
        for folder in [documents.appendingPathComponent("Inbox/Mine"), drive] { try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true) }
        let link = base.appendingPathComponent("Link", isDirectory: true)
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: base.appendingPathComponent("App", isDirectory: true))
        func isCopy(_ folder: URL) -> Bool { PlaylistFiles.isHandedCopy(folder.appendingPathComponent("a.songless"), documents: documents) }
        #expect(isCopy(documents.appendingPathComponent("Inbox")))
        #expect(isCopy(link.appendingPathComponent("Documents/Inbox")))
        #expect(!isCopy(documents))
        #expect(!isCopy(documents.appendingPathComponent("Inbox/Mine")))
        #expect(!isCopy(drive))
        #expect(!isCopy(documents.appendingPathComponent("Inbox/../../../Drive/Inbox")))
    }

    @Test func listedSongsAreTold() {
        let track = Track(listed: PlaylistFileEntry(title: "Paper Moon", artist: "Blue Foxes, Anna & Kim"), service: .spotify)
        #expect(track.isListed)
        #expect(track.artists.map(\.name) == ["Blue Foxes", "Anna", "Kim"])
        #expect(!song("A", "B").isListed)
    }
}
