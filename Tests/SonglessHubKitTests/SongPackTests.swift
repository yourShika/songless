import Foundation
import Testing
@testable import SonglessHubKit

/// Songless's own file (hub/PROTOCOL.md 7e). The hub's SongPackTests reads the same bytes.
struct SongPackTests {
    private func bytes(_ base64: String) -> Data { Data(base64Encoded: base64) ?? Data() }

    @Test func aPackOfAnotherAppIsRead() throws {
        let pack = try #require(SongPack(bytes("U0xQMbIAAAB7ImtleSI6Imx5cmljczp5b3V0dWJlTXVzaWM6YWJjIiwibW9yZSI6MSwiaXRlbXMiOlt7ImtpbmQiOiJseXJpY3MiLCJzaXplIjo1LCJhdCI6MTc2NTM5NjgwMDAwMCwiaW5mbyI6eyJzb3VyY2UiOiJMUkNMSUIifX0seyJraW5kIjoibGF0ZXIiLCJzaXplIjowfSx7ImtpbmQiOiJjYW52YXMiLCJzaXplIjozfV19aGVsbG8AAQI=")))
        #expect(pack.key == "lyrics:youtubeMusic:abc")
        #expect(pack.items.map(\.kind) == ["lyrics", "later", "canvas"])
        #expect(pack.item(PackKind.lyrics)?.bytes == Data("hello".utf8))
        #expect(pack.items[0].at == 1_765_396_800_000)
        #expect(pack.items[0].info == ["source": "LRCLIB"])
        #expect(pack.item(PackKind.canvas)?.bytes == Data([0, 1, 2]))
        #expect(pack.item(PackKind.tracks) == nil)
    }

    @Test func whatIsWrittenIsReadAndTheSameEveryTime() throws {
        let pack = SongPack(key: "playlist:spotify:ü", items: [
            PackItem(kind: "playlist", bytes: Data("{}".utf8), info: ["b": "2", "a": "ä/"], at: 5),
            PackItem(kind: "tracks", bytes: Data()),
        ])
        let data = try pack.data()
        #expect(try pack.data() == data)
        #expect(SongPack(data) == pack)
        // A piece of something larger.
        #expect(SongPack((Data([9, 9]) + data).dropFirst(2)) == pack)
    }

    @Test(arguments: ["",
                      "U0xQMhYAAAB7ImtleSI6ImEiLCJpdGVtcyI6W119",
                      "U0xQMbIAAAB7ImtleSI6Imx5cmljczp5b3V0dWJlTXVzaWM6YWJjIiwibW9yZSI6MSwiaXRlbXMiOlt7ImtpbmQiOiJseXJpY3MiLCJzaXplIjo1LCJhdCI6MTc2NTM5NjgwMDAwMCwiaW5mbyI6eyJzb3VyY2UiOiJMUkNMSUIifX0seyJraW5kIjoibGF0ZXIiLCJzaXplIjowfSx7ImtpbmQiOiJjYW52YXMiLCJzaXplIjozfV19aGVsbG8AAQ==",
                      "U0xQMbIAAAB7ImtleSI6Imx5cmljczp5b3V0dWJlTXVzaWM6YWJjIiwibW9yZSI6MSwiaXRlbXMiOlt7ImtpbmQiOiJseXJpY3MiLCJzaXplIjo1LCJhdCI6MTc2NTM5NjgwMDAwMCwiaW5mbyI6eyJzb3VyY2UiOiJMUkNMSUIifX0seyJraW5kIjoibGF0ZXIiLCJzaXplIjowfSx7ImtpbmQiOiJjYW52YXMiLCJzaXplIjozfV19aGVsbG8AAQJ4",
                      "U0xQMRUAAAB7ImtleSI6IiIsIml0ZW1zIjpbXX0=",
                      "U0xQMSwAAAB7ImtleSI6ImEiLCJpdGVtcyI6W3sia2luZCI6IngiLCJzaXplIjotMX1dfQ==",
                      "U0xQMf////97fQ==",
                      "U0xQMQIAAAB7XQ==",
    ]) func anythingElseIsNotAPack(_ base64: String) {
        #expect(SongPack(bytes(base64)) == nil)
    }
}
