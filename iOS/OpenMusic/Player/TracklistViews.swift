import OpenMusicCore
import SwiftUI

// The songs inside a long set: which one plays, marks on the progress bar, and a list to jump, search and add from.
// Windows: Controls/TracklistUI.cs.

extension AppModel {
    /// The set playing here, when its description lists its songs.
    var currentTracklist: Tracklist? { player.current.flatMap { TracklistStore.shared.tracklist(for: $0.id) } }
}

/// Above the progress bar of a set: the song inside it that plays, the one before and after it, and a tap for all of
/// them. Nothing for anything else.
struct TracklistRow: View {
    @Environment(AppModel.self) private var model
    @State private var open = false

    var body: some View {
        if let list = model.currentTracklist {
            let player = model.player
            let index = list.index(at: player.currentTime)
            HStack(spacing: 0) {
                skip("chevron.left", "Previous Song in the Set") { player.seek(to: list.previous(before: player.currentTime)) }
                Button { open = true } label: {
                    VStack(spacing: 1) {
                        Text(verbatim: index.map { list.entries[$0].text } ?? list.entries[0].text)
                            .font(.subheadline.weight(.semibold))
                            .lineLimit(1)
                        Text("\((index ?? 0) + 1) of \(list.entries.count) in the Set")
                            .font(.caption2)
                            .foregroundStyle(.white.opacity(0.65))
                    }
                    .frame(maxWidth: .infinity, minHeight: 44)
                    .contentShape(.rect)
                }
                .accessibilityHint("Opens the tracklist")
                skip("chevron.right", "Next Song in the Set") {
                    if let next = list.next(after: player.currentTime) { player.seek(to: next) }
                }
                .disabled(list.next(after: player.currentTime) == nil)
            }
            .foregroundStyle(.white)
            .buttonStyle(PressScale())
            .background(.white.opacity(0.1), in: .rect(cornerRadius: 14, style: .continuous))
            .animation(.easeInOut(duration: 0.3), value: index)
            .sheet(isPresented: $open) { TracklistSheet().asksForPlaylistName().sheetToasts() }
        }
    }

    private func skip(_ symbol: String, _ label: LocalizedStringKey, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol).font(.subheadline.weight(.bold)).frame(width: 44, height: 44).contentShape(.rect)
        }
        .accessibilityLabel(label)
    }
}

extension View {
    /// On a progress bar: where each song of a set starts. Draws nothing for anything else.
    func tracklistMarks() -> some View { overlay(alignment: .top) { TracklistMarks() } }
}

private struct TracklistMarks: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let player = model.player
        if let list = model.currentTracklist, let length = player.duration ?? player.current?.duration, length > 0 {
            GeometryReader { geo in
                // Too close together they would make a solid bar: those less than 3 pt after the last one are left out.
                let marks = list.entries.map(\.start).reduce(into: [Double]()) { kept, start in
                    let x = geo.size.width * start / length
                    if x > 2, x < geo.size.width - 2, x - (kept.last ?? -10) >= 3 { kept.append(x) }
                }
                Path { path in
                    for x in marks { path.addRect(CGRect(x: x - 0.75, y: ScrubBar.height / 2 - 5, width: 1.5, height: 10)) }
                }
                .fill(.white.opacity(0.75))
            }
            .frame(height: ScrubBar.height)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
        }
    }
}

