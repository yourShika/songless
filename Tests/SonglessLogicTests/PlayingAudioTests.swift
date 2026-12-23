import Foundation
import Testing
@testable import SonglessLogic

/// Whose audio plays for a song: what Flow and Skip Silence measured is kept under it. The Windows twin of the first test is
/// windows/tests/OpenMusic.Core.Tests/PlayingAudioTests.cs; both read Fixtures/download-audio.json.
@Suite struct PlayingAudioTests {
    private struct Case: Decodable {
        struct Song: Decodable { var id: String, extra: [String: String]? }
        struct Download: Decodable { var track: Song, source: Song? }
        var name: String, track: Song, download: Download?, audio: String?
    }

    private static func track(_ song: Case.Song) throws -> Track {
        let parts = song.id.split(separator: ":", maxSplits: 1).map(String.init)
        return SonglessLogicTests.song("Song", "Artist", provider: try #require(ProviderID(rawValue: parts[0])), id: parts[1], extra: song.extra ?? [:])
    }

    @Test func aMeasurementBelongsToTheRecordingThatPlays() throws {
        for c in try JSONDecoder().decode([Case].self, from: fixture("download-audio")) {
            let track = try Self.track(c.track)
            let saved = try c.download.map { DownloadedSong(track: try Self.track($0.track), source: try $0.source.map(Self.track), file: "a.m4a", bytes: 1) }
            // Found as the player finds it.
            let download = saved.flatMap { DownloadedSong.lookup(playing: track, in: [$0.id: $0]) }
            #expect((download == nil) == (saved == nil), "\(c.name)")
            #expect(DownloadedSong.audioID(of: track, download: download) == c.audio, "\(c.name)")
            if let download { #expect(download.audioID == c.audio, "\(c.name)") }
        }
    }

    private let video = song("Song", "Artist", provider: .youtubeMusic, id: "video")
    private let spotify = song("Song", "Artist", provider: .spotify, id: "s1")

    private func download(_ track: Track, from source: Track? = nil) -> DownloadedSong {
        DownloadedSong(track: track, source: source, file: "a.m4a", bytes: 1)
    }

    @Test func theEditorTakesTheCopyThatWillPlay() {
        // Main Service SoundCloud with Only This Service.
        #expect(PlayingCopy.of(video, download: nil, elsewhere: .soundcloud, exact: true) == .on(.soundcloud))
        #expect(PlayingCopy.of(spotify, download: nil, elsewhere: .soundcloud, exact: true) == .on(.soundcloud))
        // A download goes first: its own audio, or the copy it holds.
        #expect(PlayingCopy.of(video, download: download(video), elsewhere: .soundcloud, exact: true) == .itself)
        let copy = song("Song", "Artist", provider: .soundcloud, id: "c1")
        let saved = download(video, from: copy)
        #expect(PlayingCopy.of(video, download: saved, elsewhere: .soundcloud, exact: true) == .saved(saved.playableTrack))
        // Swapped already, or nothing to swap.
        let stand = song("Song", "Artist", provider: .soundcloud, id: "c1", extra: ["substituteFor": video.id])
        #expect(PlayingCopy.of(stand, download: nil, elsewhere: .youtubeMusic, exact: true) == .itself)
        #expect(PlayingCopy.of(video, download: nil, elsewhere: nil, exact: true) == .itself)
        #expect(PlayingCopy.of(spotify, download: nil, elsewhere: nil, exact: true) == .on(.youtubeMusic))
    }

    @Test func aRowLooksForNoCopy() {
        #expect(PlayingCopy.of(video, download: nil, elsewhere: .soundcloud, exact: false) == .itself)
        #expect(PlayingCopy.of(spotify, download: nil, elsewhere: .soundcloud, exact: false) == .on(.youtubeMusic))
        let saved = download(spotify, from: video)
        #expect(PlayingCopy.of(spotify, download: saved, elsewhere: nil, exact: false) == .saved(saved.playableTrack))
    }

    @Test func aDownloadTakesThePlaceOfThePreparedStream() throws {
        let stream = try #require(URL(string: "https://example.com/a")), file = URL(fileURLWithPath: "/downloads/a.m4a")
        #expect(PlayingCopy.takesDownload(file, over: stream, failed: false, repeats: false))
        #expect(!PlayingCopy.takesDownload(nil, over: stream, failed: false, repeats: false))
        #expect(!PlayingCopy.takesDownload(file, over: file, failed: false, repeats: false))
        #expect(!PlayingCopy.takesDownload(file, over: stream, failed: true, repeats: false))
        #expect(!PlayingCopy.takesDownload(file, over: stream, failed: false, repeats: true))
    }
}
