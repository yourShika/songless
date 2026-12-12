import Foundation
import Testing
@testable import SonglessLogic

@Suite struct ConnectionWaitTests {
    @Test func looksAheadForASongThatPlays() {
        let downloaded: Set<Int> = [1, 4]
        func next(_ index: Int, wrapping: Bool = false) -> Int? {
            ConnectionWait.next(after: index, count: 6, wrapping: wrapping) { downloaded.contains($0) }
        }
        #expect(next(0) == 1)
        #expect(next(1) == 4)
        #expect(next(4) == nil)
        #expect(next(5) == nil)
        #expect(next(4, wrapping: true) == 1)
        // Never the song itself, however the list is cut.
        #expect(ConnectionWait.next(after: 1, count: 2, wrapping: true) { $0 == 1 } == nil)
        #expect(ConnectionWait.next(after: 0, count: 0, wrapping: true) { _ in true } == nil)
        #expect(ConnectionWait.next(after: 9, count: 3, wrapping: true) { _ in true } == 0)
    }

    private func urlError(_ code: Int, _ words: String) -> NSError {
        NSError(domain: "NSURLErrorDomain", code: code, userInfo: [NSLocalizedDescriptionKey: words])
    }

    @Test func tellsTheConnectionFromTheSong() {
        #expect(ConnectionErrors.isConnection(urlError(-1009, "offline")))
        #expect(ConnectionErrors.isConnection(urlError(-1001, "timed out")))
        // Cancelled, or an answer that makes no sense: not the connection.
        #expect(!ConnectionErrors.isConnection(urlError(-999, "cancelled")))
        #expect(!ConnectionErrors.isConnection(urlError(-1011, "bad server response")))
        // AVFoundation wraps the cause.
        let wrapped = NSError(domain: "AVFoundationErrorDomain", code: -11800, userInfo: [NSUnderlyingErrorKey: urlError(-1005, "connection lost")])
        #expect(ConnectionErrors.isConnection(wrapped))
        #expect(!ConnectionErrors.isConnection(NSError(domain: "AVFoundationErrorDomain", code: -11828)))
    }

    @Test func recognizesItsWordsInAnotherMessage() {
        ConnectionErrors.note(urlError(-1009, "Die Internetverbindung scheint offline zu sein (Test)."))
        ConnectionErrors.note(urlError(-999, "Das wurde abgebrochen (Test)."))
        #expect(ConnectionErrors.explains("Netzwerkfehler: Die Internetverbindung scheint offline zu sein (Test)."))
        #expect(!ConnectionErrors.explains("Netzwerkfehler: Das wurde abgebrochen (Test)."))
        #expect(!ConnectionErrors.explains("This video is not available"))
    }

    /// AVFoundation says the same for a song it can't play as for one the connection stopped.
    @Test func theWordsAroundAConnectionErrorProveNothing() {
        let generic = "The operation could not be completed (Test)."
        ConnectionErrors.note(NSError(domain: "AVFoundationErrorDomain", code: -11800, userInfo: [
            NSLocalizedDescriptionKey: generic, NSUnderlyingErrorKey: urlError(-1005, "The network connection was lost (Test)."),
        ]))
        #expect(!ConnectionErrors.explains(generic))
        #expect(ConnectionErrors.explains("Network: The network connection was lost (Test)."))
    }

    @Test func silenceFillsTheGapsUntilTheSongIsHeard() {
        func silence(wants: Bool = true, plays: Bool = false, waits: Bool = false, background: Bool = true, running: Bool = false) -> SilentGap.Silence {
            SilentGap.silence(wantsSound: wants, soundPlays: plays, waits: waits, inBackground: background, running: running)
        }
        // Waiting for the connection or for Autoplay's songs: at once, also before the phone is locked.
        #expect(silence(waits: true) == .now)
        #expect(silence(waits: true, background: false) == .now)
        // The next try loads: it goes on over it, until the song is heard.
        #expect(silence(running: true) == .now)
        #expect(silence(background: false, running: true) == .now)
        #expect(silence(plays: true, running: true) == .off)
        // A song that loads or buffers in the background: only when that takes long.
        #expect(silence() == .soon)
        #expect(silence(background: false) == .off)
        // Paused, failed, ended, or a call has the sound.
        #expect(silence(wants: false, waits: true, running: true) == .off)
    }
}
