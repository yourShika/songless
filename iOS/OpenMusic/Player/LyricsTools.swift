import OpenMusicCore
import SonglessHubKit
import SwiftUI

// A song's lyrics the way the listener set them: earlier or later, another version, with a translation below each line
// (LyricsTranslator.swift). Windows: Services/LyricsService.cs, Controls/LyricsView.Tools.cs.

/// What is set for all songs, the lyrics kept on this iPhone, and what is open.
@MainActor
@Observable
final class LyricsTools {
    @ObservationIgnored let library: LyricsLibrary
    @ObservationIgnored private let defaults: UserDefaults

    /// Lyrics of songs heard here stay on this iPhone (Settings › Now Playing).
    var keeps: Bool { didSet { defaults.set(keeps, forKey: Self.keepsKey) } }
    /// A translation shows below each line.
    var translates: Bool { didSet { defaults.set(translates, forKey: Self.translatesKey) } }
    /// Into this language; "" is the app's own.
    var language: String { didSet { defaults.set(language, forKey: Self.languageKey) } }

    /// The song whose lyrics are being moved: the bar shows, and a tap on a line says "sung now".
    var timing: String?
    /// Timings and versions set in a Private Session: gone with it.
    fileprivate var unsaved: [String: LyricsRecord] = [:]
    let translator = LyricsTranslator()

    static let keepsKey = "lyrics.keep", translatesKey = "lyrics.translate", languageKey = "lyrics.translateTo"

    /// Beside the app's other data, not in the iPhone's backup: it is all found again.
    static var defaultDirectory: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("OpenMusic/lyrics", isDirectory: true)
    }

    /// `directory` nil: sample data, kept in a folder of its own that starts empty.
    init(directory: URL?, defaults: UserDefaults = .standard) {
        self.defaults = defaults
        let folder = directory ?? FileManager.default.temporaryDirectory.appendingPathComponent("songless-sample-lyrics", isDirectory: true)
        if directory == nil { try? FileManager.default.removeItem(at: folder) }
        library = LyricsLibrary(directory: folder)
        keeps = defaults.object(forKey: Self.keepsKey) as? Bool ?? true
        translates = defaults.bool(forKey: Self.translatesKey)
        language = Self.language(defaults.string(forKey: Self.languageKey))
        guard directory != nil else { return }
        Task.detached(priority: .background) {
            var folder = folder
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            var values = URLResourceValues()
            values.isExcludedFromBackup = true
            try? folder.setResourceValues(values)
        }
    }

    private static func language(_ stored: String?) -> String {
        stored.flatMap { LyricsTranslation.languages.contains($0) ? $0 : nil } ?? ""
    }

    /// After a backup was restored.
    func reload() {
        let keeps = defaults.object(forKey: Self.keepsKey) as? Bool ?? true
        if self.keeps != keeps { self.keeps = keeps }
        let translates = defaults.bool(forKey: Self.translatesKey)
        if self.translates != translates { self.translates = translates }
        let language = Self.language(defaults.string(forKey: Self.languageKey))
        if self.language != language { self.language = language }
    }

    /// The language translations are in.
    var target: String { language.isEmpty ? AppLanguage.code : language }

    func forgetIndex() { Task { await library.forgetIndex() } }

    /// A Private Session ended.
    func dropUnsaved() {
        if !unsaved.isEmpty { unsaved = [:] }
        translator.forget()
    }
}

extension AppModel {
    /// The listener's own timing and version of a song's lyrics.
    func lyricsRecord(_ track: Track) -> LyricsRecord? {
        if privateSession.isOn, let unsaved = lyricsTools.unsaved[track.id] { return unsaved }
        return sharedRecords[.lyrics][track.id]
    }

    func lyricsOffset(_ track: Track) -> Int { LyricsOffset.clamped(lyricsRecord(track)?.offsetMs ?? 0) }

