import OpenMusicCore
import PhotosUI
import SwiftUI

// MARK: Artwork

/// A mix's cover: four covers of its songs in a grid, one cover, or a placeholder.
struct MixArtwork: View {
    let mix: Mix
    let side: CGFloat

    var body: some View {
        let covers = Self.covers(mix)
        Group {
            if let data = mix.cover, let image = UIImage(data: data) {
                Image(uiImage: image).resizable().scaledToFill()
            } else if covers.count >= 4 {
                let half = side / 2
                VStack(spacing: 0) {
                    HStack(spacing: 0) {
                        cell(covers[0], half)
                        cell(covers[1], half)
                    }
                    HStack(spacing: 0) {
                        cell(covers[2], half)
                        cell(covers[3], half)
                    }
                }
            } else {
                ArtworkView(artwork: covers.first, points: side, placeholder: "music.note.list")
            }
        }
        .frame(width: side, height: side)
        .clipped()
        .accessibilityHidden(true)
    }

    private func cell(_ artwork: Artwork, _ side: CGFloat) -> some View {
        ArtworkView(artwork: artwork, points: side).frame(width: side, height: side).clipped()
    }

    /// The first four different covers (an album's songs share one).
    static func covers(_ mix: Mix) -> [Artwork] {
        var seen = Set<String>()
        var out: [Artwork] = []
        for track in mix.tracks {
            guard let art = track.artwork, let key = art.images.first?.url.absoluteString else { continue }
            if seen.insert(key).inserted { out.append(art) }
            if out.count == 4 { break }
        }
        return out
    }
}

/// A small "YouTube" / "Spotify" / "SoundCloud" tag, so a mixed list shows where each song plays from.
struct ServiceTag: View {
    let provider: ProviderID

    var body: some View {
        Text(provider.tagName)
            .font(.caption2.weight(.semibold))
            .foregroundStyle(provider.tagColor)
            .padding(.horizontal, 5)
            .padding(.vertical, 1)
            .background(.quaternary, in: .capsule)
            .accessibilityLabel("From \(provider.displayName)")
    }
}

// MARK: Library

/// "Songless Playlists" in Library: a New Playlist row, then the listener's own playlists, newest first.
struct MixSection: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Section {
            Button { model.newMix() } label: {
                Label {
                    Text("New Playlist").font(.title3)
                } icon: {
                    Image(systemName: "plus").foregroundStyle(.tint)
                }
                .padding(.vertical, 4)
            }
            .foregroundStyle(.primary)
            PlaylistShelf { playlist in
                NavigationLink(value: playlist.route) { ListedPlaylistRow(playlist: playlist) }
                    .contextMenu { ListedPlaylistMenu(playlist: playlist) }
            }
            if !model.mixes.recentlyDeleted.isEmpty {
                NavigationLink(value: Route.deletedMixes) {
                    Label("Recently Deleted", systemImage: "trash").foregroundStyle(.secondaryText)
                }
            }
        } header: {
            HStack {
                Text("Songless Playlists")
                Spacer(minLength: 8)
                NewListsMenu()
                ImportPlaylistButton()
            }
        }
    }
}

struct MixRow: View {
    let mix: Mix

    var body: some View {
        HStack(spacing: 12) {
            MixArtwork(mix: mix, side: 52).clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 2) {
                Text(mix.title).lineLimit(1)
                HStack(spacing: 5) {
                    Text(mix.summary).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                    MixKindMark(id: mix.id)
                }
            }
        }
        .accessibilityElement(children: .combine)
    }
}

/// Play, Shuffle, Rename and Delete for one of the listener's own playlists.
struct MixMenu: View {
    let mix: Mix
    var onDelete: (() -> Void)?
    @Environment(AppModel.self) private var model
    @State private var renaming = false

