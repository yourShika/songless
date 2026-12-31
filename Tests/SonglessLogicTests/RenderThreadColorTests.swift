import Foundation
import Testing

/// SwiftUI asks a light and dark color for its value on its own render thread too. The app's code belongs to the main
/// actor by default, so such a closure has to say `@Sendable`: without it, iOS ended Songless right after its launch.
@Suite struct RenderThreadColorTests {
    @Test func everyLightAndDarkColorMayBeReadOnTheRenderThread() throws {
        let app = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("iOS/OpenMusic")
        let files = try #require(FileManager.default.enumerator(at: app, includingPropertiesForKeys: nil))
        let color = try NSRegularExpression(pattern: #"UIColor\s*(?:\(\s*dynamicProvider:\s*)?\{\s*(@Sendable)?"#)
        var found = 0
        for case let file as URL in files where file.pathExtension == "swift" {
            let text = try String(contentsOf: file, encoding: .utf8)
            for match in color.matches(in: text, range: NSRange(text.startIndex..., in: text)) {
                // "-> UIColor {" opens a function that returns one.
                let before = Range(match.range, in: text).map { text[..<$0.lowerBound].suffix(3) } ?? ""
                if before == "-> " { continue }
                found += 1
                #expect(match.range(at: 1).location != NSNotFound, "\(file.lastPathComponent): a light and dark color without @Sendable")
            }
        }
        #expect(found >= 3)
    }
}
