import OpenMusicCore
import SoundCloudKit
import SwiftUI

// MARK: Sheet

/// Convert Playlist: pick a target, watch the songs being matched, check the unsure ones, create.
struct ConvertSheet: View {
    let request: ConvertRequest
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var session: ConvertSession?
    @State private var preview: PreviewPlayer?
    @State private var path: [ConvertEditorRoute] = []
    @State private var asksToLeave = false

    private var isList: Bool { if case .list = request.source { true } else { false } }

    var body: some View {
        NavigationStack(path: $path) {
            Group {
                if let session, let preview {
                    content(session, preview)
                        .navigationDestination(for: ConvertEditorRoute.self) { route in
                            ConvertSearchPage(session: session, preview: preview, route: route) { path.removeLast() }
                        }
                } else {
                    Color.clear
                }
            }
            .navigationTitle(isList ? LocalizedStringKey("Import Playlist") : LocalizedStringKey("Convert Playlist"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel", role: .cancel) {
                        if session?.phase == .filling {
                            session?.stopFilling()
                        } else if session?.phase == .review, session?.pending != nil {
                            session?.backToStopped()
                        } else if session?.phase == .review, session?.hasChanges == true {
                            asksToLeave = true
                        } else {
                            dismiss()
                        }
                    }
                    .confirmationDialog("Discard this conversion?", isPresented: $asksToLeave, titleVisibility: .visible) {
                        Button("Discard", role: .destructive) { dismiss() }
                        Button("Keep Checking", role: .cancel) {}
                    } message: {
                        Text("Nothing is created yet. Your choices are kept for the next time.")
                    }
                }
            }
        }
        .tint(Color.songless)
        .modifier(PartialListAlert(active: true))
        .interactiveDismissDisabled(staysOpen)
        .onAppear {
            if session == nil {
                session = ConvertSession(source: request.source, model: model)
                if let target = request.target { session?.start(target) }
                preview = PreviewPlayer(model: model)
            }
        }
        .onDisappear {
            session?.cancel()
            preview?.close()
        }
        .onChange(of: session?.created) { _, route in
            guard let route else { return }
            preview?.close()
            dismiss()
            model.open(route)
        }
    }

    /// A swipe down doesn't close it while the playlist is made, or once songs were picked by hand.
    private var staysOpen: Bool {
        guard let session else { return false }
        return switch session.phase {
        case .creating, .filling, .deleting: true
        case .review: session.hasChanges || session.pending != nil
        default: false
        }
    }

    @ViewBuilder
    private func content(_ session: ConvertSession, _ preview: PreviewPlayer) -> some View {
        switch session.phase {
        case .choosing:
            ConvertTargetList(session: session)
        case .loading, .matching:
            ConvertProgress(session: session)
        case .review, .creating:
            ConvertReview(session: session, preview: preview, path: $path)
        case .filling:
            ConvertFilling(session: session)
        case .stopped(let reason):
            ConvertStopped(session: session, reason: reason)
        case .deleting:
            VStack(spacing: 18) {
                ProgressView()
                Text("Deleting the playlist…").foregroundStyle(.secondaryText)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        case .failed(let message):
            TileUnavailableView(title: "Can't Convert", symbol: "exclamationmark.triangle.fill", color: .orange, message: Text(message))
        }
    }
}

/// A row's own page: search the target or another service, preview, pick, or skip.
struct ConvertEditorRoute: Hashable {
    let row: Int
    /// Opens on another service than the target ("Pick from Another Service").
    var otherService = false
}

// MARK: Target

private struct ConvertTargetList: View {
    let session: ConvertSession
    @Environment(AppModel.self) private var model