    var body: some View {
        Button("Play", systemImage: "play") { model.play(mix) }
        Button("Shuffle", systemImage: "shuffle") { model.play(mix, shuffled: true) }
        Divider()
        if model.lists.takesSongs(mix.id) { Button("Add Songs…", systemImage: "plus") { model.addSongsTo = mix.id } }
        if !mix.tracks.isEmpty {
            Button("Select Songs…", systemImage: "checkmark.circle") { model.songSelection = SongSelection(title: mix.title, source: .mix(mix.id)) }
        }
        Button("Edit Details…", systemImage: "pencil") { model.mixEdit = mix.id }
        if mix.pinned == nil {
            Button("Pin to Top", systemImage: "pin") { model.mixes.setPinned(mix.id, true) }
        } else {
            Button("Unpin", systemImage: "pin.slash") { model.mixes.setPinned(mix.id, false) }
        }
        MixToolItems(mix: mix)
        if !mix.tracks.isEmpty {
            ConvertMenuButton(source: .mix(mix.id))
            ExportMenuButton(source: .mix(mix.id))
        }
        // The listener's own files are on the iPhone already.
        let downloadable = CollectionDownloads.downloadable(mix.tracks)
        if !downloadable.isEmpty {
            let missing = downloadable.filter { !model.downloads.isDownloaded($0) }
            if missing.isEmpty {
                Label("Downloaded", systemImage: "arrow.down.circle.fill")
            } else {
                Button("Download", systemImage: "arrow.down.circle") {
                    model.downloads.download(missing)
                    model.show(AppModel.Toast(text: missing.count == 1 ? String(localized: "Downloading 1 song", bundle: .app)
                                                                       : String(localized: "Downloading \(missing.count) songs", bundle: .app),
                                              symbol: "arrow.down.circle"))
                }
            }
            let kept = KeptCollection.mix(mix.id)
            if model.downloads.isKept(kept) {
                Button("Stop Keeping Downloaded", systemImage: "arrow.down.circle.dotted") { model.downloads.stopKeeping(kept) }
            } else if model.lists.canStayDownloaded(mix.id) {
                Button("Keep Downloaded", systemImage: "arrow.down.circle.dotted") { model.keepDownloaded(mix) }
            }
        }
        // Songless's own playlists have no page on the web: they share as a list of their songs with links.
        if !mix.tracks.isEmpty {
            ShareLink(item: mix.shareText(link: model.link(of:)), subject: Text(mix.title), preview: SharePreview(mix.title)) {
                Label("Share…", systemImage: "square.and.arrow.up")
            }
        }
        EarlierVersionsMenu(mix: mix)
        // Gone at once, with Undo for a while, and in Library › Recently Deleted for a month.
        Button("Delete Playlist", systemImage: "trash", role: .destructive) {
            onDelete?()
            guard let removed = model.mixes.delete(mix.id) else { return }
            let mixes = model.mixes
            model.show(AppModel.Toast(text: String(localized: "Deleted “\(mix.title)”", bundle: .app), symbol: "trash",
                                      undo: { mixes.reinsert(removed.mix, at: removed.index) }))
        }
    }
}

// MARK: Add to Playlist

/// "Add to Playlist ▸" in song, album and playlist menus: New Playlist…, then the listener's own playlists. Above it the
/// playlist songs were added to last, one tap away; below it, for an album or playlist, Select Songs….
struct AddToMixMenu: View {
    /// A stand-in as the song that was chosen: that one goes into the playlist.
    let item: MediaItem
    @Environment(AppModel.self) private var model
    @Environment(\.openPlaylist) private var openPlaylist

    init(item: MediaItem) { self.item = item.chosen }

    var body: some View {
        if let last = lastPlaylist {
            Button(String(localized: "Add to “\(last.title)”", bundle: .app), systemImage: "text.badge.plus", action: last.add)
        }
        Menu("Add to Playlist", systemImage: "text.badge.plus") {
            Button("New Playlist…", systemImage: "plus") { model.newMix(with: item) }
            if !model.mixesToAddTo.isEmpty {
                // Songless's own playlists, which can mix services.
                Section("Songless Playlists") {
                    ForEach(model.mixesToAddTo) { mix in
                        Button(mix.title) { model.add(item, toMix: mix.id) }
                    }
                }
            }
            // A service's playlist holds only that service's songs.
            if case .artist = item {} else if let own = model.editablePlaylists[item.provider], !own.isEmpty {
                Section(String(localized: "Your \(item.provider.displayName) Playlists", bundle: .app)) {
                    ForEach(own) { playlist in
                        Button(playlist.title) { model.add(item, toServicePlaylist: playlist) }
                    }
                }
            }
        }
        switch item {
        case .album, .playlist:
            Button("Select Songs…", systemImage: "checkmark.circle") { model.songSelection = SongSelection(title: item.displayTitle, source: .item(item)) }
        case .track, .artist:
            EmptyView()
        }
    }

