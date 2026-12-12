import OpenMusicCore
import SwiftUI
@preconcurrency import Translation
import NaturalLanguage

/// Probe.
enum TranslationProbe {
    static func status(from: String, to: String) async -> String {
        switch await LanguageAvailability().status(from: Locale.Language(identifier: from), to: Locale.Language(identifier: to)) {
        case .installed: "installed"
        case .supported: "supported"
        case .unsupported: "unsupported"
        @unknown default: "unknown"
        }
    }
    @concurrent static func installed(from: String, to: String, texts: [String]) async throws -> [String: String] {
        let session = TranslationSession(installedSource: Locale.Language(identifier: from), target: Locale.Language(identifier: to))
        let requests = texts.map { TranslationSession.Request(sourceText: $0, clientIdentifier: $0) }
        var out: [String: String] = [:]
        for try await answer in session.translate(batch: requests) { out[answer.clientIdentifier ?? ""] = answer.targetText }
        return out
    }
    static func language(of text: String) -> String? { NLLanguageRecognizer.dominantLanguage(for: text)?.rawValue }
}

struct TranslationProbeView: View {
    @State private var configuration: TranslationSession.Configuration?
    var body: some View {
        Color.clear.translationTask(configuration) { session in
            do { try await session.prepareTranslation() } catch { diag("x", "\(error)") }
        }
    }
}