    var body: some View {
        Form {
            Section {
                VStack(alignment: .leading, spacing: 4) {
                    Text(ConvertSession.title(of: session.source, model: model)).font(.headline)
                    Text(sourceLine).font(.subheadline).foregroundStyle(.secondaryText)
                }
                .padding(.vertical, 2)
            }
            let unfinished = session.unfinished
            if !unfinished.isEmpty {
                Section {
                    ForEach(unfinished, id: \.playlist.id) { job in
                        Button { session.showUnfinished(job) } label: {
                            HStack(spacing: 12) {
                                ServiceMark(id: job.target, size: 34)
                                VStack(alignment: .leading, spacing: 2) {
                                    Text("Continue on \(job.target.displayName)").foregroundStyle(.primary)
                                    Text("“\(job.playlist.title)”: \(job.done) of \(job.tracks.count) songs added")
                                        .font(.footnote).foregroundStyle(.secondaryText)
                                }
                            }
                        }
                    }
                } header: {
                    Text("Not Finished")
                } footer: {
                    Text("This conversion broke off. The missing songs go into the same playlist.")
                }
            }
            Section {
                ForEach(ProviderID.allCases, id: \.self) { (id: ProviderID) in
                    let reason = session.unavailableReason(id)
                    Button { session.start(id) } label: {
                        HStack(spacing: 12) {
                            ColorTile(symbol: id.markSymbol, color: id.brandColor, size: 34)
                                .saturation(reason == nil ? 1 : 0)
                            VStack(alignment: .leading, spacing: 2) {
                                Text(id.displayName).foregroundStyle(reason == nil ? Color.primary : Color.secondaryText)
                                if let reason { Text(reason).font(.footnote).foregroundStyle(.secondaryText) }
                            }
                        }
                    }
                    .disabled(reason != nil)
                }
                Button { session.start(nil) } label: {
                    HStack(spacing: 12) {
                        ColorTile(symbol: "music.note.list", color: .songless, size: 34)
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Songless Playlist").foregroundStyle(.primary)
                            Text("Keeps every song on its own service.").font(.footnote).foregroundStyle(.secondaryText)
                        }
                    }
                }
            } header: {
                Text("Convert To")
            } footer: {
                Text("Each song is looked up on the service by its name, artist and length. You check the songs Songless isn't sure about before anything is created.")
            }
            Section {
                Toggle(isOn: Bindable(session).namesOrigin) {
                    Text(originToggleTitle)
                }
            }
        }
    }

    private var sourceLine: String {
        if let provider = session.sourceProvider { return String(localized: "On \(provider.displayName)", bundle: .app) }
        return String(localized: "Songless Playlist", bundle: .app)
    }

    private var originToggleTitle: String {
        let origin = session.sourceProvider?.displayName ?? "Songless"
        return String(localized: "Add “(from \(origin))” to the Name", bundle: .app)
    }
}

// MARK: Progress

private struct ConvertProgress: View {
    let session: ConvertSession

    var body: some View {
        VStack(spacing: 18) {
            Spacer()
            if session.phase == .loading {
                ProgressView()
                Text("Loading the songs…").foregroundStyle(.secondaryText)
            } else {
                let total = max(1, session.rows.count)
                ProgressView(value: Double(session.matched), total: Double(total))
                    .tint(Color.songless)
                    .padding(.horizontal, 40)
                Text("Matching songs on \(session.target?.displayName ?? "")…").font(.headline)
                Text("\(session.matched) of \(session.rows.count)").monospacedDigit().foregroundStyle(.secondaryText)
                HStack(spacing: 18) {
                    ConvertCount(symbol: "checkmark.circle.fill", color: .green, count: session.group(.confident).filter { $0.choice != nil || $0.skipped }.count)
                    ConvertCount(symbol: "questionmark.circle.fill", color: .orange, count: session.group(.unsure).count)
                }
            }
            Spacer()
        }
        .frame(maxWidth: .infinity)
    }
}

/// The playlist exists and gets its songs.
private struct ConvertFilling: View {
    let session: ConvertSession

    var body: some View {
        let done = session.pending?.done ?? 0, total = max(1, session.pending?.tracks.count ?? 1)
        VStack(spacing: 18) {
            Spacer()
            ProgressView(value: Double(done), total: Double(total))
                .tint(Color.songless)
                .padding(.horizontal, 40)
            Text("Adding songs on \(session.target?.displayName ?? "")…").font(.headline)
            Text("\(done) of \(total)").monospacedDigit().foregroundStyle(.secondaryText)
            Spacer()
        }
        .frame(maxWidth: .infinity)
    }
}