    /// The playlist last added to, if it is still there and takes this item. Not on its own page, nor for itself: it
    /// would only double its songs.
    private var lastPlaylist: (title: String, add: () -> Void)? {
        guard model.lastPlaylist != openPlaylist else { return nil }
        if case .playlist(let playlist) = item, model.lastPlaylist == .service(playlist.id) { return nil }
        switch model.lastPlaylist {
        case .mix(let id)?:
            guard let mix = model.mixes.mix(id), model.lists.takesSongs(id) else { return nil }
            return (mix.title, { model.add(item, toMix: id) })
        case .service(let id)?:
            if case .artist = item { return nil }
            guard let playlist = model.editablePlaylists[item.provider]?.first(where: { $0.id == id }) else { return nil }
            return (playlist.title, { model.add(item, toServicePlaylist: playlist) })
        case nil:
            return nil
        }
    }
}

/// "Only 300 of 800 songs could be loaded. Continue anyway?" before a part of a playlist is added, converted or
/// downloaded as if it were the whole (`AppModel.confirmed`).
struct PartialListAlert: ViewModifier {
    /// Whether this is the view in front.
    let active: Bool
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content.alert("The Whole Playlist Couldn't Be Loaded",
                      isPresented: Binding(get: { active && model.partialQuestion != nil }, set: { if !$0, active { model.partialQuestion = nil } }),
                      presenting: model.partialQuestion) { question in
            Button("Continue") { question.answer(true) }
            Button("Cancel", role: .cancel) { question.answer(false) }
        } message: { question in
            Text(AppModel.TrackList.note(loaded: question.loaded, total: question.total) + " " + String(localized: "Continue with these anyway?", bundle: .app))
        }
    }
}

// MARK: Name sheet

/// The "New Playlist" and "Rename" sheets. Attached to the root and to Now Playing, so both can show them; each
/// shows only when it is the one in front.
struct MixSheets: ViewModifier {
    /// True on Now Playing: the sheet shows there while it is up, and on the root otherwise.
    var inNowPlaying = false
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        let active = model.isNowPlayingPresented == inNowPlaying
        content
            .modifier(MixPromptSheet(active: active && !model.sheetAsksForName))
            .sheet(item: Binding(get: { active ? model.mixEdit.flatMap { model.mixes.mix($0) } : nil },
                                 set: { if $0 == nil { model.mixEdit = nil } })) { mix in
                MixDetailsSheet(mix: mix).sheetToasts()
            }
            .sheet(item: Binding(get: { active ? model.addSongsTo.flatMap { model.mixes.mix($0) } : nil },
                                 set: { if $0 == nil { model.addSongsTo = nil } })) { mix in
                AddSongsSheet(mix: mix).sheetToasts()
            }
            .sheet(item: Binding(get: { active ? model.songSelection : nil }, set: { model.songSelection = $0 })) { selection in
                SelectSongsSheet(selection: selection).sheetToasts()
            }
            .modifier(ListSheets(active: active))
            // Convert Playlist and Select Songs ask in their own sheets.
            .modifier(PartialListAlert(active: active && model.convertRequest == nil && model.songSelection == nil))
    }
}

/// New Playlist: its name.
private struct MixPromptSheet: ViewModifier {
    let active: Bool
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content.sheet(item: Binding(get: { active ? model.mixPrompt : nil }, set: { model.mixPrompt = $0 })) { prompt in
            MixNameSheet(title: "New Playlist", action: "Create", initial: "") { name in
                model.createMix(title: name, with: prompt.item, tracks: prompt.tracks)
            }
            .sheetToasts()
        }
    }
}

/// A sheet whose menus have New Playlist: it asks for the name over itself while it is up.
private struct MixPromptHost: ViewModifier {
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content
            .modifier(MixPromptSheet(active: model.sheetAsksForName))
            .onAppear { model.sheetAsksForName = true }
            .onDisappear {
                // Closed with it, the question doesn't come up again somewhere else.
                model.mixPrompt = nil
                model.sheetAsksForName = false
            }
    }
}

