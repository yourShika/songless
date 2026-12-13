import OpenMusicCore
import SwiftUI

/// Clean Up: everything `PlaylistTidy` found in a Songless playlist, as a list with checks; the button says what it does.
/// Windows: TidyPage.xaml.cs.
struct TidyView: View {
    let id: UUID
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var tidy: PlaylistTidy?

    var body: some View {
        let title = model.mixes.mix(id)?.title ?? ""
        NavigationStack {
            Group {
                if let tidy, let songs = tidy.songs {
                    if songs.isEmpty {
                        ContentUnavailableView {
                            Label("Clean Up", systemImage: "checkmark.circle")
                        } description: {
                            Text("Nothing to clean up: no song is there twice, and all of them can be played.")
                        }
                    } else {
                        list(tidy, songs)
                    }
                } else {
                    ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            }
            .navigationTitle(Text("Clean Up “\(title)”"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } } }
        }
        .task {
            let found = tidy ?? PlaylistTidy(mix: id, model: model)
            tidy = found
            await found.look()
        }
        .onDisappear { tidy?.cancel() }
    }

    private func list(_ tidy: PlaylistTidy, _ songs: [PlaylistTidy.Song]) -> some View {
        List {
            Text("Checked songs are taken out or replaced when you press the button below, not before.")
                .font(.subheadline)
                .foregroundStyle(.secondaryText)
            part(tidy, songs.filter { $0.kind == .duplicate }, title: "The Same Song Twice",
                 detail: "One of each stays: one that plays, is downloaded or liked, else the first.")
            part(tidy, songs.filter { $0.kind == .version }, title: "Different Versions",
                 detail: "The same song live, as a remix or in another length. Check what you don't need.")
            part(tidy, songs.filter { $0.kind == .unplayable }, title: "Can't Be Played",
                 detail: "The service no longer has these songs, or has no audio for them.", searches: true)
        }
        .safeAreaInset(edge: .bottom) { bar(tidy) }
    }

    private func bar(_ tidy: PlaylistTidy) -> some View {
        let count = count(tidy)
        return VStack(spacing: 8) {
            Text(count.isEmpty ? String(localized: "Nothing is checked.", bundle: .app) : count)
                .font(.subheadline.weight(.semibold))
                .accessibilityAddTraits(.updatesFrequently)
            Button(action: apply) { Text("Clean Up").font(.headline).onAccentLabel().frame(maxWidth: .infinity, minHeight: 30) }
                .buttonStyle(.glassProminent)
                .disabled(count.isEmpty || tidy.isSearching)
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 12)
        .background(.bar)
    }

    @ViewBuilder private func part(_ tidy: PlaylistTidy, _ songs: [PlaylistTidy.Song], title: LocalizedStringKey, detail: LocalizedStringKey,
                                   searches: Bool = false) -> some View {
        if !songs.isEmpty {
            let groups = Set(songs.map(\.group)).count
            Section {
                if searches {
                    if tidy.isSearching {
                        HStack(spacing: 10) {
                            ProgressView()
                            Text("Looking for replacements…").foregroundStyle(.secondaryText)
                        }
                    } else if tidy.canSearch {
                        Button("Look for Replacements", systemImage: "magnifyingglass") { Task { await tidy.searchReplacements() } }
                    }
                }
                ForEach(Array(songs.enumerated()), id: \.element.id) { i, song in
                    row(tidy, song)
                        // Rows of one group stand together.
                        .listRowSeparator(!searches && i + 1 < songs.count && songs[i + 1].group == song.group ? .hidden : .visible, edges: .bottom)
                }
            } header: {
                HStack(spacing: 6) {
                    Text(title)
                    Text(verbatim: "\(groups)")
                }
            } footer: {
                Text(detail)
            }
        }
    }

    private func row(_ tidy: PlaylistTidy, _ song: PlaylistTidy.Song) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            CheckedSong(track: song.track, note: state(song), isOn: Binding(get: { song.isChecked }, set: { tidy.check(song, $0) }))
            if song.kind == .unplayable, !song.note.isEmpty {
                Text(song.note).font(.caption).foregroundStyle(.secondaryText)
            }
            if let other = song.replacement {
                VStack(alignment: .leading, spacing: 4) {
                    Text(song.isUnsure ? "Perhaps the same song:" : "Replaced with:").font(.caption).foregroundStyle(.secondaryText)
                    ListedSong(track: other)
                }
                .padding(.leading, 34)
            } else if song.hasNone {
                Text("No replacement found").font(.caption).foregroundStyle(.secondaryText).padding(.leading, 34)
            }
        }
    }

    private func state(_ song: PlaylistTidy.Song) -> String {
        let what = !song.isChecked ? String(localized: "stays", bundle: .app)
            : song.replacement == nil ? String(localized: "goes", bundle: .app) : String(localized: "is replaced", bundle: .app)
        return (song.kind == .unplayable ? [what] : [song.note, what]).filter { !$0.isEmpty }.joined(separator: "\n")
    }

    /// "3 songs go, 1 song is replaced"; empty when nothing is checked.
    private func count(_ tidy: PlaylistTidy) -> String {
        let (removals, replacements) = tidy.counts
        var parts: [String] = []
        if removals > 0 { parts.append(String(localized: "\(removals) songs go", bundle: .app)) }
        if replacements > 0 { parts.append(String(localized: "\(replacements) songs are replaced", bundle: .app)) }
        return parts.joined(separator: ", ")
    }

    private func apply() {
        guard let tidy, let mix = model.mixes.mix(id) else { return }
        let said = "\(mix.title): \(count(tidy))", result = tidy.result
        dismiss()
        model.rearrange(id, result, said: said, symbol: "wand.and.sparkles", exactly: true)
    }
}