/// It broke off with some songs in: go on, delete the playlist, or leave it as it is.
private struct ConvertStopped: View {
    let session: ConvertSession
    let reason: String
    @State private var asksToDelete = false

    var body: some View {
        if let job = session.pending {
            TileUnavailableView(title: "Not Finished", symbol: "pause.fill", color: .orange, message: message(job)) {
                VStack(spacing: 14) {
                    Button { session.resume(job) } label: {
                        Text("Keep Going").onAccentLabel().frame(maxWidth: 260, minHeight: 30)
                    }
                    .buttonStyle(.glassProminent)
                    .tint(Color.songless)
                    if session.canCheckAgain {
                        Button { session.checkAgain() } label: {
                            Text("Check Songs Again").frame(maxWidth: 260, minHeight: 30)
                        }
                        .buttonStyle(.glass)
                    }
                    Button { session.keepPending() } label: {
                        Text("Leave It as It Is").frame(maxWidth: 260, minHeight: 30)
                    }
                    .buttonStyle(.glass)
                    if !session.canCheckAgain {
                        Button { session.startAnew() } label: {
                            Text("Leave It and Make a New Playlist").frame(maxWidth: 260, minHeight: 30)
                        }
                        .buttonStyle(.glass)
                    }
                    Button("Delete Playlist", role: .destructive) { asksToDelete = true }
                        .frame(minHeight: 44)
                        .confirmationDialog("Delete “\(job.playlist.title)” from \(job.target.displayName)?", isPresented: $asksToDelete,
                                            titleVisibility: .visible) {
                            Button("Delete Playlist", role: .destructive) { session.deletePending() }
                            Button("Cancel", role: .cancel) {}
                        } message: {
                            Text("This can't be undone.")
                        }
                }
            }
        }
    }

    private func message(_ job: PendingConversion) -> Text {
        let state = String(localized: "\(job.done) of \(job.tracks.count) songs added to “\(job.playlist.title)” on \(job.target.displayName).", bundle: .app)
        return Text(verbatim: reason.isEmpty ? state : state + "\n\n" + reason)
    }
}

private struct ConvertCount: View {
    let symbol: String
    let color: Color
    let count: Int

    var body: some View {
        Label { Text("\(count)").monospacedDigit() } icon: { Image(systemName: symbol).foregroundStyle(color) }
            .font(.subheadline.weight(.semibold))
    }
}

// MARK: Review

private struct ConvertReview: View {
    let session: ConvertSession
    let preview: PreviewPlayer
    @Binding var path: [ConvertEditorRoute]
    @State private var showsMatched = false

