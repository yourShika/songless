import OpenMusicCore
import SoundCloudKit
import SwiftUI
import UniformTypeIdentifiers

/// Change Match: the song of a service that stands for one of the listener's files, for its cover, lyrics and Canvas, and
/// where the file isn't. What is chosen here is never changed by itself. Windows: OwnMatchDialog.
struct OwnMatchSheet: View {
    let track: Track
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var text = ""
    /// What was asked for; nothing is asked before the listener does.
    @State private var asked = ""
    @State private var round = 0
    @State private var hits: [ProviderID: [Track]] = [:]
    @State private var failed: [ProviderID] = []
    @State private var waiting = 0
    @State private var isReadingLink = false
    /// What was wrong with the pasted link.
    @State private var linkProblem: String?

    private struct Asked: Hashable { var query: String, round: Int }

    var body: some View {
        let song = model.own.song(track), match = model.match(of: track)
        NavigationStack {
            List {
                state(song, match)
                search
                if asked.isEmpty { suggestions(song, match) } else { found(match) }
            }
            .navigationTitle("Match")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
        }
        .tint(Color.songless)
        .onAppear { if text.isEmpty { text = ([track.title] + track.artists.prefix(1).map(\.name)).joined(separator: " ") } }
        .task(id: Asked(query: asked, round: round)) { await look() }
    }

    // MARK: How it is

    private func state(_ song: OwnSong?, _ match: OwnMatch?) -> some View {
        Section {
            row(track, detail: track.artistLine)
            if let theirs = OwnShare.shared(match) {
                VStack(alignment: .leading, spacing: 8) {
                    row(theirs, detail: theirs.artistLine, service: theirs.provider)
                    Text(verbatim: AppModel.howFound(match)).font(.footnote).foregroundStyle(.secondaryText)
                }
                .accessibilityElement(children: .combine)
                if song?.isGuessed == true, song?.names == nil {
                    Button("Use Title and Artist from There") { change { model.own.useNames(of: theirs, for: track.id) } }
                }
            } else if model.own.looking == track.id {
                HStack(spacing: 10) {
                    ProgressView()
                    Text("Looking on your services…").foregroundStyle(.secondaryText)
                }
            } else {
                Text(verbatim: model.ownMatchText(track)).foregroundStyle(.secondaryText)
            }
            if song?.names != nil {
                Button("Use the Names from the File") { change { model.own.useNames(of: nil, for: track.id) } }
            }
            if OwnShare.shared(match) != nil {
                Button("Remove Match", role: .destructive) { change { model.own.choose(nil, for: track) } }
            }
            if match != nil {
                Button("Match Automatically") { change { model.own.matchAutomatically(track) } }
            }
        } footer: {
            if !model.own.looksUp {
                Text("Look Up Online is off, so Songless doesn't search by itself.")
            } else if song?.shownArtists.isEmpty == true, match == nil {
                Text("The file doesn't say who the artist is, so Songless doesn't look for a match by itself.")
            }
        }
    }

