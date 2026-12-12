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
}