    var body: some View {
        @Bindable var session = session
        let confident = session.group(.confident)
        let unsure = session.group(.unsure)
        let missing = session.group(.notFound)
        let target = session.target ?? .youtubeMusic
        List {
            // The playlist of a conversion that broke off has its name already.
            if session.pending == nil { Section {
                TextField("Playlist Name", text: $session.name)
                if !session.isList {
                    Toggle(isOn: $session.namesOrigin) {
                        Text(verbatim: session.finalName).lineLimit(1).foregroundStyle(.secondaryText)
                    }
                }
            } header: {
                Text("Name")
            } }
            if !confident.isEmpty {
                Section {
                    DisclosureGroup(isExpanded: $showsMatched) {
                        ForEach(confident) { row in
                            MatchedRow(row: row, target: target, preview: preview) { path.append(ConvertEditorRoute(row: row.id)) }
                                .disabled(row.added)
                        }
                    } label: {
                        Label {
                            if confident.count == 1 { Text("1 song matched") } else { Text("\(confident.count) songs matched") }
                        } icon: {
                            Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
                        }
                    }
                } footer: {
                    if confident.contains(where: \.remembered) {
                        Text("Some choices come from an earlier conversion.")
                    }
                }
            }
            if !unsure.isEmpty {
                Section {
                    ForEach(unsure) { row in
                        UnsureRow(row: row, target: target, session: session, preview: preview) {
                            path.append(ConvertEditorRoute(row: row.id))
                        }
                        .disabled(row.added)
                    }
                } header: {
                    Label { Text("Check These (\(unsure.count))") } icon: { Image(systemName: "questionmark.circle.fill").foregroundStyle(.orange) }
                } footer: {
                    if target == .spotify {
                        Text("Spotify songs play only in the Spotify app, so their previews play the same song from YouTube Music.")
                    }
                }
            }
            if !missing.isEmpty {
                Section {
                    ForEach(missing) { row in
                        MissingRow(row: row, target: target, session: session, preview: preview) { other in
                            path.append(ConvertEditorRoute(row: row.id, otherService: other))
                        }
                        .disabled(row.added)
                    }
                } header: {
                    Label { Text("Not Found (\(missing.count))") } icon: { Image(systemName: "xmark.circle.fill").foregroundStyle(.red) }
                }
            }
            if session.pending == nil, session.isList ? !session.needsMix : session.foreignCount > 0 {
                Section {
                    Toggle("Make a Songless Playlist", isOn: $session.saveAsMix)
                } footer: {
                    if session.saveAsMix || session.foreignCount == 0 {
                        Text("A Songless Playlist can hold songs from every service; each plays through its own.")
                    } else {
                        if session.foreignCount == 1 {
                            Text("1 song you picked is from another service. A \(target.displayName) playlist can't hold it, so it's left out; a Songless Playlist can mix services.")
                        } else {
                            Text("\(session.foreignCount) songs you picked are from other services. A \(target.displayName) playlist can't hold them, so they're left out; a Songless Playlist can mix services.")
                        }
                    }
                }
            }
        }
        .safeAreaInset(edge: .bottom) { createBar(target) }
        .disabled(session.phase == .creating)
    }

    private func createBar(_ target: ProviderID) -> some View {
        let count = session.included.count
        return VStack(spacing: 6) {
            Button {
                preview.close()
                session.create()
            } label: {
                Group {
                    if session.phase == .creating {
                        ProgressView()
                    } else if session.pending != nil {
                        Text("Keep Going")
                    } else if session.saveAsMix {
                        Text("Create Songless Playlist")
                    } else {
                        Text("Create on \(target.displayName)")
                    }
                }
                .font(.headline)
                .onAccentLabel()
                .frame(maxWidth: .infinity, minHeight: 30)
            }
            .buttonStyle(.glassProminent)
            .disabled(count == 0)
            Group {
                if count == 1 { Text("1 song") } else { Text("\(count) songs") }
            }
            .font(.footnote)
            .foregroundStyle(.secondaryText)
        }
        .padding(.horizontal, 20)
        .padding(.top, 8)
        .padding(.bottom, 4)
    }
}

/// The original song, small: what the match stands in for.
private struct SourceLine: View {
    let track: Track

    var body: some View {
        HStack(spacing: 6) {
            if !track.isListed { ServiceTag(provider: track.provider) }
            Text(verbatim: [track.displayTitle, track.artistLine].filter { !$0.isEmpty }.joined(separator: " — "))
                .lineLimit(1)
            if let d = track.duration { Text(verbatim: clock(d)).monospacedDigit() }
        }
        .font(.footnote)
        .foregroundStyle(.secondaryText)
    }
}

private struct MatchedRow: View {
    let row: ConvertRow
    let target: ProviderID
    let preview: PreviewPlayer
    let edit: () -> Void

    var body: some View {
        Button(action: edit) {
            VStack(alignment: .leading, spacing: 6) {
                if let choice = row.choice, !row.skipped {
                    CandidateLine(track: choice, song: row.source, target: target, preview: preview)
                } else {
                    Text("Skipped").foregroundStyle(.secondaryText)
                }
                SourceLine(track: row.source)
            }
        }
        .buttonStyle(.plain)
    }
}

