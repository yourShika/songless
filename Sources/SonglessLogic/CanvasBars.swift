import Foundation

/// Many music videos carry black bars inside the picture (a cinema-wide film in a 16:9 frame). Canvas fills its view by
/// cropping, so such bars would show as black bands; this finds them in a few sampled frames so the clip can be zoomed
/// until they are gone (the iPhone's `CanvasLetterbox` samples the frames; Windows and Android: `CanvasLetterbox.cs`).
/// Each pixel is read as its brightest color channel, so a dark colored picture (deep violet, night blue) isn't a bar,
/// and bars count only in pairs of about the same size, above and below or left and right.
public enum CanvasBars {
    /// The picture's lit part in the frame, normalized (0...1).
    public struct Box: Codable, Equatable, Sendable {
        public var top: Double, bottom: Double, left: Double, right: Double

        public init(top: Double, bottom: Double, left: Double, right: Double) {
            self.top = top
            self.bottom = bottom
            self.left = left
            self.right = right
        }
    }

    /// Bars thinner than this (of the frame) aren't worth a zoom.
    public static let thinnest = 0.04
    /// Opposite bars may differ by this much (of the frame): a logo in one of them, a soft edge.
    public static let uneven = 0.07

    /// The brightest of each pixel's three color channels, from 4 bytes a pixel (RGBA or BGRA alike): what `frame` reads.
    /// A plain gray would make dark violet (20, 10, 40) look black.
    public static func brightest(_ fourChannel: [UInt8]) -> [UInt8] {
        let count = fourChannel.count / 4
        var values = [UInt8](repeating: 0, count: count)
        fourChannel.withUnsafeBufferPointer { px in
            for i in 0..<count { values[i] = max(px[4 * i], px[4 * i + 1], px[4 * i + 2]) }
        }
        return values
    }

    /// The lit part of one frame (each pixel's brightest channel, row by row), or nil for a frame that is all dark (a
    /// black frame says nothing). A row or column counts as bar when its average is under 22 and no pixel over 70.
    public static func frame(_ values: [UInt8], width w: Int, height h: Int) -> Box? {
        guard w > 8, h > 8, values.count >= w * h else { return nil }
        return values.withUnsafeBufferPointer { px -> Box? in
            func dark(_ start: Int, _ count: Int, _ stride: Int) -> Bool {
                var sum = 0, peak: UInt8 = 0
                for i in 0..<count {
                    let v = px[start + i * stride]
                    sum += Int(v)
                    peak = max(peak, v)
                }
                return count > 0 && sum / count < 22 && peak < 70
            }
            var top = 0; while top < h / 2, dark(top * w, w, 1) { top += 1 }
            var bottom = h - 1; while bottom > h / 2, dark(bottom * w, w, 1) { bottom -= 1 }
            var left = 0; while left < w / 2, dark(left, h, w) { left += 1 }
            var right = w - 1; while right > w / 2, dark(right, h, w) { right -= 1 }
            // All dark (a black frame): no answer from this one.
            if top >= h / 2 || left >= w / 2 { return nil }
            return Box(top: Double(top) / Double(h), bottom: Double(bottom + 1) / Double(h),
                       left: Double(left) / Double(w), right: Double(right + 1) / Double(w))
        }
    }

    /// The frames together: a band counts as bar only where it is dark in all of them (the smallest bars seen). On each
    /// axis both bars must be at least 4 % and about the same size, else that axis is left as it is (a dark sky above, a
    /// dark floor below, a picture lit off-center); nil when neither axis has bars.
    public static func combine(_ frames: [Box?]) -> Box? {
        var result: Box?
        for case let box? in frames {
            result = result.map { Box(top: min($0.top, box.top), bottom: max($0.bottom, box.bottom),
                                      left: min($0.left, box.left), right: max($0.right, box.right)) } ?? box
        }
        guard let found = result else { return nil }
        func paired(_ a: Double, _ b: Double) -> Bool { a >= thinnest && b >= thinnest && abs(a - b) <= uneven }
        let vertical = paired(found.top, 1 - found.bottom)
        let horizontal = paired(found.left, 1 - found.right)
        guard vertical || horizontal else { return nil }
        return Box(top: vertical ? found.top : 0, bottom: vertical ? found.bottom : 1,
                   left: horizontal ? found.left : 0, right: horizontal ? found.right : 1)
    }
}