    /// Changes one thing of it; both gone, the song has no record. In a Private Session it holds until that ends.
    /// Returns whether it was taken (the list can be full: then it says so).
    @discardableResult
    func setLyricsRecord(_ track: Track, _ change: (inout LyricsRecord) -> Void) -> Bool {
        var record = lyricsRecord(track) ?? LyricsRecord()
        change(&record)
        record = LyricsRecord(offsetMs: record.offsetMs, choice: record.choice)
        if privateSession.isOn {
            lyricsTools.unsaved[track.id] = record
            return true
        }
        let records = sharedRecords[.lyrics]
        if record.isEmpty {
            records.remove(track.id)
            return true
        }
        if records.set(record, for: track.id).isDone { return true }
        show(Toast(text: String(localized: "This couldn't be saved: there are too many songs with their own lyrics settings.", bundle: .app),
                   symbol: "exclamationmark.triangle.fill"), seconds: 4)
        return false
    }

    /// The lyrics that belong to the song, by the version the listener chose.
    func lyricsID(_ track: Track) -> String { track.id + "|" + (lyricsRecord(track)?.choice ?? "") }

    /// Changes whenever other lyrics belong to the song: what views load by. For one of the listener's files (and what stands
    /// in for it) also when its match changed, or a Private Session ended.
    func lyricsLoadID(_ track: Track) -> String { isOwn(track) ? lyricsID(track) + "|\(lyricsRevision)" : lyricsID(track) }

    /// What the lyrics Songless finds are remembered under. What stands in for one of the listener's files has its own: after
    /// Remove Match it shows other words than the service's song.
    func lyricsKey(_ track: Track) -> String {
        track.provider != .local && OwnShare.isOwnOrFor(track) ? track.id + "|" + track.chosenID : track.id
    }

    /// The lyrics to show, at the times the listener set, when they are known already. `.some(nil)`: the song has none.
    func cachedLyrics(_ track: Track) -> Lyrics?? {
        let record = lyricsRecord(track)
        let found: Lyrics??
        switch LyricsChoice(record?.choice) {
        case .off: return .some(nil)
        case .lrclib: found = peekLyrics(lyricsID(track))
        case nil: found = peekLyrics(lyricsKey(track))
        }
        guard let found else { return nil }
        return .some(found?.moved(ms: LyricsOffset.clamped(record?.offsetMs ?? 0)))
    }

    /// Whether `lyrics(for:)` has nothing to ask any more. What only stands in for an answer (no connection) is shown, but
    /// asked for again.
    func knowsLyrics(_ track: Track) -> Bool {
        switch LyricsChoice(lyricsRecord(track)?.choice) {
        case .off: true
        case .lrclib: settledLyrics(lyricsID(track)) != nil
        case nil: settledLyrics(lyricsKey(track)) != nil
        }
    }

    /// The lyrics to show, at the times the listener set.
    func lyrics(for track: Track) async throws -> Lyrics? {
        let record = lyricsRecord(track)
        let found: LyricsLookup.Answer
        switch LyricsChoice(record?.choice) {
        case .off: return nil
        case .lrclib(let id): found = try await chosenLyrics(id, for: track)
        case nil: found = try await foundLyrics(for: track)
        }
        return found.lyrics?.moved(ms: lyricsOffset(track))
    }

    /// The version chosen by hand: kept here, else from LRCLIB. Gone there, what Songless finds shows again; while LRCLIB
    /// can't be reached too, and for one of the listener's files during a Private Session.
    private func chosenLyrics(_ id: Int, for track: Track) async throws -> LyricsLookup.Answer {
        let choice = LyricsChoice.lrclib(id).text, key = track.id + "|" + choice
        if let hit = settledLyrics(key) { return .init(hit) }
        let answer: LyricsLookup.Answer
        do {
            answer = try await LyricsLookup.chosen(track.id, choice: choice, in: lyricsTools.library, renews: !player.isPrivate) {
                try await OwnLookup.$mayAsk.withValue(mayAskForLyrics(track, isChosen: true)) { () async throws -> Lyrics? in
                    if let there = await SongPacks.askLyrics(packs, track.id, choice: choice) {
                        keepLyrics(there.lyrics, of: track, choice: choice, at: there.at)
                        return there.lyrics
                    }
                    let client = LyricsVersions.client(sample: options.mock || options.demo)
                    guard let record = try await client.get(id: id), let lyrics = LRCLibClient.lyrics(from: record) else { return nil }
                    keepLyrics(lyrics, of: track, choice: choice)
                    return lyrics
                }
            } found: {
                try await foundLyrics(for: track)
            }
        } catch is OwnLookup.Ended {
            answer = .init(nil, isStandIn: true)
        }
        rememberLyrics(answer, for: key)
        return answer
    }