private struct UnsureRow: View {
    let row: ConvertRow
    let target: ProviderID
    let session: ConvertSession
    let preview: PreviewPlayer
    let more: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            SourceLine(track: row.source)
            ForEach(row.candidates.prefix(5)) { candidate in
                Button { session.choose(candidate.track, for: row.id) } label: {
                    HStack(spacing: 10) {
                        Image(systemName: row.choice?.id == candidate.id && !row.skipped ? "checkmark.circle.fill" : "circle")
                            .font(.title3)
                            .foregroundStyle(row.choice?.id == candidate.id && !row.skipped ? Color.songless : .secondary)
                        CandidateLine(track: candidate.track, song: row.source, target: target, preview: preview)
                    }
                    .contentShape(.rect)
                }
                .buttonStyle(.borderless)
                .foregroundStyle(.primary)
            }
            if let choice = row.choice, !row.candidates.contains(where: { $0.id == choice.id }), !row.skipped {
                HStack(spacing: 10) {
                    Image(systemName: "checkmark.circle.fill").font(.title3).foregroundStyle(Color.songless)
                    CandidateLine(track: choice, song: row.source, target: target, preview: preview)
                }
            }
            RowActions(row: row, session: session, search: more)
        }
        .padding(.vertical, 4)
    }
}

private struct MissingRow: View {
    let row: ConvertRow
    let target: ProviderID
    let session: ConvertSession
    let preview: PreviewPlayer
    let open: (_ otherService: Bool) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            SourceLine(track: row.source)
            if row.failed {
                Text("The search didn't go through. Try searching again.").font(.footnote).foregroundStyle(.orange)
            }
            if let choice = row.choice, !row.skipped {
                HStack(spacing: 10) {
                    Image(systemName: "checkmark.circle.fill").font(.title3).foregroundStyle(Color.songless)
                    CandidateLine(track: choice, song: row.source, target: target, preview: preview)
                }
            }
            HStack(spacing: 14) {
                Button { open(false) } label: { Label("Search \(target.displayName)", systemImage: "magnifyingglass") }
                Button { open(true) } label: { Label("Another Service", systemImage: "arrow.triangle.swap") }
                Spacer(minLength: 0)
                Button(row.skipped ? LocalizedStringKey("Skipped") : LocalizedStringKey("Skip")) { session.setSkipped(!row.skipped, for: row.id) }
                    .foregroundStyle(row.skipped ? Color.secondaryText : .red)
            }
            .font(.footnote.weight(.semibold))
            .buttonStyle(.borderless)
            .labelStyle(.titleAndIcon)
        }
        .padding(.vertical, 4)
    }
}

private struct RowActions: View {
    let row: ConvertRow
    let session: ConvertSession
    let search: () -> Void

    var body: some View {
        HStack(spacing: 14) {
            Button(action: search) { Label("Search…", systemImage: "magnifyingglass") }
            Spacer(minLength: 0)
            Button(row.skipped ? LocalizedStringKey("Skipped") : LocalizedStringKey("Skip")) { session.setSkipped(!row.skipped, for: row.id) }
                .foregroundStyle(row.skipped ? Color.secondaryText : .red)
        }
        .font(.footnote.weight(.semibold))
        .buttonStyle(.borderless)
    }
}

/// A candidate: cover, title, artist and length, what differs from the original, and a preview button.
private struct CandidateLine: View {
    let track: Track
    let song: Track
    let target: ProviderID
    let preview: PreviewPlayer