extension View {
    func mixSheets(inNowPlaying: Bool = false) -> some View { modifier(MixSheets(inNowPlaying: inNowPlaying)) }
    func asksForPlaylistName() -> some View { modifier(MixPromptHost()) }
}

private struct MixNameSheet: View {
    let title: LocalizedStringKey
    let action: LocalizedStringKey
    let initial: String
    let done: (String) -> Void
    @Environment(\.dismiss) private var dismiss
    @Environment(\.dynamicTypeSize) private var typeSize
    @State private var name = ""
    @FocusState private var focused: Bool

    var body: some View {
        NavigationStack {
            Form {
                TextField("Playlist Name", text: $name)
                    .focused($focused)
                    .submitLabel(.done)
                    .onSubmit(commit)
            }
            .navigationTitle(title)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button(action, action: commit).disabled(name.trimmingCharacters(in: .whitespaces).isEmpty)
                }
            }
        }
        // Room for the field at the largest text sizes too.
        .presentationDetents(typeSize.isAccessibilitySize ? [.large] : [.height(220), .medium])
        .onAppear {
            name = initial
            focused = true
        }
    }

    private func commit() {
        guard !name.trimmingCharacters(in: .whitespaces).isEmpty else { return }
        done(name)
        dismiss()
    }
}

// MARK: Page

