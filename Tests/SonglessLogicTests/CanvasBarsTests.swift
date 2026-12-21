import Foundation
import Testing
@testable import SonglessLogic

/// Black bars in a Canvas clip: the same cases as Windows' `KaraokeAndCanvasTests`.
struct CanvasBarsTests {
    /// An RGBA picture: `color` where `lit` says no, light gray where it says yes.
    private func colored(_ w: Int, _ h: Int, _ color: (UInt8, UInt8, UInt8), lit: (Int, Int) -> Bool) -> [UInt8] {
        var px = [UInt8](repeating: 255, count: w * h * 4)
        for y in 0..<h {
            for x in 0..<w {
                let i = (y * w + x) * 4
                let (r, g, b) = lit(x, y) ? (UInt8(90), UInt8(90), UInt8(90)) : color
                px[i] = r; px[i + 1] = g; px[i + 2] = b
            }
        }
        return px
    }

    private func bars(_ rgba: [UInt8], _ w: Int, _ h: Int) -> CanvasBars.Box? {
        let frame = CanvasBars.frame(CanvasBars.brightest(rgba), width: w, height: h)
        return CanvasBars.combine([frame, frame, frame])
    }

    @Test func aDarkPurpleClipHasNoBars() {
        // Dark violet (20, 10, 40 = gray 16) around a lit part from 19 % to 70 % and 8 % to 94 %.
        let w = 160, h = 90
        let px = colored(w, h, (20, 10, 40)) { x, y in
            Double(x) >= 0.08 * Double(w) && Double(x) < 0.94 * Double(w) && Double(y) >= 0.19 * Double(h) && Double(y) < 0.70 * Double(h)
        }
        #expect(bars(px, w, h) == nil)
        #expect(CanvasBars.brightest([20, 10, 40, 255]) == [40])
    }

    @Test func trueBlackBarsOfTwelvePercentAreFound() throws {
        let w = 160, h = 90
        let box = try #require(bars(colored(w, h, (3, 2, 4)) { _, y in y >= 11 && y < 79 }, w, h))
        #expect(abs(box.top - 11 / 90) < 1e-9)
        #expect(abs(box.bottom - 79 / 90) < 1e-9)
        #expect(box.left == 0 && box.right == 1)
    }

    @Test func barsOnlyCountInPairsOfAboutTheSameSize() throws {
        let w = 160, h = 90
        // Black above (19 %), black below (30 %): a dark picture lit off-center.
        #expect(bars(colored(w, h, (0, 0, 0)) { _, y in y >= 17 && y < 63 }, w, h) == nil)
        // Black only above (a night sky).
        #expect(bars(colored(w, h, (0, 0, 0)) { _, y in y >= 15 }, w, h) == nil)
        // Uneven sides are dropped, even bars above and below kept.
        let box = try #require(bars(colored(w, h, (0, 0, 0)) { x, y in y >= 10 && y < 80 && x >= 30 && x < 155 }, w, h))
        #expect(abs(box.top - 10 / 90) < 1e-9)
        #expect(box.left == 0 && box.right == 1)
        // A little uneven is still a pair.
        #expect(bars(colored(w, h, (0, 0, 0)) { _, y in y >= 9 && y < 79 }, w, h) != nil)
    }

    @Test func aBlackFrameSaysNothingAndThinBarsAreIgnored() {
        #expect(CanvasBars.frame([UInt8](repeating: 0, count: 160 * 90), width: 160, height: 90) == nil)
        #expect(bars(colored(160, 90, (0, 0, 0)) { _, y in y >= 2 && y < 88 }, 160, 90) == nil)
        #expect(CanvasBars.combine([nil, nil]) == nil)
    }
}