    var body: some View {
        let score = SongMatching.scoreByName(track, for: song)
        HStack(spacing: 10) {
            ArtworkView(artwork: track.artwork, points: 44)
                .frame(width: 44, height: 44)
                .clipShape(.rect(cornerRadius: 5))
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 4) {
                    Text(verbatim: track.displayTitle).lineLimit(1)
                    if track.isExplicit { ExplicitBadge() }
                }
                HStack(spacing: 4) {
                    if track.provider != target { ServiceTag(provider: track.provider) }
                    Text(verbatim: [track.artistLine, track.duration.map(clock)].compactMap { $0 }.filter { !$0.isEmpty }.joined(separator: " · "))
                        .lineLimit(1)
                }
                .font(.footnote)
                .foregroundStyle(.secondaryText)
                if let unavailable = SoundCloudUnavailable.known(for: track) {
                    // SoundCloud can't play it here: it plays (and previews) from YouTube Music.
                    HStack(spacing: 4) {
                        if unavailable.reason == .protected {
                            Label("Protected on SoundCloud", systemImage: "lock.fill")
                        } else {
                            Label("Not available on SoundCloud here", systemImage: "lock.fill")
                        }
                        if preview.fromYouTube.contains(track.id) {
                            Text(verbatim: "·")
                            Text("Preview from YouTube Music")
                        }
                    }
                    .font(.caption2)
                    .foregroundStyle(.secondaryText)
                    .lineLimit(1)
                }
                let hints = Self.hints(score)
                if !hints.isEmpty {
                    HStack(spacing: 4) {
                        ForEach(hints, id: \.self) { hint in
                            Text(verbatim: hint.text)
                                .font(.caption2.weight(.semibold))
                                .foregroundStyle(hint.warns ? .orange : .secondaryText)
                                .padding(.horizontal, 5)
                                .padding(.vertical, 1)
                                .background(.quaternary, in: .capsule)
                        }
                    }
                }
            }
            Spacer(minLength: 4)
            PreviewButton(track: track, preview: preview)
        }
    }

    /// "+0:12" when the length differs by 2 s or more, and the versions ("Live", "Remix"); warning ones where the
    /// original differs.
    struct Hint: Hashable {
        let text: String
        let warns: Bool
    }

    static func hints(_ score: SongMatching.Score) -> [Hint] {
        var out: [Hint] = []
        if let d = score.lengthDifference, abs(d) >= 2 {
            out.append(Hint(text: (d > 0 ? "+" : "−") + clock(abs(d)), warns: abs(d) > 10))
        }
        for version in score.candidateVersions.union(score.versionDifference).sorted(by: { $0.rawValue < $1.rawValue }) {
            let label = score.candidateVersions.contains(version) ? version.label : String(localized: "Not \(version.label)", bundle: .app)
            out.append(Hint(text: label, warns: score.versionDifference.contains(version)))
        }
        return out
    }
}

/// ▶︎ plays a 15-second snippet; again stops it. A ring shows the snippet running out.
private struct PreviewButton: View {
    let track: Track
    let preview: PreviewPlayer

    var body: some View {
        Button { preview.toggle(track) } label: {
            ZStack {
                if preview.loading == track.id {
                    ProgressView().controlSize(.small)
                } else if preview.playing == track.id {
                    Image(systemName: "stop.fill").font(.system(size: 12, weight: .bold))
                    if let start = preview.startedAt {
                        TimelineView(.animation(minimumInterval: 1.0 / 20)) { context in
                            let p = min(1, context.date.timeIntervalSince(start) / PreviewPlayer.length)
                            Circle().trim(from: 0, to: p).stroke(Color.songless, style: StrokeStyle(lineWidth: 2.5, lineCap: .round))
                                .rotationEffect(.degrees(-90))
                        }
                    }
                } else {
                    Image(systemName: preview.failed.contains(track.id) ? "exclamationmark" : "play.fill")
                        .font(.system(size: 13, weight: .bold))
                }
            }
            .frame(width: 34, height: 34)
            .background(.quaternary, in: .circle)
            .contentShape(.circle)
        }
        .buttonStyle(.borderless)
        .foregroundStyle(Color.songless)
        .accessibilityLabel(track.provider == .spotify || SoundCloudUnavailable.known(for: track) != nil
                            ? Text("Preview from YouTube Music") : Text("Preview"))
    }
}

// MARK: Search page

/// One song: search the target (or another service), preview, pick; or skip it.
private struct ConvertSearchPage: View {
    let session: ConvertSession
    let preview: PreviewPlayer
    let route: ConvertEditorRoute
    let done: () -> Void
    @Environment(AppModel.self) private var model
    @State private var service: ProviderID = .youtubeMusic
    @State private var query = ""
    @State private var results: [ConvertCandidate] = []
    @State private var searching = false
    @State private var prepared = false

