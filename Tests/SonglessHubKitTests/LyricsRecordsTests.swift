import Foundation
import Testing
@testable import SonglessHubKit

/// What is remembered about a song's lyrics (collections `lyrics` and `translation`). C# twin: LyricsToolsTests.cs.
@MainActor
@Suite struct LyricsRecordsTests {
    private func read(_ json: String) throws -> LyricsRecord { try JSONDecoder().decode(LyricsRecord.self, from: Data(json.utf8)) }

    @Test func anOffsetThatIsNoneIsLeftOut() throws {
        #expect(try read(#"{"offsetMs":-1500,"choice":"lrclib:7"}"#) == LyricsRecord(offsetMs: -1500, choice: "lrclib:7"))
        for odd in ["1e19", "\"x\"", "true", "3600001", "0"] {
            #expect(try read(#"{"offsetMs":\#(odd),"choice":"none"}"#) == LyricsRecord(choice: "none"), "\(odd)")
        }
        #expect(try read("{}").isEmpty)
        #expect(String(decoding: try JSONEncoder().encode(LyricsRecord(offsetMs: 0)), as: UTF8.self) == "{}")
    }

    @Test func translationsReachTheOtherDevice() {
        let phone = SharedRecordStore(directory: nil, now: { 1_773_518_400_000 }), pc = SharedRecordStore(directory: nil, now: { 1_773_518_400_000 })
        phone.adopt(hub: "hub", seen: 0)
        pc.adopt(hub: "hub", seen: 0)
        let id = TranslationRecord.id(language: "de", song: "youtubeMusic:abc")
        #expect(phone[.translation].set(TranslationRecord(from: "en", lines: ["00ff": "erste Testzeile"]), for: id).isDone)
        #expect(phone[.lyrics].set(LyricsRecord(offsetMs: 300), for: "youtubeMusic:abc").isDone)
        pc.apply(phone.pending(hubNow: 1_773_518_400_000, limit: .max))
        #expect(pc[.translation][id]?.lines["00ff"] == "erste Testzeile")
        #expect(pc[.lyrics]["youtubeMusic:abc"]?.offsetMs == 300)
        // Songless makes translations by itself: none in a Private Session.
        phone.isPrivate = { true }
        #expect(!phone[.translation].set(TranslationRecord(lines: [:]), for: "de:x").isDone)
        #expect(phone[.lyrics].set(LyricsRecord(choice: "none"), for: "youtubeMusic:b").isDone)
    }
}
