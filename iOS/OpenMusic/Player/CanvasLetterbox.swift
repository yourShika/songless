import AVFoundation
import CoreGraphics
import OpenMusicCore
import UIKit

/// Many music videos carry black bars inside the picture (a cinema-wide film in a 16:9 frame). Canvas fills the
/// screen by cropping the sides, so such bars would show as black bands above and below; this finds them so the
/// clip can be zoomed until they are gone. The math is `CanvasBars` (shared with Windows and Android): only true black,
/// read as each pixel's brightest channel, and only bars in pairs of about the same size.
enum CanvasLetterbox {
    /// The picture's lit part in the frame, normalized (0...1), or nil when there are no bars worth removing.
    typealias Box = CanvasBars.Box

    private static var memory: [String: Box?] = [:]
    /// The second key: what the first one kept was found by looser rules (dark violet counted as black), so it is
    /// dropped once and every clip is looked at again.
    private static let defaultsKey = "canvas.letterbox.2"
    private static let oldDefaultsKey = "canvas.letterbox"

    static func cached(_ key: String) -> Box?? {
        forgetOld()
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

    private static var forgotOld = false

    private static func forgetOld() {
        guard !forgotOld else { return }
        forgotOld = true
        if UserDefaults.standard.object(forKey: oldDefaultsKey) != nil { UserDefaults.standard.removeObject(forKey: oldDefaultsKey) }
    }

    /// Looks at a few frames; a band counts as bar only where it is dark in all of them (a dark scene isn't a bar).
    nonisolated static func detect(_ asset: AVAsset, at times: [Double]) async -> Box? {
        // Used by this one task only, one frame at a time.
        nonisolated(unsafe) let generator = AVAssetImageGenerator(asset: asset)
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: 160, height: 160)
        generator.requestedTimeToleranceBefore = CMTime(seconds: 0.5, preferredTimescale: 600)
        generator.requestedTimeToleranceAfter = CMTime(seconds: 0.5, preferredTimescale: 600)
        var frames: [Box?] = []
        for t in times {
            guard let image = try? await generator.image(at: CMTime(seconds: t, preferredTimescale: 600)).image else { continue }
            frames.append(box(in: image))
        }
        return CanvasBars.combine(frames)
    }

    private nonisolated static func box(in image: CGImage) -> Box? {
        let w = image.width, h = image.height
        guard w > 8, h > 8 else { return nil }
        // In color: a pixel's brightest channel tells black from dark violet, which gray doesn't.
        var pixels = [UInt8](repeating: 0, count: w * h * 4)
        guard let context = CGContext(data: &pixels, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
                                      space: CGColorSpaceCreateDeviceRGB(),
                                      bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        return CanvasBars.frame(CanvasBars.brightest(pixels), width: w, height: h)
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
