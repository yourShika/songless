import OpenMusicCore
import SwiftUI

// What a Songless playlist can do for itself: rules, a link, Sort for Flow, Clean Up. Windows: MediaMenus.Tools.cs,
// FlowOrderPage.xaml.cs; Clean Up is in TidyView.swift.

/// In a Songless playlist's menu.
struct MixToolItems: View {
    let mix: Mix
    @Environment(AppModel.self) private var model

    var body: some View {
        let lists = model.lists
        let takesSongs = lists.takesSongs(mix.id)
        PlaceMenuItems(playlist: ListedPlaylist(mix))
        if mix.tracks.count > 1 {
            Button("Sort for Flow…", systemImage: "waveform.path") {
                lists.sheet = .flowOrder(FlowOrderInput(title: mix.title, tracks: mix.tracks, mix: takesSongs ? mix.id : nil))
            }
            if takesSongs { Button("Clean Up…", systemImage: "wand.and.sparkles") { lists.sheet = .tidy(mix.id) } }
        }
        if let link = lists.links.link(of: mix.id) {
            Button("Check for New Songs", systemImage: "arrow.clockwise") { Task { await model.checkLink(mix) } }
            if link.gone?.isEmpty == false { Button("Songs No Longer There…", systemImage: "questionmark.circle") { lists.sheet = .gone(mix.id) } }
            Button("Keep Linked…", systemImage: "link") { lists.sheet = .linkOptions(mix.id) }
        }
        if let rules = lists.smart.rules(of: mix.id) {
            if rules.isUnderstood { Button("Edit Rules…", systemImage: "sparkles") { lists.sheet = .smart(mix.id) } }
            Button("Turn into a Normal Playlist", systemImage: "music.note.list") { model.makeNormal(mix) }
        }
    }
}

/// On a smart playlist's page: its rules in words.
struct SmartStatus: View {
    let mix: Mix
    @Environment(AppModel.self) private var model

    var body: some View {
        if let rules = model.lists.smart.rules(of: mix.id) {
            VStack(spacing: 4) {
                if rules.isUnderstood {
                    Text(SmartText.describe(rules))
                    Button("Edit Rules…") { model.lists.sheet = .smart(mix.id) }
                        .buttonStyle(.borderless)
                        .font(.subheadline.weight(.semibold))
                        .frame(minHeight: 44)
                    if model.lists.smart.isFilledElsewhere(mix.id) {
                        Text("Another device fills this playlist: downloads, measured tempos and new songs aren't the same on every device.")
                        Button("Fill on This Device") { Task { await model.lists.smart.fillHere(mix.id) } }
                            .buttonStyle(.borderless)
                            .font(.subheadline.weight(.semibold))
                            .frame(minHeight: 44)
                    }
                } else {
                    Text("A newer version of Songless fills this playlist. Here it keeps the songs last found.")
                }
            }
            .font(.footnote)
            .foregroundStyle(.secondaryText)
            .multilineTextAlignment(.center)
            .padding(.horizontal, 24)
            .padding(.top, 4)
        }
    }
}

extension AppModel {
    /// The Songless playlists songs can be added to: not the ones that fill themselves.
    var mixesToAddTo: [Mix] { mixes.sorted.filter { lists.takesSongs($0.id) } }

    /// The playlist keeps the songs it has and no longer fills itself; with Undo.
    func makeNormal(_ mix: Mix) {
        let undo = lists.smart.makeNormal(mix.id)
        show(Toast(text: String(localized: "“\(mix.title)” is a normal playlist now and keeps its songs.", bundle: .app), symbol: "music.note.list", undo: undo))
    }

    func sortForFlow(_ playlist: Playlist) {
        Task {
            guard let list = await allTracks(for: .playlist(playlist)), await confirmed(list), list.tracks.count > 1 else { return }
            lists.sheet = .flowOrder(FlowOrderInput(title: playlist.title, tracks: list.tracks, mix: nil))
        }
    }

    /// Gives a Songless playlist another order or other songs, with Undo; what it was stays an earlier version.
    /// - Parameter exactly: these songs and no others. Else songs that came in meanwhile stay, at the end, and songs that
    ///   went meanwhile stay out.
    func rearrange(_ id: UUID, _ tracks: [Track], said: String, symbol: String, exactly: Bool = false) {
        guard let now = mixes.mix(id) else { return }
        var tracks = tracks
        if !exactly {
            let here = Set(now.tracks.map(\.id)), listed = Set(tracks.map(\.id))
            tracks = tracks.filter { here.contains($0.id) } + now.tracks.filter { !listed.contains($0.id) }
        }
        guard mixes.setTracks(tracks, of: id, keep: true) else { return }
        let mixes = mixes
        show(Toast(text: said, symbol: symbol, undo: { mixes.setTracks(now.tracks, of: id) }))
    }
}

// MARK: Sort for Flow

struct FlowOrderInput: Identifiable {
    let id = UUID()
    let title: String
    let tracks: [Track]
    /// The Songless playlist to put in order; nil: a service's playlist or a smart one, whose order can only go into a new
    /// playlist.
    let mix: UUID?
}

/// The playlist in an order in which one song goes over into the next well, to look at before it is used. Nothing is
/// fetched for it; what isn't measured is said, and downloaded songs are measured when the listener asks.
struct FlowOrderView: View {
    let input: FlowOrderInput
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var keepsStart = true
    @State private var arranged: Arranged?
    /// How many are measured so far, of how many.
    @State private var progress: (done: Int, of: Int)?
    @State private var measured = 0