    var body: some View {
        let target = session.target ?? .youtubeMusic
        if let row = session.row(route.row) {
            List {
                Section {
                    SourceLine(track: row.source)
                    Picker("Service", selection: $service) {
                        ForEach(services, id: \.self) { Text($0.displayName).tag($0) }
                    }
                    .pickerStyle(.segmented)
                    TextField("Search", text: $query)
                        .submitLabel(.search)
                        .onSubmit { Task { await search(row) } }
                } footer: {
                    if service != target {
                        Text("Songs from \(service.displayName) can only go into a Songless Playlist, which can mix services. A \(target.displayName) playlist leaves them out.")
                    }
                }
                Section {
                    if searching {
                        ProgressView().frame(maxWidth: .infinity)
                    } else if results.isEmpty {
                        Text("No results").foregroundStyle(.secondaryText)
                    }
                    ForEach(results) { candidate in
                        Button {
                            session.choose(candidate.track, for: row.id)
                            if candidate.track.provider != target, !session.saveAsMix {
                                model.show(AppModel.Toast(text: String(localized: "Only a Songless Playlist can hold this song", bundle: .app),
                                                          symbol: "info.circle"), seconds: 3)
                            }
                            done()
                        } label: {
                            HStack(spacing: 10) {
                                Image(systemName: row.choice?.id == candidate.id && !row.skipped ? "checkmark.circle.fill" : "circle")
                                    .font(.title3)
                                    .foregroundStyle(row.choice?.id == candidate.id && !row.skipped ? Color.songless : .secondary)
                                CandidateLine(track: candidate.track, song: row.source, target: target, preview: preview)
                            }
                            .contentShape(.rect)
                        }
                        .buttonStyle(.borderless)
                        .foregroundStyle(.primary)
                    }
                } header: {
                    Text("Results")
                }
                Section {
                    Button(row.skipped ? LocalizedStringKey("Include This Song") : LocalizedStringKey("Skip This Song"), role: row.skipped ? nil : .destructive) {
                        session.setSkipped(!row.skipped, for: row.id)
                        done()
                    }
                }
            }
            .navigationTitle(row.source.displayTitle)
            .navigationBarTitleDisplayMode(.inline)
            .onAppear {
                guard !prepared else { return }
                prepared = true
                query = SongMatching.query(for: row.source)
                let others = services.filter { $0 != target }
                service = route.otherService ? (others.first(where: { $0 == row.source.provider }) ?? others.first ?? target) : target
                if service == target, !row.candidates.isEmpty { results = row.candidates }
            }
            .task(id: service) {
                if service == target, !row.candidates.isEmpty, results == row.candidates { return }
                await search(row)
            }
            .onDisappear { preview.stop(resumeSoon: true) }
        }
    }

    /// Services that can search now: the target first.
    private var services: [ProviderID] {
        let target = session.target ?? .youtubeMusic
        let available = model.browseProviders(.search).map(\.id)
        return [target] + available.filter { $0 != target }
    }

    private func search(_ row: ConvertRow) async {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return }
        searching = true
        defer { searching = false }
        let found = (try? await session.search(q, on: service)) ?? []
        guard !Task.isCancelled else { return }
        results = SongMatching.rank(found, for: row.source).ranked.prefix(20).map { ConvertCandidate(track: $0.track, score: $0.score) }
    }
}

/// "3:21".
private func clock(_ seconds: TimeInterval) -> String {
    let s = Int(seconds.rounded())
    return String(format: "%d:%02d", s / 60, s % 60)
}

// MARK: Menu

/// "Convert Playlist…" in album, playlist and Songless playlist menus.
struct ConvertMenuButton: View {
    let source: ConvertSource
    @Environment(AppModel.self) private var model

    /// Albums can be copied too, so the name says what happens, not that it's a playlist.
    var body: some View {
        Button("Copy to Another Service…", systemImage: "arrow.triangle.2.circlepath") {
            model.convertRequest = ConvertRequest(source: source)
        }
    }
}