/// One of the listener's own playlists: cover, Play / Shuffle, and its songs, which can be reordered and removed.
struct MixPage: View {
    let id: UUID
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.isShortScreen) private var isShortScreen
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var editing = false
    @State private var palette: ArtworkPalette?
    @State private var appeared = false

    var body: some View {
        if let mix = model.mixes.mix(id) {
            content(mix)
                .navigationTitle(mix.title)
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItemGroup(placement: .topBarTrailing) {
                        if !mix.tracks.isEmpty {
                            Button(editing ? "Done" : "Edit") { withAnimation { editing.toggle() } }
                                .fontWeight(editing ? .semibold : .regular)
                        }
                        Menu { MixMenu(mix: mix) { dismiss() } } label: { Label("More", systemImage: "ellipsis") }
                    }
                }
                .environment(\.editMode, .constant(editing ? .active : .inactive))
        } else {
            TileUnavailableView(title: "Playlist Deleted", symbol: "music.note.list", color: .indigo)
                .background { ColorWash(color: .indigo) }
        }
    }

    private func content(_ mix: Mix) -> some View {
        let isCurrent = model.isSource(mix.context)
        let flowOn = model.playback.settings.isFlowOn(mix.context)
        let side: CGFloat = isShortScreen ? 180 : 260
        let tint = PageTint(palette: palette, scheme: scheme)
        let cover = MixArtwork.covers(mix).first
        let services = ProviderID.everySource.filter { id in mix.tracks.contains { $0.provider == id } }
        return List {
            Section {
                VStack(spacing: 6) {
                    MixArtwork(mix: mix, side: side)
                        .clipShape(.rect(cornerRadius: 16))
                        .overlay { RoundedRectangle(cornerRadius: 16).strokeBorder(.white.opacity(0.14), lineWidth: 0.5) }
                        .shadow(color: (palette?.colors[4] ?? Color.songlessGlow).opacity(0.6), radius: 28, y: 14)
                        .padding(.bottom, 14)
                        .scaleEffect(appeared || reduceMotion ? 1 : 0.92)
                        .opacity(appeared ? 1 : 0)
                    Text(mix.title).font(.title2.bold()).multilineTextAlignment(.center).accessibilityAddTraits(.isHeader)
                    HStack(spacing: 6) {
                        ForEach(services, id: \.self) { ServiceMark(id: $0, size: 16) }
                        Text(mix.summary).font(.footnote.weight(.semibold)).foregroundStyle(.secondaryText)
                        if mix.pinned != nil {
                            Image(systemName: "pin.fill").font(.caption).foregroundStyle(.secondaryText).accessibilityLabel("Pinned")
                        }
                    }
                    if let about = mix.about {
                        Text(about).font(.subheadline).foregroundStyle(.secondaryText)
                            .multilineTextAlignment(.center).padding(.horizontal, 24)
                    }
                    SmartStatus(mix: mix)
                    LinkStatus(mix: mix)
                }
                .frame(maxWidth: .infinity)
                .padding(.top, 8)
                .padding(.bottom, 6)
                .listRowSeparator(.hidden)
                .listRowBackground(Color.clear)
                if mix.tracks.isEmpty, model.lists.smart.isSmart(mix.id) {
                    Text("No song fits right now.").foregroundStyle(.secondaryText).frame(maxWidth: .infinity)
                        .listRowSeparator(.hidden)
                        .listRowBackground(Color.clear)
                } else if mix.tracks.isEmpty {
                    TileUnavailableView(title: "No Songs Yet", symbol: "text.badge.plus", color: .indigo,
                                        message: Text("Add songs from YouTube Music, Spotify or SoundCloud with “Add to Playlist” in any song's menu.")) {
                        Button { model.addSongsTo = mix.id } label: {
                            Label("Add Songs", systemImage: "plus").foregroundStyle(tint.onAccent)
                        }
                        .buttonStyle(.glassProminent)
                        .tint(tint.accent)
                    }
                    .listRowSeparator(.hidden)
                    .listRowBackground(Color.clear)
                } else {
                    TintedPlayButtons(
                        tint: tint,
                        isCurrentPlaying: isCurrent && model.player.isPlaying,
                        play: { if model.togglesHere(isCurrent) { model.player.togglePlayPause() } else { model.play(mix) } },
                        shuffle: { model.play(mix, shuffled: true) }
                    )
                    .padding(.bottom, 4)
                    .listRowSeparator(.hidden)
                    .listRowBackground(Color.clear)
                    HStack(spacing: 22) {
                        if model.lists.takesSongs(mix.id) {
                            Button { model.addSongsTo = mix.id } label: {
                                Label("Add Songs", systemImage: "plus").font(.subheadline.weight(.semibold))
                                    .frame(minHeight: 44)
                                    .contentShape(.rect)
                            }
                            // Only the button itself reacts, not the whole row.
                            .buttonStyle(.borderless)
                            .foregroundStyle(tint.accent)
                        }
                        FlowPlaylistToggle(context: mix.context)
                    }
                        .frame(maxWidth: .infinity)
                        .padding(.bottom, 8)
                    .listRowSeparator(.hidden)
                    .listRowBackground(Color.clear)
                }
            }
            Section {
                ForEach(Array(mix.tracks.enumerated()), id: \.element.id) { i, track in
                    VStack(alignment: .leading, spacing: 4) {
                        SongRow(track: track, source: mix.context, subtitle: track.artistLine, service: track.provider, showsDuration: true,
                                remove: { model.remove([track], fromMix: mix.id) }) { model.play(mix, startAt: i) }
                        if flowOn {
                            FlowSongLine(track: track, next: i + 1 < mix.tracks.count ? mix.tracks[i + 1] : nil)
                                .padding(.leading, 60)
                        }
                    }
                    .listRowBackground(Color.clear)
                    .listRowSeparatorTint(.white.opacity(0.12))
                    .swipeActions(edge: .trailing) {
                        Button("Remove", systemImage: "trash", role: .destructive) { model.remove([track], fromMix: mix.id) }
                    }
                }
                // A smart playlist has the order its rules say.
                .onMove(perform: model.lists.takesSongs(mix.id) ? { model.mixes.move(from: $0, to: $1, in: mix.id) } : nil)
                .onDelete { offsets in
                    model.remove(offsets.filter { mix.tracks.indices.contains($0) }.map { mix.tracks[$0] }, fromMix: mix.id)
                }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background { PaletteBackground(palette: palette) }
        .environment(\.openPlaylist, .mix(mix.id))
        .task(id: mix.id) { await model.opened(mix.id) }
        .tint(tint.accent)
        .task(id: cover?.shownURLNow(minPixels: 64)) {
            if palette == nil { palette = ArtworkPalette.cached(cover) }
            guard let sampled = await ArtworkPalette.resolved(cover) else { return }
            withAnimation(.easeInOut(duration: 0.7)) { palette = sampled }
        }
        .onAppear { withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .spring(duration: 0.6, bounce: 0.2)) { appeared = true } }
    }
}

