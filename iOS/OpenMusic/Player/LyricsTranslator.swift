import NaturalLanguage
import OpenMusicCore
import SonglessHubKit
import SwiftUI
@preconcurrency import Translation

// Translated lyrics below each line, made on this iPhone by Apple's Translation framework: no text leaves it. What is
// made goes into the shared collection `translation`, so the listener's own PC (which can't translate) and other
// iPhones show it too. A translation that came with the lyrics is used before anything is made.

@MainActor
@Observable
final class LyricsTranslator {
    /// What the lyrics of a song in a language are waiting for.
    enum State: Equatable {
        case working
        /// Apple's languages for this pair aren't on the iPhone yet.
        case needsDownload(from: String)
        /// Sung in the language asked for already.
        case notNeeded
        case unsupported(from: String)
        /// The language couldn't be told.
        case unknownLanguage
        case failed
        case done
    }

    /// The languages to choose from, in the app's order of their names.
    static var choices: [String] { LyricsTranslation.languages.sorted { name($0).localizedStandardCompare(name($1)) == .orderedAscending } }

    static func name(_ code: String) -> String {
        AppLanguage.locale.localizedString(forIdentifier: code) ?? code
    }

    private(set) var states: [String: State] = [:]
    /// Translations that aren't in the shared records: made in a Private Session, or the collection didn't take them.
    private var unsaved: [String: [String: String]] = [:]
    /// Asked by Download: iOS shows its own sheet for it. Nil again as soon as that is over, or the sheet would come up
    /// with the next lyrics by itself.
    private(set) var download: TranslationSession.Configuration?
    /// The translation to try again once iOS has the languages.
    private(set) var downloadKey: String?
    /// Counted up when the languages came, so the lyrics on screen are translated.
    private(set) var downloads = 0

    func state(_ key: String) -> State? { states[key] }

    func lines(_ key: String) -> [String: String]? { unsaved[key] }

    func askDownload(_ key: String, from: String, to: String) {
        downloadKey = key
        download = TranslationSession.Configuration(source: Locale.Language(identifier: from), target: Locale.Language(identifier: to))
    }

    func downloaded(_ worked: Bool) {
        downloadKey = nil
        download = nil
        guard worked else { return }
        // Other songs may have waited for the same languages.
        states = states.filter { if case .needsDownload = $0.value { false } else { true } }
        downloads += 1
    }

    func retry(_ key: String) {
        states[key] = nil
        downloads += 1
    }

    /// Translates the lyrics, unless something says it can't be done; `states[key]` says how it went.
    func translate(_ lyrics: Lyrics, key: String, to target: String) async -> TranslationRecord? {
        var waited = false
        switch states[key] {
        case .notNeeded?, .unsupported?, .unknownLanguage?: return nil
        // The languages may be there by now: from another song, or from the iPhone's settings.
        case .needsDownload?: waited = true
        case .working?, .failed?, .done?, nil: break
        }
        let texts = LyricsTranslation.texts(of: lyrics)
        guard !texts.isEmpty else { states[key] = .notNeeded; return nil }
        // The Download button stays while that is looked up.
        if !waited { states[key] = .working }
        guard let from = Self.language(of: texts.map(\.text)) else { states[key] = .unknownLanguage; return nil }
        if Self.same(from, target) { states[key] = .notNeeded; return nil }
        let source = Locale.Language(identifier: from), goal = Locale.Language(identifier: target)
        switch await LanguageAvailability().status(from: source, to: goal) {
        case .installed: states[key] = .working
        case .supported: states[key] = .needsDownload(from: from); return nil
        case .unsupported: states[key] = .unsupported(from: from); return nil
        @unknown default: states[key] = .unsupported(from: from); return nil
        }
        do {
            let lines = try await Self.run(texts.map { ($0.key, $0.text) }, from: source, to: goal)
            guard !lines.isEmpty else { states[key] = .failed; return nil }
            states[key] = .done
            return TranslationRecord(from: from, lines: lines)
        } catch {
            // Closed meanwhile: the next look tries again.
            states[key] = Task.isCancelled ? nil : .failed
            if !Task.isCancelled { diag("lyrics", "couldn't translate from \(from) to \(target): \(error.localizedDescription)") }
            return nil
        }
    }

    func remember(_ record: TranslationRecord, for key: String) {
        if unsaved.count >= 30 { unsaved = [:] }
        unsaved[key] = record.lines
    }

    func forget() {
        unsaved = [:]
        states = [:]
    }

    @concurrent private static func run(_ texts: [(String, String)], from: Locale.Language, to: Locale.Language) async throws -> [String: String] {
        let session = TranslationSession(installedSource: from, target: to)
        let requests = texts.map { TranslationSession.Request(sourceText: $0.1, clientIdentifier: $0.0) }
        var lines: [String: String] = [:]
        for try await answer in session.translate(batch: requests) {
            if let key = answer.clientIdentifier { lines[key] = answer.targetText }
        }
        return lines
    }

