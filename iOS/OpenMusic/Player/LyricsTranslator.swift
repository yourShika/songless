import OpenMusicCore
import SwiftUI
import Translation
import NaturalLanguage

/// Probe.
@MainActor
enum TranslationProbe {
    static func status(from: String, to: String) async -> String {
        switch await LanguageAvailability().status(from: Locale.Language(identifier: from), to: Locale.Language(identifier: to)) {
        case .installed: "installed"
        case .supported: "supported"
        case .unsupported: "unsupported"
        @unknown default: "unknown"
        }
    }
    static func installed(from: String, to: String, texts: [String]) async throws -> [String] {
        let session = TranslationSession(installedSource: Locale.Language(identifier: from), target: Locale.Language(identifier: to))
        let answers = try await session.translations(from: texts.map { TranslationSession.Request(sourceText: $0) })
        return answers.map(\.targetText)
    }
}

struct TranslationProbeView: View {
    @State private var configuration: TranslationSession.Configuration?
    var body: some View {
        Color.clear.translationTask(configuration) { session in
            try? await session.prepareTranslation()
        }
    }
}
