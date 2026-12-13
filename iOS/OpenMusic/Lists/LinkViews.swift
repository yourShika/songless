import OpenMusicCore
import SwiftUI

// Keep Linked: the sheets, and what a linked playlist says about itself. Windows: MediaMenus.Links.cs, MixPage.Tools.cs.

private struct LinkOptions: View {
    @Binding var removal: PlaylistLink.Removal
    @Binding var daily: Bool

    var body: some View {
        Section("When a song is removed there") {
            Picker("When a song is removed there", selection: $removal) {
                Text("Show it and ask me").tag(PlaylistLink.Removal.ask)
                Text("Keep it here").tag(PlaylistLink.Removal.keep)
                Text("Remove it here too").tag(PlaylistLink.Removal.remove)
            }
            .pickerStyle(.inline)
            .labelsHidden()
        }
        Section {
            Toggle("Also Check Once a Day", isOn: $daily)
        } footer: {
            Text("Songless looks when you open the playlist. With this on it also looks by itself, at most once a day, while the app is open.")
        }
    }
}

/// Links a service's playlist with a new Songless playlist or with one there is.
struct LinkSheet: View {
    let playlist: Playlist
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var into: UUID?
    @State private var removal = PlaylistLink.Removal.ask
    @State private var daily = false
    @State private var work: Task<Void, Never>?
    @State private var problem: String?

    private func cancel() { work?.cancel() }

    var body: some View {
        let mixes = model.mixes.sorted.filter { !model.lists.smart.isSmart($0.id) && !model.lists.links.isLinked($0.id) }
        NavigationStack {
            Form {
                Section {
                    Picker("Songless Playlist", selection: $into) {
                        Text("New: “\(playlist.title)”").tag(UUID?.none)
                        ForEach(mixes) { Text($0.title).tag(Optional($0.id)) }
                    }
                    .pickerStyle(.menu)
                } footer: {
                    Text("New songs in “\(playlist.title)” on \(playlist.provider.displayName) come into a Songless playlist. Your own additions stay, and nothing is changed there.")
                }
                LinkOptions(removal: $removal, daily: $daily)
                if let problem { Section { Text(problem).foregroundStyle(.red) } }
            }
            .disabled(work != nil)
            .navigationTitle("Keep Linked")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel", role: .cancel) {
                        cancel()
                        dismiss()
                    }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if work != nil { ProgressView().accessibilityLabel("Loading the songs…") } else { Button("Link", action: link) }
                }
            }
        }
        // Swiped away too.
        .onDisappear(perform: cancel)
    }

    private func link() {
        problem = nil
        work = Task {
            defer { work = nil }
            do {
                let mix = try await model.lists.links.create(playlist, into: into, removal: removal, daily: daily)
                dismiss()
                model.show(AppModel.Toast(text: String(localized: "“\(mix.title)” is linked now", bundle: .app), symbol: "link"))
                model.open(.mix(mix.id))
            } catch {
                guard !Task.isCancelled else { return }
                problem = String(localized: "Couldn't link “\(playlist.title)”. \(error.localizedDescription)", bundle: .app)
            }
        }
    }
}

struct LinkOptionsSheet: View {
    let id: UUID
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var removal = PlaylistLink.Removal.ask
    @State private var daily = false

    var body: some View {
        NavigationStack {
            Form {
                LinkOptions(removal: $removal, daily: $daily)
                Section {
                    Button("End the Link", role: .destructive) {
                        dismiss()
                        model.unlink(id)
                    }
                }
            }
            .navigationTitle("Keep Linked")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Save") {
                        let undo = model.lists.links.setOptions(id, removal: removal, daily: daily)
                        dismiss()
                        guard let undo, let mix = model.mixes.mix(id) else { return }
                        model.show(AppModel.Toast(text: String(localized: "Removed from \(mix.title)", bundle: .app), symbol: "minus.circle", undo: undo))
                    }
                }
            }
        }
        .onAppear {
            guard let link = model.lists.links.link(of: id) else { return }
            (removal, daily) = (link.removal, link.daily == true)
        }
    }
}

/// The songs that are no longer in the service's playlist: the checked ones go, the others stay for good.
struct GoneSheet: View {
    let id: UUID
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var kept: Set<String> = []

