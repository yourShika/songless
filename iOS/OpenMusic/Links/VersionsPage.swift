import OpenMusicCore
import SwiftUI

/// Other Versions: a song's remixes, live and acoustic takes, sped up and slowed ones, instrumentals and covers from every
/// service, in groups. One search per service when the page opens, another one per service for each kind picked under Look
/// for More. Opened from a song in a Songless playlist, a version can take its place there. Windows: VersionsPage.xaml.cs.
struct VersionsPage: View {
    let song: Track
    /// The Songless playlist it was opened from.
    var mixID: UUID?
    @Environment(AppModel.self) private var model
    @State private var hits: [ProviderID: [Track]] = [:]
    @State private var failed: [ProviderID] = []
    @State private var waiting = 0
    @State private var round = 0

    private var services: [any MusicProvider] {
        // The song's own first: its recordings win where two services have the same one.
        let all = model.browseProviders(.search)
        return all.filter { $0.id == song.provider } + all.filter { $0.id != song.provider }
    }

    private var sections: [SongVersions.Section] { SongVersions.sections(services.map { hits[$0.id] ?? [] }, for: song) }

    private var replace: ReplaceSong? {
        // A smart playlist finds its songs itself.
        guard let mixID, model.lists.takesSongs(mixID), let mix = model.mixes.mix(mixID) else { return nil }
        return ReplaceSong(playlist: mix.title) { model.replace(song, with: $0, inMix: mixID) }
    }

    var body: some View {
        let sections = sections
        List {
            Section {
                HStack(spacing: 14) {
                    ArtworkView(artwork: song.artwork, points: 64)
                        .frame(width: 64, height: 64)
                        .clipShape(.rect(cornerRadius: 8))
                    VStack(alignment: .leading, spacing: 3) {
                        Text(verbatim: song.displayTitle).font(.headline)
                        if !song.artists.isEmpty { Text(verbatim: song.artistLine).font(.subheadline).foregroundStyle(.secondaryText) }
                    }
                }
                .accessibilityElement(children: .combine)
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
                if waiting == 0, failed.isEmpty, sections.isEmpty {
                    Text("No other versions found. Look for More searches for one kind at a time.").foregroundStyle(.secondaryText)
                }
            }
            ForEach(sections, id: \.group) { section in
                Section(Self.name(section.group)) {
                    ForEach(Array(section.tracks.enumerated()), id: \.element.id) { i, track in
                        SongRow(track: track, source: nil, subtitle: track.artistLine, service: track.provider, showsDuration: true) {
                            model.play(section.tracks, startAt: i, from: PlaybackContext(kind: .other, title: String(localized: "Other Versions", bundle: .app)))
                        }
                    }
                }
            }
        }
        .listStyle(.plain)
        .environment(\.replaceSong, replace)
        .navigationTitle("Other Versions")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .primaryAction) {
                Menu("Look for More", systemImage: "plus.magnifyingglass") {
                    ForEach(SongVersions.Group.allCases.filter { !$0.searchWord.isEmpty }, id: \.self) { group in
                        Button(Self.name(group)) { Task { await search(group) } }
                    }
                }
            }
        }
        .task(id: round) {
            // Back from a song's album: what was found is still there.
            guard waiting == 0, hits.isEmpty || !failed.isEmpty else { return }
            await search(nil)
        }
    }

    private func search(_ more: SongVersions.Group?) async {
        let services = services
        waiting += services.count
        failed = []
        // All at once. Leaving the page lets them finish: what they find is kept for an hour.
        let asking = services.map { service in Task { await ask(service.id, more) } }
        for task in asking { await task.value }
    }

    private func ask(_ id: ProviderID, _ more: SongVersions.Group?) async {
        defer { waiting -= 1 }
        guard let service = services.first(where: { $0.id == id }) else { return }
        do {
            let found = try await VersionSearch.hits(on: service, for: song, more: more)
            hits[id, default: []] += found
        } catch is CancellationError {
        } catch {
            failed.append(id)
        }
    }

    static func name(_ group: SongVersions.Group) -> String {
        switch group {
        case .original: String(localized: "Original", bundle: .app)
        case .remix: String(localized: "Remixes", bundle: .app)
        case .live: String(localized: "Live Versions", bundle: .app)
        case .acoustic: String(localized: "Acoustic Versions", bundle: .app)
        case .speed: String(localized: "Sped Up and Slowed", bundle: .app)
        case .instrumental: String(localized: "Instrumental Versions", bundle: .app)
        case .cover: String(localized: "Covers", bundle: .app)
        case .other: String(localized: "Demos, Extended Mixes and Radio Edits", bundle: .app)
        }
    }
}

