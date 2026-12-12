import AVFoundation
import CoreGraphics
import UIKit

/// Many music videos carry black bars inside the picture (a cinema-wide film in a 16:9 frame). Canvas fills the
/// screen by cropping the sides, so such bars would show as black bands above and below; this finds them so the
/// clip can be zoomed until they are gone.
enum CanvasLetterbox {
    /// The picture's lit part in the frame, normalized (0...1), or nil when there are no bars worth removing.
    struct Box: Codable, Equatable {
        var top: Double, bottom: Double, left: Double, right: Double
    }

    private static var memory: [String: Box?] = [:]
    private static let defaultsKey = "canvas.letterbox"

    static func cached(_ key: String) -> Box?? {
        if let hit = memory[key] { return hit }
        if let stored = (UserDefaults.standard.dictionary(forKey: defaultsKey) as? [String: Data])?[key] {
            let box = try? JSONDecoder().decode(Box?.self, from: stored)
            memory[key] = box ?? nil
            return box ?? nil
        }
        return nil
    }

    static func remember(_ box: Box?, for key: String) {
        memory[key] = box
        var all = (UserDefaults.standard.dictionary(forKey: defaultsKey) as? [String: Data]) ?? [:]
        all[key] = try? JSONEncoder().encode(box)
        while all.count > 400, let any = all.keys.first { all.removeValue(forKey: any) }
        UserDefaults.standard.set(all, forKey: defaultsKey)
    }

    /// Looks at a few frames; a band counts as bar only where it is dark in all of them (a dark scene isn't a bar).
    nonisolated static func detect(_ asset: AVAsset, at times: [Double]) async -> Box? {
        // Used by this one task only, one frame at a time.
        nonisolated(unsafe) let generator = AVAssetImageGenerator(asset: asset)
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: 160, height: 160)
        generator.requestedTimeToleranceBefore = CMTime(seconds: 0.5, preferredTimescale: 600)
        generator.requestedTimeToleranceAfter = CMTime(seconds: 0.5, preferredTimescale: 600)
        var result: Box?
        var frames = 0
        for t in times {
            guard let image = try? await generator.image(at: CMTime(seconds: t, preferredTimescale: 600)).image,
                  let box = box(in: image) else { continue }
            frames += 1
            // Keep the smallest bars seen: the picture reaches at least that far in some frame.
            result = result.map { Box(top: min($0.top, box.top), bottom: max($0.bottom, box.bottom),
                                      left: min($0.left, box.left), right: max($0.right, box.right)) } ?? box
        }
        guard frames > 0, let r = result else { return nil }
        // Bars thinner than 4 % aren't worth a zoom.
        let vertical = r.top > 0.04 || r.bottom < 0.96
        let horizontal = r.left > 0.04 || r.right < 0.96
        return vertical || horizontal ? r : nil
    }

    private nonisolated static func box(in image: CGImage) -> Box? {
        let w = image.width, h = image.height
        guard w > 8, h > 8 else { return nil }
        var pixels = [UInt8](repeating: 0, count: w * h)
        guard let context = CGContext(data: &pixels, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w,
                                      space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        func dark(_ values: some Sequence<UInt8>) -> Bool {
            var sum = 0, count = 0, peak: UInt8 = 0
            for v in values { sum += Int(v); count += 1; peak = max(peak, v) }
            return count > 0 && sum / count < 22 && peak < 70
        }
        func rowDark(_ y: Int) -> Bool { dark(pixels[(y * w)..<(y * w + w)]) }
        func columnDark(_ x: Int) -> Bool { dark(stride(from: x, to: w * h, by: w).lazy.map { pixels[$0] }) }
        var top = 0; while top < h / 2, rowDark(top) { top += 1 }
        var bottom = h - 1; while bottom > h / 2, rowDark(bottom) { bottom -= 1 }
        var left = 0; while left < w / 2, columnDark(left) { left += 1 }
        var right = w - 1; while right > w / 2, columnDark(right) { right -= 1 }
        // All dark (a black frame): no answer from this one.
        if top >= h / 2 || left >= w / 2 { return nil }
        return Box(top: Double(top) / Double(h), bottom: Double(bottom + 1) / Double(h),
                   left: Double(left) / Double(w), right: Double(right + 1) / Double(w))
    }

    /// The zoom and shift that make the lit part fill `view` (aspect fill of a `video`-sized picture), at most 2.4×.
    static func transform(box: Box, video: CGSize, view: CGSize) -> CGAffineTransform {
        guard video.width > 0, video.height > 0, view.width > 0, view.height > 0 else { return .identity }
        let fill = max(view.width / video.width, view.height / video.height)
        let shownW = video.width * fill * (box.right - box.left)
        let shownH = video.height * fill * (box.bottom - box.top)
        let scale = min(2.4, max(1, view.width / shownW, view.height / shownH))
        guard scale > 1.001 else { return .identity }
        // Move the lit part's center to the view's center, but never so far that the picture's edge comes into view
        // (a shift past it left an empty strip at the side).
        let pictureW = video.width * fill * scale, pictureH = video.height * fill * scale
        let roomX = max(0, (pictureW - view.width) / 2), roomY = max(0, (pictureH - view.height) / 2)
        let dx = min(roomX, max(-roomX, (0.5 - (box.left + box.right) / 2) * pictureW))
        let dy = min(roomY, max(-roomY, (0.5 - (box.top + box.bottom) / 2) * pictureH))
        return CGAffineTransform(translationX: dx, y: dy).scaledBy(x: scale, y: scale)
    }
}
