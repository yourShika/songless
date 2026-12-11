import AVFoundation
import CoreGraphics
import Foundation
import ImageIO
import OpenMusicCore

/// Tells a video whose picture moves from a single still picture with the song under it (a cover image, often with
/// a spectrum or a progress bar), which would make a dull Canvas, and from a black one.
///
/// Measured on real uploads (64×36 gray, 0–255): music videos and fan edits differ by 21–80 between frames a few
/// seconds apart, stills and visualizer uploads by 0–6. Storyboard thumbnails (the scrub previews, 2 s or more apart
/// over the whole video): 28–68 against 1–9.
enum CanvasStill {
    /// Below this mean difference between four frames of the clip, the picture doesn't move.
    static let stillClip = 7.0
    /// Below this median difference between neighbouring storyboard thumbnails, the whole video is a still.
    static let stillStoryboard = 10.0
    /// Below this mean brightness the clip is (nearly) black.
    static let black = 15.0

    struct Measure {
        /// Mean absolute difference between neighbouring sampled frames.
        var difference: Double
        var brightness: Double
    }

    /// Samples four frames of the clip (one at a time, small) and compares them.
    nonisolated static func measure(_ asset: AVAsset, length: TimeInterval) async -> Measure? {
        // Used by this one task only, one frame at a time.
        nonisolated(unsafe) let generator = AVAssetImageGenerator(asset: asset)
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: 160, height: 160)
        generator.requestedTimeToleranceBefore = CMTime(seconds: 0.3, preferredTimescale: 600)
        generator.requestedTimeToleranceAfter = CMTime(seconds: 0.3, preferredTimescale: 600)
        var frames: [[UInt8]] = []
        for i in 0..<4 {
            let t = 0.4 + (length - 0.8) * Double(i) / 3
            guard let image = try? await generator.image(at: CMTime(seconds: t, preferredTimescale: 600)).image,
                  let pixels = gray(image, width: 64, height: 36) else { continue }
            frames.append(pixels)
        }
        guard frames.count >= 3 else { return nil }
        let differences = zip(frames, frames.dropFirst()).map { difference($0, $1) }
        let brightness = frames.map { Double($0.reduce(0) { $0 + Int($1) }) / Double($0.count) }.reduce(0, +) / Double(frames.count)
        return Measure(difference: differences.reduce(0, +) / Double(differences.count), brightness: brightness)
    }

    /// The median difference between neighbouring thumbnails of the video's storyboard (one sprite sheet, tens of
    /// KB), or nil when there is none or it doesn't load.
    nonisolated static func storyboardDifference(spec: String) async -> Double? {
        let parts = spec.components(separatedBy: "|")
        guard parts.count >= 2 else { return nil }
        // Level 1 (80×45, up to 100 per sheet) when there is one: enough thumbnails, small sheet.
        let level = parts.count >= 3 ? 1 : 0
        let fields = parts[level + 1].components(separatedBy: "#")
        guard fields.count >= 8, let w = Int(fields[0]), let h = Int(fields[1]), let count = Int(fields[2]),
              let cols = Int(fields[3]), let rows = Int(fields[4]), w > 4, h > 4 else { return nil }
        let name = fields[6].replacingOccurrences(of: "$M", with: "0")
        let address = parts[0].replacingOccurrences(of: "$L", with: String(level)).replacingOccurrences(of: "$N", with: name)
            + "&sigh=" + fields[7]
        guard let url = URL(string: address) else { return nil }
        var request = URLRequest(url: url, timeoutInterval: 15)
        request.setValue(InnerTubeProfile.visionOS.userAgent, forHTTPHeaderField: "User-Agent")
        guard let (data, response) = try? await URLSession.shared.data(for: request),
              (response as? HTTPURLResponse)?.statusCode == 200,
              let source = CGImageSourceCreateWithData(data as CFData, nil),
              let image = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return nil }
        let sheetW = image.width, sheetH = image.height
        guard let pixels = gray(image, width: sheetW, height: sheetH) else { return nil }
        var tiles: [[UInt8]] = []
        for index in 0..<min(count, cols * rows) {
            let x0 = (index % cols) * w, y0 = (index / cols) * h
            guard x0 + w <= sheetW, y0 + h <= sheetH else { continue }
            var tile = [UInt8](repeating: 0, count: w * h)
            for y in 0..<h {
                let row = (y0 + y) * sheetW + x0
                for x in 0..<w { tile[y * w + x] = pixels[row + x] }
            }
            // Empty cells past the video's end are flat.
            if spread(tile) > 1 { tiles.append(tile) }
        }
        guard tiles.count >= 3 else { return nil }
        let differences = zip(tiles, tiles.dropFirst()).map { difference($0, $1) }.sorted()
        return differences[differences.count / 2]
    }

    private nonisolated static func gray(_ image: CGImage, width: Int, height: Int) -> [UInt8]? {
        var pixels = [UInt8](repeating: 0, count: width * height)
        let drawn = pixels.withUnsafeMutableBytes { buffer -> Bool in
            guard let context = CGContext(data: buffer.baseAddress, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width,
                                          space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return false }
            context.interpolationQuality = .medium
            context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
            return true
        }
        return drawn ? pixels : nil
    }

    private nonisolated static func difference(_ a: [UInt8], _ b: [UInt8]) -> Double {
        guard a.count == b.count, !a.isEmpty else { return 0 }
        var sum = 0
        for i in a.indices { sum += abs(Int(a[i]) - Int(b[i])) }
        return Double(sum) / Double(a.count)
    }

    private nonisolated static func spread(_ pixels: [UInt8]) -> Double {
        let mean = Double(pixels.reduce(0) { $0 + Int($1) }) / Double(max(1, pixels.count))
        let variance = pixels.reduce(0.0) { $0 + (Double($1) - mean) * (Double($1) - mean) } / Double(max(1, pixels.count))
        return variance.squareRoot()
    }
}

/// Videos found to be stills (or black), so they are never tried again.
enum CanvasStills {
    private static let key = "canvas.stills"
    private static let lock = NSLock()

    static func contains(_ videoID: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        return (UserDefaults.standard.stringArray(forKey: key) ?? []).contains(videoID)
    }

    static func remember(_ videoID: String) {
        lock.lock(); defer { lock.unlock() }
        var all = UserDefaults.standard.stringArray(forKey: key) ?? []
        guard !all.contains(videoID) else { return }
        all.append(videoID)
        if all.count > 600 { all.removeFirst(all.count - 600) }
        UserDefaults.standard.set(all, forKey: key)
    }
}

/// Songs for which no usable video was found: not searched again for three days.
enum CanvasMisses {
    private static let key = "canvas.misses"
    static let rest: TimeInterval = 3 * 86_400
    private static let lock = NSLock()

    static func isResting(_ song: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        guard let at = (UserDefaults.standard.dictionary(forKey: key) as? [String: Double])?[song] else { return false }
        return Date().timeIntervalSince1970 - at < rest
    }

    static func remember(_ song: String) {
        lock.lock(); defer { lock.unlock() }
        let now = Date().timeIntervalSince1970
        var all = ((UserDefaults.standard.dictionary(forKey: key) as? [String: Double]) ?? [:]).filter { now - $0.value < rest }
        all[song] = now
        UserDefaults.standard.set(all, forKey: key)
    }

    static func forget(_ song: String) {
        lock.lock(); defer { lock.unlock() }
        var all = (UserDefaults.standard.dictionary(forKey: key) as? [String: Double]) ?? [:]
        guard all.removeValue(forKey: song) != nil else { return }
        UserDefaults.standard.set(all, forKey: key)
    }
}