/// Other Versions' searches: one per service, kept for an hour.
@MainActor
enum VersionSearch {
    private static var kept: [String: (date: Date, tracks: [Track])] = [:]

    static func hits(on service: any MusicProvider, for song: Track, more: SongVersions.Group?) async throws -> [Track] {
        let query = SongVersions.query(for: song, more: more)
        guard !query.isEmpty else { return [] }
        kept = kept.filter { (0..<3600).contains(Date().timeIntervalSince($0.value.date)) }
        // Signed in, a service may have other songs.
        let key = "\(service.id.rawValue):\(service.isSignedIn):\(query)"
        if let known = kept[key] { return known.tracks }
        let tracks = try await service.search(query, scope: .songs).tracks
        kept[key] = (Date(), tracks)
        return tracks
    }
}

/// "Replace in <playlist>" in the menus of Other Versions' songs.
struct ReplaceSong {
    var playlist: String
    var run: @MainActor (Track) -> Void
}

extension EnvironmentValues {
    @Entry var replaceSong: ReplaceSong? = nil
}

/// Other Versions in a song's menu; on that page itself, Replace in <playlist> too.
struct VersionsMenuItems: View {
    let track: Track
    @Environment(AppModel.self) private var model
    @Environment(\.openPlaylist) private var openPlaylist
    @Environment(\.replaceSong) private var replaceSong

    var body: some View {
        if let replaceSong {
            Button("Replace in “\(replaceSong.playlist)”", systemImage: "arrow.2.squarepath") { replaceSong.run(track) }
        }
        // Not for the listener's own files.
        if !model.isOwn(track) {
            Button("Other Versions", systemImage: "rectangle.stack") {
                let mix: UUID? = if case .mix(let id) = openPlaylist, model.lists.takesSongs(id) { id } else { nil }
                model.open(.versions(track, mix: mix))
            }
        }
    }
}

extension AppModel {
    /// Puts `version` where `song` is in a Songless playlist, with Undo.
    func replace(_ song: Track, with version: Track, inMix id: UUID) {
        guard lists.takesSongs(id), let mix = mixes.mix(id) else { return }
        guard let index = mix.tracks.firstIndex(where: { $0.id == song.id }) else {
            return show(Toast(text: String(localized: "“\(song.displayTitle)” is no longer in \(mix.title)", bundle: .app), symbol: "music.note.list"))
        }
        guard !mix.tracks.contains(where: { $0.id == version.id }) else {
            return show(Toast(text: String(localized: "Already in \(mix.title)", bundle: .app), symbol: "checkmark.circle"))
        }
        let old = mix.tracks[index], count = mix.tracks.count, mixes = mixes
        guard mixes.add([version], to: id) == 1 else { return }
        mixes.move(from: IndexSet(integer: count), to: index, in: id)
        mixes.remove(at: IndexSet(integer: index + 1), from: id)
        show(Toast(text: String(localized: "“\(version.displayTitle)” is now in \(mix.title)", bundle: .app), undo: {
            mixes.remove(version, from: id)
            mixes.putBack([(offset: index, track: old)], in: id)
        }))
    }
}