    var body: some View {
        let link = model.lists.links.link(of: id)
        let gone = Set(link?.gone ?? [])
        let songs = model.mixes.mix(id)?.tracks.filter { gone.contains($0.id) } ?? []
        NavigationStack {
            List {
                Section {
                    ForEach(songs) { song in
                        CheckedSong(track: song, isOn: Binding(get: { !kept.contains(song.id) }, set: { if $0 { kept.remove(song.id) } else { kept.insert(song.id) } }))
                    }
                } footer: {
                    Text("These songs were taken out of “\(link?.source.title ?? "")”. The ones you leave unchecked stay here.")
                }
                Section {
                    Button("Remove Selected", role: .destructive) { settle(songs.filter { !kept.contains($0.id) }) }
                        .disabled(songs.allSatisfy { kept.contains($0.id) })
                    Button("Keep All") { settle([]) }
                }
            }
            .navigationTitle(Text("No Longer on \(link.map(PlaylistLinks.serviceName) ?? "")"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } } }
        }
    }

    private func settle(_ songs: [Track]) {
        guard let mix = model.mixes.mix(id) else { return dismiss() }
        let undo = model.lists.links.settle(id, removing: Set(songs.map(\.id)))
        dismiss()
        if !songs.isEmpty { model.show(AppModel.Toast(text: String(localized: "Removed from \(mix.title)", bundle: .app), symbol: "minus.circle", undo: undo)) }
    }
}

/// On a linked playlist's page: what it follows, when that was looked at, and what waits for an answer.
struct LinkStatus: View {
    let mix: Mix
    @Environment(AppModel.self) private var model

    var body: some View {
        let links = model.lists.links
        if let link = links.link(of: mix.id) {
            VStack(spacing: 4) {
                Text("Linked with “\(link.source.title)” on \(PlaylistLinks.serviceName(link))")
                if links.isLooking(mix.id) {
                    Text("checking…")
                } else if let error = links.errors[mix.id] {
                    Text(error)
                } else if let checked = link.checked {
                    Text("checked \(Self.time(checked))")
                }
                HStack(spacing: 22) {
                    Button("Check Now") { Task { await model.checkLink(mix) } }.disabled(links.isLooking(mix.id))
                    Button("Options…") { model.lists.sheet = .linkOptions(mix.id) }
                }
                .font(.subheadline.weight(.semibold))
                .frame(minHeight: 44)
                if let gone = link.gone, !gone.isEmpty {
                    Text("\(gone.count) songs are no longer there.").font(.subheadline.weight(.semibold)).foregroundStyle(.primary)
                    Button("Keep or Remove…") { model.lists.sheet = .gone(mix.id) }
                        .font(.subheadline.weight(.semibold))
                        .frame(minHeight: 44)
                }
            }
            .buttonStyle(.borderless)
            .font(.footnote)
            .foregroundStyle(.secondaryText)
            .multilineTextAlignment(.center)
            .padding(.horizontal, 24)
            .padding(.top, 4)
        }
    }

    private static func time(_ ms: Int64) -> String {
        let date = Date(timeIntervalSince1970: Double(ms) / 1000)
        return date.formatted(Date.FormatStyle(date: Calendar.current.isDateInToday(date) ? .omitted : .abbreviated, time: .shortened, locale: AppLanguage.locale))
    }
}

extension AppModel {
    func unlink(_ id: UUID) {
        guard let mix = mixes.mix(id) else { return }
        let undo = lists.links.unlink(id)
        show(Toast(text: String(localized: "“\(mix.title)” isn't linked anymore and keeps its songs.", bundle: .app), symbol: "link", undo: undo))
    }

    /// Looks now, and says what came of it.
    func checkLink(_ mix: Mix) async { tell(await lists.links.check(mix.id), about: mix, always: true) }

    /// A Songless playlist's page opened: a smart one fills itself, a linked one looks.
    func opened(_ id: UUID) async {
        await lists.smart.opened(id)
        if let mix = mixes.mix(id), let outcome = await lists.links.opened(id) { tell(outcome, about: mix, always: false) }
    }

    /// - Parameter always: also when nothing changed (the listener asked).
    private func tell(_ outcome: PlaylistLinks.Outcome, about mix: Mix, always: Bool) {
        if let error = outcome.error {
            if always { show(Toast(text: error, symbol: "exclamationmark.triangle.fill"), seconds: 4) }
            return
        }
        var parts: [String] = []
        if outcome.added > 0 { parts.append(String(localized: "\(outcome.added) new songs came in", bundle: .app)) }
        if outcome.removed > 0 { parts.append(String(localized: "\(outcome.removed) songs were removed", bundle: .app)) }
        if !parts.isEmpty {
            show(Toast(text: "\(mix.title): \(parts.joined(separator: ", "))", symbol: "link"), seconds: 4)
        } else if always {
            show(Toast(text: String(localized: "Nothing new for “\(mix.title)”", bundle: .app), symbol: "link"))
        }
    }
}