/// Library signed out: own playlists need no account, so they show here too.
struct SignedOutMixes: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 0) {
                SectionHeader(title: String(localized: "Songless Playlists", bundle: .app))
                NewListsMenu().padding(.trailing, Metrics.gutter - 12)
            }
            VStack(spacing: 0) {
                PlaylistShelf { playlist in
                    NavigationLink(value: playlist.route) {
                        HStack {
                            ListedPlaylistRow(playlist: playlist)
                            Spacer()
                            Image(systemName: "chevron.right").font(.footnote.weight(.semibold)).foregroundStyle(.tertiary)
                        }
                        .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                    .contextMenu { ListedPlaylistMenu(playlist: playlist) }
                    .padding(.vertical, 6)
                    Divider().padding(.leading, 64)
                }
                if !model.mixes.recentlyDeleted.isEmpty {
                    NavigationLink(value: Route.deletedMixes) {
                        Label("Recently Deleted", systemImage: "trash").frame(maxWidth: .infinity, alignment: .leading).padding(.vertical, 10)
                    }
                    Divider()
                }
                Button { model.newMix() } label: {
                    Label("New Playlist", systemImage: "plus").frame(maxWidth: .infinity, alignment: .leading).padding(.vertical, 10)
                }
            }
            .padding(.horizontal, Metrics.gutter)
        }
    }
}

// MARK: Edit Details

/// Edit Details: the playlist's name, its description and its cover (a photo, or the songs' covers).
struct MixDetailsSheet: View {
    let mix: Mix
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var about = ""
    /// nil: unchanged; .some(nil): back to the songs' covers; .some(data): a new photo.
    @State private var cover: Data??
    @State private var picked: PhotosPickerItem?
    @State private var loading = false

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    HStack {
                        Spacer()
                        VStack(spacing: 12) {
                            MixArtwork(mix: preview, side: 160)
                                .clipShape(.rect(cornerRadius: 12))
                                .overlay { if loading { ProgressView() } }
                            HStack(spacing: 16) {
                                PhotosPicker(selection: $picked, matching: .images) {
                                    Label("Choose Photo", systemImage: "photo")
                                }
                                if preview.cover != nil {
                                    Button("Remove Photo", role: .destructive) { cover = .some(nil) }
                                }
                            }
                            .font(.subheadline.weight(.semibold))
                            .buttonStyle(.borderless)
                        }
                        Spacer()
                    }
                    .listRowBackground(Color.clear)
                }
                Section("Name") {
                    TextField("Playlist Name", text: $name)
                }
                Section("Description") {
                    TextField("What's it for? (Optional)", text: $about, axis: .vertical)
                        .lineLimit(3...8)
                }
            }
            .navigationTitle("Edit Details")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Save") {
                        model.mixes.edit(mix.id, title: name, about: about, cover: cover)
                        dismiss()
                    }
                    .disabled(name.trimmingCharacters(in: .whitespaces).isEmpty || loading)
                }
            }
        }
        .onAppear {
            name = mix.title
            about = mix.about ?? ""
        }
        .onChange(of: picked) { _, item in
            guard let item else { return }
            loading = true
            Task {
                defer { loading = false }
                guard let data = try? await item.loadTransferable(type: Data.self), let jpeg = Self.squareJPEG(data) else { return }
                cover = .some(jpeg)
            }
        }
    }

    private var preview: Mix {
        var mix = mix
        if let cover { mix.cover = cover }
        return mix
    }

    /// The middle square of the photo at 600 px, as JPEG: small enough to go to the other devices.
    static func squareJPEG(_ data: Data) -> Data? { UIImage(data: data).flatMap { squareJPEG($0) } }

    static func squareJPEG(_ image: UIImage) -> Data? {
        let side = min(image.size.width, image.size.height)
        guard side > 0 else { return nil }
        let target: CGFloat = 600
        let scale = target / side
        let format = UIGraphicsImageRendererFormat()
        format.scale = 1
        let renderer = UIGraphicsImageRenderer(size: CGSize(width: target, height: target), format: format)
        let square = renderer.image { _ in
            let size = CGSize(width: image.size.width * scale, height: image.size.height * scale)
            image.draw(in: CGRect(x: (target - size.width) / 2, y: (target - size.height) / 2, width: size.width, height: size.height))
        }
        return square.jpegData(compressionQuality: 0.8)
    }
}