    private func row(_ track: Track, detail: String, service: ProviderID? = nil) -> some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: track.artwork, points: 48).frame(width: 48, height: 48).clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 3) {
                Text(verbatim: track.displayTitle).lineLimit(2)
                Text(verbatim: [detail, service?.displayName ?? ""].filter { !$0.isEmpty }.joined(separator: " · "))
                    .font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
            }
            Spacer(minLength: 8)
            if let length = track.duration {
                Text(Duration.seconds(length), format: .time(pattern: .minuteSecond)).font(.subheadline).foregroundStyle(.secondaryText).monospacedDigit()
            }
        }
        .accessibilityElement(children: .combine)
    }

    // MARK: Looking

    private var search: some View {
        Section {
            HStack {
                Image(systemName: "magnifyingglass").foregroundStyle(.secondaryText).accessibilityHidden(true)
                TextField("Search…", text: $text)
                    .submitLabel(.search)
                    .autocorrectionDisabled()
                    .onSubmit(ask)
                if !text.isEmpty {
                    Button("Clear", systemImage: "xmark.circle.fill") { text = "" }
                        .labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(.secondaryText).frame(minWidth: 32, minHeight: 32)
                }
            }
            Button("Search", action: ask).disabled(text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            HStack {
                Text("Paste Link")
                Spacer(minLength: 8)
                if isReadingLink { ProgressView() }
                PasteButton(supportedContentTypes: [.url, .plainText]) { providers in paste(providers) }
                    .labelStyle(.titleOnly)
                    .buttonBorderShape(.capsule)
                    .disabled(isReadingLink)
            }
        } footer: {
            if let linkProblem { Text(verbatim: linkProblem) }
        }
    }

    /// Those kept from the last search; nobody is asked for them.
    @ViewBuilder
    private func suggestions(_ song: OwnSong?, _ match: OwnMatch?) -> some View {
        let known = (song?.maybe ?? []).compactMap(\.track)
        if !known.isEmpty {
            Section { ForEach(known) { choice($0, match) } }
        }
    }

    @ViewBuilder
    private func found(_ match: OwnMatch?) -> some View {
        if waiting > 0 {
            HStack(spacing: 10) {
                ProgressView()
                Text("Looking on your services…").foregroundStyle(.secondaryText)
            }
        }
        ForEach(failed, id: \.self) { service in
            HStack {
                Text("\(service.displayName) couldn't be asked.").foregroundStyle(.secondaryText)
                Spacer()
                Button("Try Again") { round += 1 }.buttonStyle(.borderless).frame(minHeight: 44)
            }
        }
        ForEach(services.filter { hits[$0.id]?.isEmpty == false }, id: \.id) { service in
            Section(service.id.displayName) {
                ForEach(hits[service.id] ?? []) { choice($0, match) }
            }
        }
        if waiting == 0, failed.isEmpty, hits.values.allSatisfy(\.isEmpty) {
            Text("No songs found.").foregroundStyle(.secondaryText)
        }
    }

    private func choice(_ theirs: Track, _ match: OwnMatch?) -> some View {
        let isChosen = OwnShare.shared(match)?.id == theirs.id
        return Button { choose(theirs) } label: {
            HStack(spacing: 10) {
                row(theirs, detail: theirs.artistLine, service: theirs.provider)
                if isChosen { Image(systemName: "checkmark").foregroundStyle(Color.songless) }
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isChosen ? [.isSelected] : [])
    }

    private var services: [any MusicProvider] { model.browseProviders(.search) }

    private func ask() {
        let query = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !query.isEmpty else { return }
        linkProblem = nil
        // A link typed or pasted into the field.
        if let link = ServiceLink.find(in: query) { return use(link) }
        if query == asked { round += 1 }
        asked = query
    }

    private func look() async {
        let query = asked, services = services
        guard !query.isEmpty else { return }
        hits = [:]
        failed = []
        waiting = services.count
        // All at once.
        let asking = services.map { service in (service.id, Task { try await service.search(query, scope: .songs).tracks }) }
        for (id, task) in asking {
            let tracks = try? await task.value
            // Another search took over.
            guard !Task.isCancelled else { return }
            waiting -= 1
            if let tracks { hits[id] = Array(tracks.filter(\.isPlayable).prefix(15)) } else { failed.append(id) }
        }
    }

    // MARK: Choosing

    private func choose(_ theirs: Track) { change { model.own.choose(theirs, for: track) } }

    private func change(_ change: () -> Void) { withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.25), change) }

    private func paste(_ providers: [NSItemProvider]) {
        linkProblem = nil
        Task {
            for provider in providers {
                if let link = await provider.pastedLink().flatMap(ServiceLink.find) { return use(link) }
            }
            linkProblem = String(localized: "This link doesn't lead to music Songless can open.", bundle: .app)
        }
    }

    private func use(_ link: ServiceLink) {
        guard !isReadingLink else { return }
        isReadingLink = true
        Task {
            defer { isReadingLink = false }
            do {
                if let song = try await model.song(of: link) { choose(song) } else {
                    linkProblem = String(localized: "This link doesn't lead to music Songless can open.", bundle: .app)
                }
            } catch {
                linkProblem = error.localizedDescription
            }
        }
    }
}

private extension AppModel {
    /// The song a link is about; nil for an album, a playlist or a service that isn't set up.
    func song(of link: ServiceLink) async throws -> Track? {
        var link = link
        if case .short(let url) = link {
            var request = URLRequest(url: url, timeoutInterval: 15)
            request.httpMethod = "HEAD"
            guard let page = try await URLSession.shared.data(for: request).1.url, let parsed = ServiceLink.parse(page) else { return nil }
            link = parsed
        }
        guard let provider = provider(link.provider) else { return nil }
        switch link {
        case .track(_, let id): return try await provider.track(id: id)
        case .soundcloud(let url):
            guard case .track(let track)? = try await (provider as? SoundCloudProvider)?.resolve(link: url) else { return nil }
            return track
        default: return nil
        }
    }
}

private extension NSItemProvider {
    func pastedLink() async -> String? {
        if canLoadObject(ofClass: URL.self) {
            return await withCheckedContinuation { waiting in _ = loadObject(ofClass: URL.self) { url, _ in waiting.resume(returning: url?.absoluteString) } }
        }
        return await withCheckedContinuation { waiting in _ = loadObject(ofClass: String.self) { text, _ in waiting.resume(returning: text) } }
    }
}
