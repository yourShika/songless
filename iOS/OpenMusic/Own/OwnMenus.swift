import OpenMusicCore
import SwiftUI
import UniformTypeIdentifiers

/// What the menu of one of the listener's songs has besides a song's: its match, and Remove from Songless.
struct OwnMenuItems: View {
    let track: Track
    @Environment(AppModel.self) private var model

    var body: some View {
        let song = track.chosen, match = model.sharedMatch(of: song)
        Divider()
        if let match {
            Button(String(localized: "Play from \(match.provider.displayName)", bundle: .app), systemImage: "play.circle") { model.playMatch(of: song) }
        }
        Button("Change Match…", systemImage: "arrow.triangle.swap") { model.ownMatching = song }
        if match != nil {
            Button("Remove Match", systemImage: "link.badge.minus") { withAnimation { model.own.choose(nil, for: song) } }
        }
        if let known = model.own.song(song), !known.places.isEmpty, !model.own.library.songs.isHidden(known.id) {
            Button("Remove from Songless", systemImage: "trash", role: .destructive) { model.removeOwn([known.id]) }
        }
    }
}

/// The menu for an album, an artist or a page of Your Files.
struct OwnSongsMenu: View {
    let title: String
    let tracks: [Track]
    /// What the page plays from.
    let context: PlaybackContext
    @Environment(AppModel.self) private var model

    var body: some View {
        Button("Play Next", systemImage: "text.line.first.and.arrowtriangle.forward") { model.playNext(tracks, from: context) }
        Button("Add to Queue", systemImage: "text.line.last.and.arrowtriangle.forward") { model.addToQueue(tracks, from: context) }
        OwnPlaylistMenu(tracks: tracks)
        Button("Select Songs…", systemImage: "checkmark.circle") {
            model.songSelection = SongSelection(title: title, source: .list { AppModel.TrackList(tracks: tracks) })
        }
    }
}

struct OwnPlaylistMenu: View {
    let tracks: [Track]
    @Environment(AppModel.self) private var model

    var body: some View {
        Menu("Add to Playlist", systemImage: "text.badge.plus") {
            Button("New Playlist…", systemImage: "plus") { model.newMix(tracks: tracks) }
            if !model.mixesToAddTo.isEmpty {
                Section("Songless Playlists") {
                    ForEach(model.mixesToAddTo) { mix in Button(mix.title) { model.add(tracks, toMix: mix.id) } }
                }
            }
        }
    }
}

/// The row in Library: always there, also without files and signed out.
struct OwnRowLabel: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let own = model.own
        let _ = own.version
        HStack(spacing: 14) {
            ColorTile(symbol: "folder.fill", color: .blue)
            VStack(alignment: .leading, spacing: 1) {
                Text("Your Files").font(.title3.weight(.medium))
                if let run = own.run {
                    Text(verbatim: OwnRunRow.text(run)).font(.subheadline).foregroundStyle(.secondaryText).monospacedDigit()
                } else if own.shownCount > 0 {
                    Text(verbatim: OwnRowLabel.songs(own.shownCount)).font(.subheadline).foregroundStyle(.secondaryText)
                }
            }
            Spacer(minLength: 0)
        }
        .padding(.vertical, 3)
        .contentShape(.rect)
    }

    static func songs(_ count: Int) -> String {
        count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(count) songs", bundle: .app)
    }
}

// MARK: Choosing files

enum OwnChoice: Identifiable {
    case files, folder
    var id: Self { self }

    var types: [UTType] {
        guard self == .files else { return [.folder] }
        // Formats iOS has no name for, and lyrics that lie beside a song.
        return [.audio] + ["ogg", "oga", "opus", "flac", "m4b", "mka", "wma", "webm", "lrc"].compactMap { UTType(filenameExtension: $0) }
    }
}

/// iOS's file picker; what is chosen goes into Your Files, and into `mix`.
struct OwnImporter: ViewModifier {
    @Binding var choice: OwnChoice?
    var mix: UUID?
    @Environment(AppModel.self) private var model
    /// Kept while the picker leaves, so its types don't change under it.
    @State private var types: [UTType] = [.audio]

    func body(content: Content) -> some View {
        content
            .onChange(of: choice) { _, new in if let new { types = new.types } }
            .fileImporter(isPresented: Binding(get: { choice != nil && types == choice?.types }, set: { if !$0 { choice = nil } }),
                          allowedContentTypes: types, allowsMultipleSelection: true) { result in
                switch result {
                case .success(let urls): model.own.add(urls, toMix: mix)
                case .failure(let error): model.report(error)
                }
            }
    }
}

/// "The copies need 1.2 GB." before many files or the first ones are copied.
struct OwnSpaceQuestion: ViewModifier {
    /// Whether this is the view in front.
    let active: Bool
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content.alert(Text(verbatim: model.own.question.map(Self.title) ?? ""),
                      isPresented: Binding(get: { active && model.own.question != nil }, set: { _ in }), presenting: model.own.question) { question in
            Button("Copy") { model.own.answer(question, true) }
            Button("Cancel", role: .cancel) { model.own.answer(question, false) }
        } message: { question in
            if question.isFirst { Text("Keep the originals: the copies aren't in your iCloud backup.") }
        }
    }

    private static func title(_ question: OwnCenter.SpaceQuestion) -> String {
        String(localized: "The copies need \(question.bytes.formatted(.byteCount(style: .file).locale(AppLanguage.locale))).", bundle: .app)
    }
}

/// Change Match, the question before copying and the one before a copy is deleted: on the root and in Now Playing, on the one
/// in front.
private struct OwnSheets: ViewModifier {
    let inNowPlaying: Bool
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        let active = model.isNowPlayingPresented == inNowPlaying
        content
            .sheet(item: Binding(get: { active ? model.ownMatching : nil }, set: { model.ownMatching = $0 })) { track in
                OwnMatchSheet(track: track)
                    .sheetToasts(givesWay: true)
                    .environment(\.locale, model.locale)
            }
            // Add Songs asks itself while it is open.
            .modifier(OwnSpaceQuestion(active: active && model.addSongsTo == nil))
            .alert(Text(verbatim: title), isPresented: Binding(get: { active && model.ownRemoval != nil }, set: { if !$0, active { model.ownRemoval = nil } }),
                   presenting: model.ownRemoval) { removal in
                Button("Remove from Songless", role: .destructive) { model.confirmRemoval(removal) }
                Button("Cancel", role: .cancel) {}
            } message: { _ in
                Text("Songless deletes its copy. If you no longer have the original, the song is gone.")
            }
    }

    private var title: String {
        guard let count = model.ownRemoval?.ids.count, count > 1 else { return String(localized: "Remove from Songless?", bundle: .app) }
        return String(localized: "Remove \(count) songs from Songless?", bundle: .app)
    }
}

extension View {
    func ownSheets(inNowPlaying: Bool = false) -> some View { modifier(OwnSheets(inNowPlaying: inNowPlaying)) }
}
