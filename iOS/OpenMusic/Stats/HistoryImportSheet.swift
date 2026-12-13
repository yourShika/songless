import OpenMusicCore
import SwiftUI
import UniformTypeIdentifiers

/// Stats › Import Listening History: the plays Spotify and YouTube Music counted before Songless did. Files first, then
/// what is in them, and only then they count; every import can be taken out again here.
struct HistoryImportSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var choosesFiles = false
    @State private var reading: Task<Void, Never>?
    @State private var progress = 0.0
    @State private var preview: HistoryPreview?
    @State private var problem: String?
    /// How many plays each import adds, by its id.
    @State private var added: [UUID: Int] = [:]
    @State private var removing: ImportedHistory?

    private static let types: [UTType] = [.zip, .json, .html, .folder]

    var body: some View {
        NavigationStack {
            List {
                Section {
                    Button { choosesFiles = true } label: {
                        Label("Choose Files…", systemImage: "doc.badge.plus")
                    }
                    .disabled(reading != nil)
                    .fileImporter(isPresented: $choosesFiles, allowedContentTypes: Self.types, allowsMultipleSelection: true) { result in
                        if case .success(let urls) = result, !urls.isEmpty { read(urls) }
                    }
                    if reading != nil {
                        HStack(spacing: 12) {
                            ProgressView(value: progress).accessibilityLabel("Reading the files…")
                            Button("Cancel") { stop() }.font(.subheadline)
                        }
                    }
                    if let problem {
                        Label { Text(verbatim: problem) } icon: { Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange) }
                    }
                } footer: {
                    Text("The .zip as you got it, or the .json and .html files in it. They are read on this iPhone.")
                }
                if !model.playImports.all.isEmpty { imports }
                howTo
            }
            .navigationTitle("Import Listening History")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
            .navigationDestination(item: $preview) { preview in
                HistoryPreviewPage(preview: preview) { self.preview = nil }
            }
            .confirmationDialog("Remove this import?", isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }),
                                titleVisibility: .visible, presenting: removing) { history in
                Button("Remove", role: .destructive) { withAnimation { model.playImports.remove(history.id) } }
            } message: { _ in
                Text("Its plays leave Stats and Recap. What Songless counted itself stays.")
            }
        }
        .tint(Color.songless)
        .task(id: model.playImports.version) { added = await model.playImports.counted(with: model.playLog).added }
        .onDisappear { stop() }
    }

    private var imports: some View {
        Section {
            ForEach(model.playImports.all) { history in
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: 3) {
                        Text(verbatim: history.services.map(\.displayName).joined(separator: ", ")).font(.body.weight(.semibold))
                        Text(verbatim: HistoryPreview.span(history, model.locale)).font(.subheadline).foregroundStyle(.secondaryText)
                        Text("\(added[history.id] ?? history.plays.count) plays").font(.subheadline).foregroundStyle(.secondaryText)
                        Text(verbatim: history.name).font(.footnote).foregroundStyle(.secondaryText).lineLimit(1).truncationMode(.middle)
                    }
                    .accessibilityElement(children: .combine)
                    Spacer(minLength: 4)
                    Button { removing = history } label: {
                        Image(systemName: "trash").frame(width: 44, height: 44).contentShape(.rect)
                    }
                    .buttonStyle(.borderless)
                    .tint(.red)
                    .accessibilityLabel("Remove Import")
                }
                .swipeActions { Button("Remove", systemImage: "trash", role: .destructive) { removing = history } }
            }
        } header: {
            Text("Imported")
        } footer: {
            Text("Imported plays stay on this iPhone and in its backup; they aren't sent to your Songless Hub. To count them on another device too, import the same files there.")
        }
    }

    private var howTo: some View {
        Section {
            VStack(alignment: .leading, spacing: 6) {
                Text(verbatim: ProviderID.spotify.displayName).font(.body.weight(.semibold))
                Text("On Spotify's privacy page, ask for your extended streaming history: every play since your first day, usually within a few weeks. The account data comes in a few days and holds the last year.")
                    .font(.subheadline).foregroundStyle(.secondaryText)
                link("Open Spotify's Privacy Page", "https://www.spotify.com/account/privacy/")
            }
            VStack(alignment: .leading, spacing: 6) {
                Text(verbatim: ProviderID.youtubeMusic.displayName).font(.body.weight(.semibold))
                Text("In Google Takeout, pick only YouTube and YouTube Music, in it only the history, and JSON as its format. Google doesn't say how long a song played: Songless counts up to 3 minutes, and leaves out what you skipped within 30 seconds.")
                    .font(.subheadline).foregroundStyle(.secondaryText)
                link("Open Google Takeout", "https://takeout.google.com/")
            }
        } header: {
            Text("How to Get Your Data")
        }
    }

    @ViewBuilder private func link(_ title: LocalizedStringKey, _ address: String) -> some View {
        if let url = URL(string: address) {
            Link(destination: url) { Text(title).frame(minHeight: 44, alignment: .leading).contentShape(.rect) }
        }
    }

    // MARK: Reading

    private func read(_ urls: [URL]) {
        problem = nil
        progress = 0
        reading = Task {
            let (steps, step) = AsyncStream.makeStream(of: Double.self, bufferingPolicy: .bufferingNewest(1))
            let bar = Task { for await value in steps { progress = value } }
            let result = await HistoryFiles.read(urls, privateTimes: model.privateSession.times) { step.yield($0) }
            step.finish()
            bar.cancel()
            guard !Task.isCancelled else { return }
            if let history = result.history {
                let new = await model.playImports.newPlays(history, with: model.playLog)
                guard !Task.isCancelled else { return }
                preview = HistoryPreview(history: history, counts: result.counts, new: new, failed: result.failed, unread: result.unread, short: result.short)
            } else if result.counts.files > 0 {
                problem = String(localized: "There are no plays in it that Songless can count.", bundle: .app)
            } else if let name = result.unread.first {
                problem = String(localized: "Couldn't read \(name).", bundle: .app)
            } else {
                problem = String(localized: "That isn't a listening history from Spotify or YouTube Music.", bundle: .app)
            }
            reading = nil
        }
    }

    private func stop() {
        reading?.cancel()
        reading = nil
    }
}

