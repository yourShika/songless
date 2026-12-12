import Foundation
import OpenMusicCore
#if canImport(Vision)
import Vision
#endif

/// The lines of text in a screenshot, read on the iPhone (nothing is sent anywhere). `SongListText` makes songs of them.
nonisolated enum ScreenshotText {
    @concurrent static func read(_ data: Data) async -> [SeenLine] {
        #if canImport(Vision)
        // A long scrolled screenshot keeps its small text readable at this size.
        guard let image = PictureReader.image(data, maxSize: 4096) else { return [] }
        let request = VNRecognizeTextRequest()
        request.recognitionLevel = .accurate
        // Names aren't words of a language.
        request.usesLanguageCorrection = false
        request.automaticallyDetectsLanguage = true
        let wanted = ["en-US", "de-DE", "pl-PL", "ru-RU", "uk-UA", "es-ES", "fr-FR", "pt-BR", "it-IT", "ja-JP", "ko-KR", "zh-Hans"]
        if let known = try? request.supportedRecognitionLanguages() { request.recognitionLanguages = wanted.filter(known.contains) }
        do {
            try VNImageRequestHandler(cgImage: image, options: [:]).perform([request])
        } catch {
            return []
        }
        return (request.results ?? []).compactMap { seen in
            guard let text = seen.topCandidates(1).first, text.confidence >= 0.3 else { return nil }
            // Vision counts from the bottom.
            let box = seen.boundingBox
            return SeenLine(text: text.string, x: box.minX, y: 1 - box.maxY, width: box.width, height: box.height)
        }
        #else
        return []
        #endif
    }
}
