import AVFoundation
import CoreGraphics
import Foundation
import OpenMusicCore
#if canImport(Vision)
import Vision
#endif

/// Tells a lyric video by its picture: the words of the song written large over most of it, different words from frame
/// to frame. Its title often doesn't say so ("Bad Habit" with the lines burnt in), so the clip itself is read.
///
/// A channel's logo or a title card at the start stays the same or shows once, so it doesn't count: it takes big
/// text (at least `minimumHeight` of the frame) in most sampled frames, and several different lines among them.
enum CanvasText {
    /// Frames read, spread over the clip.
    static let frames = 6
    /// Frames with big text, out of `frames`, that make a lyric video…
    static let textFrames = 3
    /// …with at least this many different lines among them.
    static let differentLines = 3
    /// Text lower than this share of the frame's height is a caption, a logo or credits, not lyrics.
    static let minimumHeight: Float = 0.045
    /// Fewer letters in a frame than this aren't a line of lyrics.
    static let minimumLetters = 6

    struct Reading {
        /// Frames with big text.
        var textFrames: Int
        /// Different lines read among them.
        var lines: Set<String>
        var isLyrics: Bool { textFrames >= CanvasText.textFrames && lines.count >= CanvasText.differentLines }
        var summary: String {
            "text in \(textFrames) of \(CanvasText.frames) frames, \(lines.count) different" + (lines.first.map { ", e.g. “\($0)”" } ?? "")
        }
    }

    /// Reads `frames` frames of the clip. Nil where text can't be read here (no Vision) or the frames don't load.
    nonisolated static func read(_ asset: AVAsset, length: TimeInterval) async -> Reading? {
        #if canImport(Vision)
        nonisolated(unsafe) let generator = AVAssetImageGenerator(asset: asset)
        generator.appliesPreferredTrackTransform = true
        generator.maximumSize = CGSize(width: 960, height: 960)
        generator.requestedTimeToleranceBefore = CMTime(seconds: 0.3, preferredTimescale: 600)
        generator.requestedTimeToleranceAfter = CMTime(seconds: 0.3, preferredTimescale: 600)
        var read = 0
        var withText = 0
        var lines = Set<String>()
        for i in 0..<frames {
            let t = 0.3 + (length - 0.6) * Double(i) / Double(frames - 1)
            guard let image = try? await generator.image(at: CMTime(seconds: t, preferredTimescale: 600)).image else { continue }
            read += 1
            let text = recognize(image)
            if text.filter(\.isLetter).count >= minimumLetters {
                withText += 1
                lines.insert(text)
            }
        }
        guard read >= frames - 2 else { return nil }
        return Reading(textFrames: withText, lines: lines)
        #else
        return nil
        #endif
    }

    #if canImport(Vision)
    /// The big text in the picture, lowercased, letters and spaces only.
    private nonisolated static func recognize(_ image: CGImage) -> String {
        let request = VNRecognizeTextRequest()
        // The accurate reader: the fast one knows Latin letters only, and Russian, Ukrainian, Japanese or Korean lines
        // went through as "no text".
        request.recognitionLevel = .accurate
        request.usesLanguageCorrection = false
        request.automaticallyDetectsLanguage = true
        let wanted = ["en-US", "ru-RU", "uk-UA", "de-DE", "pl-PL", "es-ES", "fr-FR", "pt-BR", "it-IT", "ja-JP", "ko-KR", "zh-Hans"]
        if let known = try? request.supportedRecognitionLanguages() {
            request.recognitionLanguages = wanted.filter(known.contains)
        }
        request.minimumTextHeight = minimumHeight
        do {
            try VNImageRequestHandler(cgImage: image, options: [:]).perform([request])
        } catch {
            return ""
        }
        let words = (request.results ?? [])
            .filter { $0.boundingBox.height >= CGFloat(minimumHeight) }
            .compactMap { $0.topCandidates(1).first }
            .filter { $0.confidence >= 0.4 }
            .map(\.string)
        let joined = words.joined(separator: " ").lowercased()
        return String(joined.map { $0.isLetter ? $0 : " " }).split(separator: " ").joined(separator: " ")
    }
    #endif
}