/// What was read from the files, before it counts.
nonisolated struct HistoryPreview: Identifiable, Hashable {
    let history: ImportedHistory
    let counts: ListeningImport
    /// Plays that aren't in the statistics yet.
    let new: Int
    let failed: [String]
    /// Damaged files in a .zip.
    let unread: [String]
    /// Under 30 seconds, worked out once: it goes through everything that was read.
    let short: Int

    var id: UUID { history.id }

    static func == (a: HistoryPreview, b: HistoryPreview) -> Bool { a.id == b.id }
    func hash(into hasher: inout Hasher) { hasher.combine(id) }

    /// "Mar 4, 2015 – Dec 1, 2025"
    static func span(_ history: ImportedHistory, _ locale: Locale) -> String {
        guard let first = history.first, let last = history.last else { return "" }
        let style = Date.FormatStyle(date: .abbreviated, time: .omitted, locale: locale)
        let a = first.formatted(style), b = last.formatted(style)
        return a == b ? a : "\(a) – \(b)"
    }
}

/// The numbers of an import, with the button that counts them.
struct HistoryPreviewPage: View {
    let preview: HistoryPreview
    let done: () -> Void
    @Environment(AppModel.self) private var model

    var body: some View {
        let history = preview.history
        List {
            Section {
                VStack(alignment: .leading, spacing: 4) {
                    Text(verbatim: history.services.map(\.displayName).joined(separator: ", ")).font(.title3.bold())
                    Text(verbatim: HistoryPreview.span(history, model.locale)).font(.subheadline).foregroundStyle(.secondaryText)
                }
                .accessibilityElement(children: .combine)
                row("Plays", history.plays.count)
                row("Songs", history.songs.count)
                row("Artists", history.artists)
                row("Hours", history.minutes / 60)
            }
            Section {
                row("New in Your Stats", preview.new)
                if preview.new < history.plays.count { row("Counted Already", history.plays.count - preview.new) }
            } footer: {
                Text("A play Songless counted itself, or one from another import, counts once.")
            }
            if leftOut > 0 {
                Section("Left Out") {
                    if preview.short > 0 { row("Under 30 Seconds", preview.short) }
                    if preview.counts.notSongs > 0 { row("Podcasts and Videos", preview.counts.notSongs) }
                    if preview.counts.hidden > 0 { row("From Private Sessions", preview.counts.hidden) }
                    if preview.counts.unreadable > 0 { row("Not Readable", preview.counts.unreadable) }
                }
            }
            if !preview.unread.isEmpty { Section("Not Readable") { names(preview.unread) } }
            if !preview.failed.isEmpty { Section("Files without a Listening History") { names(preview.failed) } }
        }
        .safeAreaInset(edge: .bottom) {
            Button(action: add) {
                Text(preview.new > 0 ? LocalizedStringKey("Add to Stats") : LocalizedStringKey("Nothing New to Add"))
                    .font(.headline).onAccentLabel().frame(maxWidth: .infinity, minHeight: 30)
            }
            .buttonStyle(.glassProminent)
            .disabled(preview.new == 0)
            .padding(.horizontal, 20)
            .padding(.vertical, 8)
        }
        .navigationTitle("Check First")
        .navigationBarTitleDisplayMode(.inline)
    }