/// All songs of the set: a tap plays from there, the search field finds one, the plus adds it to a playlist.
struct TracklistSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var query = ""

    var body: some View {
        let player = model.player
        NavigationStack {
            Group {
                if let list = model.currentTracklist {
                    let words = YourMusicResults.words(query)
                    let shown = list.entries.indices.filter { words.isEmpty || YourMusicResults.matches(words, list.entries[$0].text) }
                    let current = list.index(at: player.currentTime)
                    ScrollViewReader { proxy in
                        List(shown, id: \.self) { i in row(list.entries[i], number: i + 1, isCurrent: i == current) }
                            .onAppear { if let current { proxy.scrollTo(current, anchor: .center) } }
                    }
                    .overlay { if shown.isEmpty { ContentUnavailableView.search(text: query) } }
                } else {
                    ContentUnavailableView("No Tracklist", systemImage: "list.number", description: Text("The song playing now has none."))
                }
            }
            .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always), prompt: Text("Search the Tracklist"))
            .navigationTitle("Tracklist")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
            .navigationDestination(for: TracklistEntry.self) { TracklistSongPage(entry: $0) }
        }
        .presentationDetents([.medium, .large])
    }

    private func row(_ entry: TracklistEntry, number: Int, isCurrent: Bool) -> some View {
        HStack(spacing: 12) {
            Button {
                model.player.seek(to: entry.start)
                if !model.player.isPlaying { model.player.resume() }
            } label: {
                HStack(spacing: 12) {
                    Group {
                        if isCurrent { Image(systemName: "speaker.wave.2.fill").foregroundStyle(.tint) } else { Text(verbatim: "\(number)") }
                    }
                    .font(.callout.weight(.semibold).monospacedDigit())
                    .foregroundStyle(.secondaryText)
                    .frame(width: 30)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(verbatim: entry.title).foregroundStyle(isCurrent ? AnyShapeStyle(.tint) : AnyShapeStyle(.primary)).lineLimit(2)
                        if let artist = entry.artist { Text(verbatim: artist).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1) }
                    }
                    Spacer(minLength: 8)
                    Text(verbatim: Scrubber.format(entry.start)).font(.footnote.monospacedDigit()).foregroundStyle(.secondaryText)
                }
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityHint("Plays the set from here")
            .accessibilityAddTraits(isCurrent ? .isSelected : [])
            if entry.searchText != nil {
                NavigationLink(value: entry) { EmptyView() }
                    .frame(width: 30)
                    .accessibilityLabel(String(localized: "Find “\(entry.title)” as a song", bundle: .app))
            }
        }
    }
}

/// One song of the set on the services: to add to a playlist, to like, or to play after the set. Searched only when opened.
private struct TracklistSongPage: View {
    let entry: TracklistEntry
    @Environment(AppModel.self) private var model
    @State private var found: [Track]?
    @State private var problem: String?
    @State private var tries = 0

    var body: some View {
        List {
            Section {
                if let problem {
                    VStack(alignment: .leading, spacing: 8) {
                        Text(verbatim: problem).foregroundStyle(.secondaryText)
                        Button("Try Again") { tries += 1 }
                    }
                } else if let found {
                    if found.isEmpty { Text("This song wasn't found.").foregroundStyle(.secondaryText) }
                    ForEach(found) { track in row(track) }
                } else {
                    ProgressView().frame(maxWidth: .infinity)
                }
            } header: {
                Text("Songs That Match")
            } footer: {
                Text("The tracklist only has names. Pick the right song to add it to a playlist.")
            }
        }
        .navigationTitle(entry.title)
        .navigationBarTitleDisplayMode(.inline)
        .task(id: tries) {
            guard found == nil || problem != nil, let words = entry.searchText else { return }
            problem = nil
            do {
                let results = try await model.search(words, scope: .songs)
                if !Task.isCancelled { found = Array(results.tracks.prefix(12)) }
            } catch {
                if !Task.isCancelled { problem = error.localizedDescription }
            }
        }
    }

    private func row(_ track: Track) -> some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: track.artwork, points: 46).frame(width: 46, height: 46).clipShape(.rect(cornerRadius: 5))
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: track.displayTitle).lineLimit(1)
                Text(verbatim: track.artistLine).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
            }
            .accessibilityElement(children: .combine)
            Spacer(minLength: 8)
            if let length = track.duration { Text(verbatim: Scrubber.format(length)).font(.footnote.monospacedDigit()).foregroundStyle(.secondaryText) }
            Menu {
                AddToMixMenu(item: .track(track))
                Button("Play Next", systemImage: "text.line.first.and.arrowtriangle.forward") { model.playNext(.track(track)) }
                if model.canLike(track) {
                    let liked = model.isLiked(track)
                    Button(liked ? "Unlike" : "Like", systemImage: liked ? "heart.slash" : "heart") { model.toggleLike(track) }
                }
            } label: {
                Image(systemName: "plus.circle").font(.title3).frame(width: 44, height: 44).contentShape(.rect)
            }
            .accessibilityLabel(String(localized: "Add “\(track.displayTitle)”", bundle: .app))
        }
    }
}