    /// Lyrics that were just loaded stay on this iPhone, unless the listener doesn't want that or listens privately.
    /// `at`: when they were found, if another device did.
    func keepLyrics(_ lyrics: Lyrics?, of track: Track, choice: String? = nil, at: Date? = nil) {
        guard let lyrics, lyricsTools.keeps, !player.isPrivate, !(isPrivateNow && OwnShare.isOwnOrFor(track)) else { return }
        let library = lyricsTools.library
        Task { await library.keep(track, lyrics: lyrics, choice: choice, at: at) }
    }

    /// Takes a version: `record` nil is what Songless finds. Another version has its own times, so the old move goes.
    func chooseLyrics(_ choice: LyricsChoice?, record: LRCLibClient.Record? = nil, for track: Track) {
        if let choice, case .lrclib = choice, let record, let lyrics = LRCLibClient.lyrics(from: record) {
            rememberLyrics(.init(lyrics), for: track.id + "|" + choice.text)
            guard setLyricsRecord(track, { $0 = LyricsRecord(choice: choice.text) }) else { return }
            keepLyrics(lyrics, of: track, choice: choice.text)
        } else {
            setLyricsRecord(track) { $0 = LyricsRecord(choice: choice?.text) }
        }
        // What was said about translating the old ones doesn't count any more.
        lyricsTools.translator.retry(translationKey(track))
    }

    /// Songs whose lyrics were looked up and the service has none, or whose listener wants none. A failed lookup (no
    /// network) doesn't count, nor one that nobody was to be asked for.
    func hasNoLyrics(_ track: Track) -> Bool {
        switch LyricsChoice(lyricsRecord(track)?.choice) {
        case .off: true
        case .lrclib: false
        case nil: tracksWithoutLyrics.contains(lyricsKey(track))
        }
    }

    /// "Sung now": the line starts where the song is.
    func syncLyrics(_ track: Track, line shown: TimeInterval, now: TimeInterval) {
        let offset = LyricsOffset.synced(shown: shown, offset: lyricsOffset(track), now: now)
        setLyricsRecord(track) { $0.offsetMs = offset }
    }
}

/// "+0.3 s" with the app's decimal separator.
@MainActor
func lyricsOffsetLabel(_ ms: Int) -> String {
    String(localized: "\(LyricsOffset.text(ms, decimalSeparator: AppLanguage.locale.decimalSeparator ?? ".")) s", bundle: .app)
}

// MARK: - The menu over the lyrics

/// Over the lyrics: move them, choose another version, translate them.
struct LyricsMenuButton: View {
    let track: Track
    /// Nil where there are none: only another version can be chosen.
    var lyrics: Lyrics?
    @Environment(AppModel.self) private var model
    @State private var choosing = false

    var body: some View {
        let tools = model.lyricsTools
        let offset = model.lyricsOffset(track)
        Menu {
            if let lyrics, lyrics.isSynced {
                Button {
                    withAnimation(.smooth(duration: 0.3)) { tools.timing = track.id }
                } label: {
                    Label("Lyrics Timing", systemImage: "timer")
                    if offset != 0 { Text(verbatim: lyricsOffsetLabel(offset)) }
                }
            }
            Button("Choose Lyrics…", systemImage: "text.magnifyingglass") { choosing = true }
            if lyrics != nil {
                Divider()
                Toggle("Translate Lyrics", systemImage: "translate", isOn: Binding(get: { tools.translates }, set: { tools.translates = $0 }))
                if tools.translates { LyricsLanguagePicker() }
            }
        } label: {
            Image(systemName: "ellipsis.circle")
                .font(.system(size: 26, weight: .semibold))
                .symbolRenderingMode(.hierarchical)
                .frame(width: 44, height: 44)
                .contentShape(.rect)
        }
        .accessibilityLabel("Lyrics Options")
        .sheet(isPresented: $choosing) { LyricsVersionsSheet(track: track).sheetToasts() }
    }
}