    /// The language most of the lines are in.
    private static func language(of texts: [String]) -> String? {
        let recognizer = NLLanguageRecognizer()
        recognizer.processString(texts.prefix(80).joined(separator: "\n"))
        guard let best = recognizer.dominantLanguage, best != .undetermined,
              recognizer.languageHypotheses(withMaximum: 1)[best, default: 0] > 0.4 else { return nil }
        return best.rawValue
    }

    /// "pt" and "pt-BR", but not the two ways to write Chinese.
    private static func same(_ a: String, _ b: String) -> Bool {
        let one = Locale.Language(identifier: a), two = Locale.Language(identifier: b)
        return one.languageCode == two.languageCode && (one.languageCode?.identifier != "zh" || one.maximalIdentifier == two.maximalIdentifier)
    }
}

/// The lyrics as they are shown: the lines, and what stands below each.
struct ShownLyrics {
    var lyrics: Lyrics
    var below: [String?]?
}

extension AppModel {
    func translationKey(_ track: Track) -> String { TranslationRecord.id(language: lyricsTools.target, song: track.id) }

    /// The lyrics with what is known of their translation, when the listener wants one.
    func withTranslation(_ lyrics: Lyrics, of track: Track) -> ShownLyrics {
        guard lyricsTools.translates else { return ShownLyrics(lyrics: lyrics) }
        if let both = LyricsTranslation.included(in: lyrics) { return ShownLyrics(lyrics: both.lyrics, below: both.below) }
        let key = translationKey(track)
        guard let lines = lyricsTools.translator.lines(key) ?? sharedRecords[.translation][key]?.lines,
              LyricsTranslation.covers(lyrics, translations: lines) else { return ShownLyrics(lyrics: lyrics) }
        return ShownLyrics(lyrics: lyrics, below: LyricsTranslation.below(lyrics, translations: lines))
    }

    /// Makes the translation of the lyrics on screen, unless there is one.
    func translateLyrics(_ lyrics: Lyrics, of track: Track) async {
        guard lyricsTools.translates, withTranslation(lyrics, of: track).below == nil else { return }
        let key = translationKey(track), translator = lyricsTools.translator
        guard let record = await translator.translate(lyrics, key: key, to: lyricsTools.target) else { return }
        // In a Private Session nothing is kept; `translation` is an automatic collection and pauses by itself.
        if !sharedRecords[.translation].set(record, for: key).isDone { translator.remember(record, for: key) }
    }
}

/// Above the lyrics while a translation is wanted and not there: why, and what can be done. Nothing otherwise.
struct TranslationNotice: View {
    let track: Track
    let lyrics: Lyrics
    @Environment(AppModel.self) private var model

    var body: some View {
        let tools = model.lyricsTools, translator = tools.translator
        let key = model.translationKey(track), into = LyricsTranslator.name(tools.target)
        // A stack, not a group: with nothing to say it must still be there, or its tasks never run.
        VStack(spacing: 0) {
            if tools.translates, model.withTranslation(lyrics, of: track).below == nil {
                switch translator.state(key) {
                case .working?:
                    note(Text("Translating…"), busy: true)
                case .needsDownload(let from)?:
                    note(Text("To translate from \(LyricsTranslator.name(from)) into \(into), your iPhone needs to download these languages once."),
                         action: "Download") { translator.askDownload(key, from: from, to: tools.target) }
                case .unsupported(let from)?:
                    note(Text("Your iPhone can't translate from \(LyricsTranslator.name(from)) into \(into)."))
                case .unknownLanguage?:
                    note(Text("These lyrics can't be translated: their language isn't clear."))
                case .failed?:
                    note(Text("The translation didn't work."), action: "Try Again") { translator.retry(key) }
                case .notNeeded?, .done?, nil:
                    EmptyView()
                }
            }
        }
        .task(id: "\(key)|\(tools.translates)|\(translator.downloads)|\(lyrics.lines.count)") { await model.translateLyrics(lyrics, of: track) }
        .translationTask(translator.download) { session in
            // Only for the lyrics whose button was pressed.
            guard await translator.downloadKey == key else { return }
            var worked = true
            do { try await session.prepareTranslation() } catch { worked = false }
            await translator.downloaded(worked)
        }
    }

    private func note(_ text: Text, busy: Bool = false, action: LocalizedStringKey? = nil, perform: @escaping () -> Void = {}) -> some View {
        HStack(spacing: 10) {
            if busy { ProgressView().controlSize(.small).tint(.white) } else { Image(systemName: "translate").accessibilityHidden(true) }
            text.font(.footnote).frame(maxWidth: .infinity, alignment: .leading)
            if let action {
                Button(action, action: perform)
                    .font(.footnote.weight(.bold))
                    .buttonStyle(.plain)
                    .padding(.horizontal, 12)
                    .frame(minHeight: 32)
                    .background(.white.opacity(0.18), in: .capsule)
            }
        }
        .foregroundStyle(.white)
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background(.black.opacity(0.35), in: .rect(cornerRadius: 14, style: .continuous))
        .padding(.bottom, 8)
        .transition(.opacity)
    }
}