    private var leftOut: Int { preview.short + preview.counts.notSongs + preview.counts.hidden + preview.counts.unreadable }

    private func names(_ files: [String]) -> some View {
        ForEach(Array(files.prefix(20).enumerated()), id: \.offset) { _, name in
            Text(verbatim: name).font(.subheadline).lineLimit(1).truncationMode(.middle)
        }
    }

    private func row(_ title: LocalizedStringKey, _ value: Int) -> some View {
        LabeledContent(title) { Text(value.formatted(.number.locale(model.locale))).monospacedDigit() }
    }

    private func add() {
        let history = preview.history, new = preview.new
        Task {
            await model.playImports.add(history)
            diag("import", "\(new) of \(history.plays.count) plays imported")
            model.show(AppModel.Toast(text: String(localized: "\(new) plays added to Stats", bundle: .app), symbol: "chart.bar.fill"))
        }
        done()
    }
}

/// The plays of Stats with the imports, worked out off the main thread.
nonisolated struct CountedPlays: Sendable {
    /// What the plays were joined from.
    struct Source: Hashable, Sendable {
        var imports: Int
        var plays: Int
        var last: Date?
    }

    let source: Source
    let start: Date
    let end: Date
    let plays: [PlayRecord]
    let stats: ListeningStats
    let recaps: RecapRows.Recaps

    @concurrent static func stats(_ plays: [PlayRecord], from start: Date, to end: Date) async -> (ListeningStats, RecapRows.Recaps) {
        (ListeningStats(plays, from: start, to: end), RecapRows.Recaps(plays))
    }
}

/// A song in Top Songs that an import only names: there is nothing to play, but it can be looked for.
struct ImportedSongRow: View {
    let rank: Int
    let song: ListeningStats.SongCount
    @Environment(AppModel.self) private var model

    var body: some View {
        Button {
            model.submitSearch([song.track.artistLine, song.track.title].joined(separator: " "))
            model.tab = .search
        } label: {
            HStack(spacing: 12) {
                Text("\(rank)").font(.headline.monospacedDigit()).foregroundStyle(.secondary).frame(width: 22)
                Image(systemName: "magnifyingglass")
                    .foregroundStyle(.secondaryText)
                    .frame(width: 44, height: 44)
                    .background(.quaternary, in: .rect(cornerRadius: 6))
                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: song.track.displayTitle).font(.body).lineLimit(1)
                    Text("\(song.plays) plays · \(song.track.artistLine)").font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                }
                Spacer(minLength: 4)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityHint("Searches for the song")
    }
}

extension AppModel {
    /// Stats' Save as Playlist: songs an import only names are looked up first, like a list's (`ConvertSheet`).
    func saveTopSongsLookingUp(_ stats: ListeningStats, title: String) {
        let tracks = stats.topSongs.map(\.track)
        // Without a service to search on there are only the songs that have one.
        guard tracks.contains(where: \.isImportedName), let service = browseProviders(.search).first?.id else { return saveTopSongs(stats, title: title) }
        convertRequest = ConvertRequest(source: .list(SongList(name: title, entries: [], tracks: tracks)), target: service)
    }
}