/// Translate into: the app's language, or one of those Apple translates.
struct LyricsLanguagePicker: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let tools = model.lyricsTools
        Picker("Translate into", selection: Binding(get: { tools.language }, set: { tools.language = $0 })) {
            Text("App Language").tag("")
            ForEach(LyricsTranslator.choices, id: \.self) { code in
                Text(verbatim: LyricsTranslator.name(code)).tag(code)
            }
        }
        .pickerStyle(.menu)
    }
}

// MARK: - Timing

/// Moves the lyrics of the playing song in steps of 0.1 and 0.5 s. While it shows, a tap on a line means "sung now".
struct LyricsTimingBar: View {
    let track: Track
    @Environment(AppModel.self) private var model
    @State private var steps = 0

    var body: some View {
        let offset = model.lyricsOffset(track)
        VStack(spacing: 8) {
            HStack(alignment: .firstTextBaseline) {
                Text("Tap the line you hear right now.")
                    .font(.footnote)
                    .foregroundStyle(.white.opacity(0.75))
                    .frame(maxWidth: .infinity, alignment: .leading)
                Button("Done") { withAnimation(.smooth(duration: 0.3)) { model.lyricsTools.timing = nil } }
                    .font(.subheadline.weight(.bold))
                    .frame(minWidth: 44, minHeight: 32)
                    .contentShape(.rect)
            }
            HStack(spacing: 6) {
                step(-LyricsOffset.large)
                step(-LyricsOffset.small)
                Button { set(0) } label: {
                    VStack(spacing: 0) {
                        Text(verbatim: lyricsOffsetLabel(offset))
                            .font(.headline.monospacedDigit())
                            .contentTransition(.numericText())
                        (offset == 0 ? Text("Original") : offset > 0 ? Text("Later") : Text("Earlier"))
                            .font(.caption2).foregroundStyle(.white.opacity(0.7))
                    }
                    .frame(maxWidth: .infinity, minHeight: 44)
                    .contentShape(.rect)
                }
                .disabled(offset == 0)
                .accessibilityLabel("Lyrics Timing")
                .accessibilityValue(lyricsOffsetLabel(offset))
                .accessibilityHint(offset == 0 ? Text(verbatim: "") : Text("Back to the original times"))
                .accessibilityAdjustableAction { direction in
                    set(LyricsOffset.moved(offset, by: direction == .increment ? LyricsOffset.small : -LyricsOffset.small))
                }
                step(LyricsOffset.small)
                step(LyricsOffset.large)
            }
        }
        .foregroundStyle(.white)
        .buttonStyle(PressScale())
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .background(.black.opacity(0.45), in: .rect(cornerRadius: 18, style: .continuous))
        .sensoryFeedback(.selection, trigger: steps)
        .accessibilityElement(children: .contain)
    }

    private func set(_ ms: Int) {
        steps += 1
        withAnimation(.snappy(duration: 0.2)) { _ = model.setLyricsRecord(track) { $0.offsetMs = ms } }
    }

    private func step(_ ms: Int) -> some View {
        let label = lyricsOffsetLabel(ms)
        return Button { set(LyricsOffset.moved(model.lyricsOffset(track), by: ms)) } label: {
            Text(verbatim: label.replacingOccurrences(of: " ", with: "\u{00a0}"))
                .font(.subheadline.weight(.semibold).monospacedDigit())
                .lineLimit(1)
                .minimumScaleFactor(0.7)
                .frame(maxWidth: 62, minHeight: 44)
                .background(.white.opacity(0.14), in: .rect(cornerRadius: 12, style: .continuous))
        }
        .accessibilityLabel(ms > 0 ? String(localized: "Lyrics \(label) later", bundle: .app) : String(localized: "Lyrics \(label) earlier", bundle: .app))
    }
}