    private nonisolated struct Arranged: Sendable {
        var infos: [FlowInfo?]
        var result: FlowOrder.Result
    }

    private struct Asked: Hashable {
        var keepsStart: Bool
        var measured: Int
    }

    var body: some View {
        NavigationStack {
            List {
                Section {
                    Toggle("Keep the First Song", isOn: $keepsStart)
                } footer: {
                    Text("Songs whose tempo and energy go together stand next to each other, as far as Songless knows them.")
                }
                if let arranged {
                    summary(arranged.result)
                    Section("New Order") {
                        ForEach(Array(arranged.result.order.enumerated()), id: \.element) { number, place in
                            ListedSong(track: input.tracks[place]) {
                                Text(tempo(arranged.infos[place])).font(.caption.monospacedDigit()).foregroundStyle(.secondaryText)
                            }
                            .accessibilityHint(Text(verbatim: "\(number + 1)"))
                        }
                    }
                } else {
                    ProgressView().frame(maxWidth: .infinity).listRowBackground(Color.clear)
                }
            }
            .navigationTitle(Text("Sort “\(input.title)” for Flow"))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } } }
        }
        .task(id: Asked(keepsStart: keepsStart, measured: measured)) {
            let made = await Self.arrange(input.tracks, keepsStart: keepsStart, plays: model.playLog.plays, downloads: DownloadStore.shared.all)
            if !Task.isCancelled { arranged = made }
        }
    }

    private func summary(_ result: FlowOrder.Result) -> some View {
        let waiting = downloaded(result).count
        return Section {
            Text(sentence(result)).font(.headline)
            if input.mix != nil { Button("Use This Order", systemImage: "checkmark", action: apply).disabled(result.isSame) }
            Button("Save as New Playlist", systemImage: "plus", action: save)
            if let progress {
                ProgressView(value: Double(progress.done), total: Double(progress.of)) { Text("Measure Downloaded Songs") }
            } else if waiting > 0 {
                Button("Measure Downloaded Songs", systemImage: "metronome") { measure(downloaded(result)) }
            }
        } footer: {
            if !result.unmeasured.isEmpty {
                let missing = String(localized: "\(result.unmeasured.count) songs aren't measured yet and stand at the end.", bundle: .app)
                let what = waiting == 0 ? String(localized: "That happens when they play with Flow or are downloaded.", bundle: .app)
                    : String(localized: "\(waiting) of them are downloaded and can be measured now, without the internet.", bundle: .app)
                Text(missing + " " + what)
            }
        }
    }

    private func sentence(_ result: FlowOrder.Result) -> String {
        let before = String(result.before), after = String(result.after), all = String(result.transitions)
        if input.tracks.count - result.unmeasured.count < 2 { return String(localized: "Songless hasn't measured enough of these songs yet.", bundle: .app) }
        if result.isSame { return String(localized: "\(before) of \(all) transitions are on the beat. There is no better order.", bundle: .app) }
        return String(localized: "\(after) of \(all) transitions are on the beat, instead of \(before).", bundle: .app)
    }

    private func tempo(_ info: FlowInfo?) -> String {
        guard let info else { return String(localized: "not measured", bundle: .app) }
        let start = [info.intro, info.tail].compactMap { $0 }.first(where: \.isTrusted)?.bpm.rounded()
        let end = SmartLibrary.tempo(of: info)?.rounded()
        guard let start, let end else { return String(localized: "no steady beat", bundle: .app) }
        let text = start == end ? SmartText.number(start) : "\(SmartText.number(start)) → \(SmartText.number(end))"
        return String(localized: "\(text) BPM", bundle: .app)
    }

    private func downloaded(_ result: FlowOrder.Result) -> [Track] { result.unmeasured.map { input.tracks[$0] }.filter { model.downloads.isDownloaded($0) } }

    @concurrent private nonisolated static func arrange(_ tracks: [Track], keepsStart: Bool, plays: [PlayRecord], downloads: [DownloadedSong]) async -> Arranged {
        let copies = SongBeats.copies(plays: plays, downloads: downloads)
        let infos: [FlowInfo?] = tracks.map { SongBeats.info($0.id, copies: copies) }
        let songs: [FlowOrder.Song] = zip(tracks, infos).map { FlowOrder.Song(artist: $0.artists.first?.name ?? "", $1) }
        return Arranged(infos: infos, result: FlowOrder.arrange(songs, keepsStart: keepsStart))
    }

    /// Measures the downloaded ones from their files, one after the other, while the sheet is open.
    private func measure(_ tracks: [Track]) {
        progress = (0, tracks.count)
        let model = model
        Task {
            for (i, track) in tracks.enumerated() where model.lists.sheet != nil {
                progress = (i, tracks.count)
                guard let saved = model.downloads.song(track) else { continue }
                let stream = PlayableStream(url: DownloadStore.shared.fileURL(saved.file), duration: saved.duration)
                _ = await FlowAnalyzer.shared.info(for: saved.source ?? saved.track, stream: stream)
            }
            progress = nil
            measured += 1
        }
    }

    private var ordered: [Track] { arranged?.result.order.map { input.tracks[$0] } ?? [] }

    private func apply() {
        guard let id = input.mix, let mix = model.mixes.mix(id) else { return }
        dismiss()
        model.rearrange(id, ordered, said: String(localized: "“\(mix.title)” is sorted for Flow now", bundle: .app), symbol: "waveform.path")
    }

    private func save() {
        let mix = model.mixes.create(title: String(localized: "\(input.title) (Flow)", bundle: .app), tracks: ordered)
        dismiss()
        model.open(.mix(mix.id))
    }
}
