import OpenMusicCore
import SonglessHubKit
import SwiftUI

// Folders and pins: Library's rows, their menus and the sheets. Windows: ShellPage.Folders.cs, MediaMenus.Places.cs.

// MARK: Library

/// The listener's playlists in Library: pinned ones, the folders, then the rest. `row` makes each playlist's row.
struct PlaylistShelf<Row: View>: View {
    @ViewBuilder let row: (ListedPlaylist) -> Row
    @Environment(AppModel.self) private var model

    var body: some View {
        let shelf = model.shelf
        ForEach(shelf.pinned) { row($0) }
        ForEach(shelf.folders, id: \.folder.id) { folder, playlists in
            DisclosureGroup(isExpanded: Binding(get: { model.lists.isOpen(folder.id) }, set: { model.lists.setOpen(folder.id, $0) })) {
                ForEach(playlists) { row($0) }
            } label: {
                FolderLabel(name: folder.name, count: playlists.count)
                    .contextMenu { FolderMenu(folder: folder) }
                    // The same without a long press.
                    .accessibilityActions { FolderMenu(folder: folder) }
            }
        }
        ForEach(shelf.rest) { row($0) }
    }
}

private struct FolderLabel: View {
    let name: String
    let count: Int

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: "folder.fill")
                .font(.title2)
                .foregroundStyle(.tint)
                .frame(width: 52, height: 52)
                .background(.quaternary, in: .rect(cornerRadius: 6))
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(name).foregroundStyle(.primary).lineLimit(1)
                Text("\(count) playlists").font(.subheadline).foregroundStyle(.secondaryText)
            }
            Spacer(minLength: 0)
        }
        .contentShape(.rect)
        .accessibilityElement(children: .combine)
    }
}

/// A playlist's row in Library; tapping opens it.
struct ListedPlaylistRow: View {
    let playlist: ListedPlaylist

    var body: some View {
        switch playlist.content {
        case .mix(let mix): MixRow(mix: mix)
        case .item(let item):
            HStack(spacing: 12) {
                ArtworkView(artwork: item.artwork, points: 52, placeholder: "music.note.list")
                    .frame(width: 52, height: 52)
                    .clipShape(.rect(cornerRadius: 6))
                VStack(alignment: .leading, spacing: 2) {
                    Text(item.title).lineLimit(1)
                    ServiceTag(provider: item.provider)
                }
            }
            .accessibilityElement(children: .combine)
        }
    }
}

extension ListedPlaylist {
    var route: Route {
        switch content {
        case .mix(let mix): .mix(mix.id)
        case .item(.album(let album)): .album(album)
        case .item(.playlist(let playlist)): .playlist(playlist)
        case .item: .library(.playlists)
        }
    }
}

struct ListedPlaylistMenu: View {
    let playlist: ListedPlaylist

    var body: some View {
        switch playlist.content {
        case .mix(let mix): MixMenu(mix: mix)
        case .item(let item): ItemMenu(item: item)
        }
    }
}

/// A small mark beside a playlist that fills itself or follows another one.
struct MixKindMark: View {
    let id: UUID
    @Environment(AppModel.self) private var model

    var body: some View {
        if model.lists.smart.isSmart(id) {
            Image(systemName: "sparkles").font(.caption).foregroundStyle(.secondaryText).accessibilityLabel("Smart Playlist")
        } else if model.lists.links.isLinked(id) {
            Image(systemName: "link").font(.caption).foregroundStyle(.secondaryText).accessibilityLabel("Linked")
        }
    }
}

// MARK: Menus

/// New Smart Playlist…, New Folder… and the order of pins and folders, beside Import above Library's playlists.
struct NewListsMenu: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Menu {
            Button("New Smart Playlist…", systemImage: "sparkles") { model.lists.sheet = .smart(nil) }
            Button("New Folder…", systemImage: "folder.badge.plus") { model.lists.sheet = .newFolder(nil) }
            if model.folders.folders.count > 1 || model.pins.count > 1 {
                Button("Arrange Pins and Folders…", systemImage: "arrow.up.arrow.down") { model.lists.sheet = .arrange }
            }
        } label: {
            Image(systemName: "folder.badge.plus")
                .font(.subheadline)
                // 44 points to hit without a taller heading, like Import beside it.
                .frame(minWidth: 44, minHeight: 44)
                .contentShape(.rect)
        }
        .foregroundStyle(.tint)
        .textCase(nil)
        .padding(.vertical, -12)
        .accessibilityLabel("New Playlists and Folders")
    }
}

private struct FolderMenu: View {
    let folder: PlaylistFolder
    @Environment(AppModel.self) private var model

    var body: some View {
        Button("Rename Folder", systemImage: "pencil") { model.lists.sheet = .renameFolder(folder) }
        if model.folders.folders.count > 1 {
            Button("Arrange Pins and Folders…", systemImage: "arrow.up.arrow.down") { model.lists.sheet = .arrange }
        }
        Button("Delete Folder", systemImage: "trash", role: .destructive) { model.deleteFolder(folder.id) }
    }
}

/// Move to Folder ▸, and for a service's playlist or album Pin to Top (a Songless playlist has its own).
struct PlaceMenuItems: View {
    let playlist: ListedPlaylist
    @Environment(AppModel.self) private var model

    var body: some View {
        if playlist.mix == nil {
            if model.isPinned(playlist) {
                Button("Unpin", systemImage: "pin.slash") { model.setPinned(playlist, false) }
            } else {
                Button("Pin to Top", systemImage: "pin") { model.setPinned(playlist, true) }
            }
        }
        if playlist.ref.album == nil {
            let own = model.folders.folder(of: playlist.ref)
            Menu("Move to Folder", systemImage: "folder") {
                Button("New Folder…", systemImage: "folder.badge.plus") { model.lists.sheet = .newFolder(playlist) }
                ForEach(model.folders.folders) { folder in
                    // A check before the one it is in.
                    Toggle(folder.name, isOn: Binding(get: { folder.id == own }, set: { _ in model.move(playlist, toFolder: folder.id) }))
                }
                if own != nil {
                    Divider()
                    Button("Take Out of Folder", systemImage: "folder.badge.minus") { model.move(playlist, toFolder: nil) }
                }
            }
        }
    }
}

/// What the menu of a service's playlist or album offers for Library and Songless playlists.
struct ListedItemMenu: View {
    let item: MediaItem
    @Environment(AppModel.self) private var model

    var body: some View {
        if let listed = ListedPlaylist(item) {
            PlaceMenuItems(playlist: listed)
            if case .playlist(let playlist) = item {
                Button("Keep Linked…", systemImage: "link") { model.lists.sheet = .link(playlist) }
                Button("Sort for Flow…", systemImage: "waveform.path") { model.sortForFlow(playlist) }
            }
        }
    }
}

// MARK: Sheets

/// The sheets of `PlaylistLists`, on the root and on Now Playing like `MixSheets`.
struct ListSheets: ViewModifier {
    let active: Bool
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content.sheet(item: Binding(get: { active ? model.lists.sheet : nil }, set: { model.lists.sheet = $0 })) { sheet in
            Group {
                switch sheet {
                case .newFolder(let playlist): FolderNameSheet(name: "") { model.createFolder($0, with: playlist) }
                case .renameFolder(let folder): FolderNameSheet(name: folder.name) { model.folders.rename(folder.id, to: $0) }
                case .arrange: ArrangeSheet()
                case .smart(let id): SmartEditor(id: id)
                case .link(let playlist): LinkSheet(playlist: playlist)
                case .linkOptions(let id): LinkOptionsSheet(id: id)
                case .gone(let id): GoneSheet(id: id)
                case .flowOrder(let input): FlowOrderView(input: input)
                case .tidy(let id): TidyView(id: id)
                }
            }
            .tint(Color.songless)
            .environment(\.locale, model.locale)
            .sheetToasts()
        }
    }
}

private struct FolderNameSheet: View {
    /// Empty: a new folder.
    let name: String
    let done: (String) -> Void
    @Environment(\.dismiss) private var dismiss
    @Environment(\.dynamicTypeSize) private var typeSize
    @State private var text = ""
    @FocusState private var focused: Bool

    private var isEmpty: Bool { text.trimmingCharacters(in: .whitespaces).isEmpty }

    var body: some View {
        NavigationStack {
            Form {
                TextField("Folder Name", text: $text)
                    .focused($focused)
                    .submitLabel(.done)
                    .onSubmit(commit)
            }
            .navigationTitle(name.isEmpty ? "New Folder" : "Rename Folder")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                ToolbarItem(placement: .confirmationAction) { Button(name.isEmpty ? "Create" : "Save", action: commit).disabled(isEmpty) }
            }
        }
        .presentationDetents(typeSize.isAccessibilitySize ? [.large] : [.height(220), .medium])
        .onAppear {
            text = name
            focused = true
        }
    }

    private func commit() {
        guard !isEmpty else { return }
        dismiss()
        done(text)
    }
}

/// The order of the pinned playlists and of the folders, by dragging.
private struct ArrangeSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        let shelf = model.shelf
        NavigationStack {
            List {
                if shelf.pinned.count > 1 {
                    Section("Pins") {
                        ForEach(shelf.pinned) { ListedPlaylistRow(playlist: $0) }
                            .onMove { from, to in movePin(shelf.pinned, from, to) }
                    }
                }
                if shelf.folders.count > 1 {
                    Section("Folders") {
                        ForEach(shelf.folders, id: \.folder.id) { folder, _ in Label(folder.name, systemImage: "folder") }
                            .onMove { from, to in
                                guard let first = from.first else { return }
                                model.folders.move(shelf.folders[first].folder.id, to: to > first ? to - 1 : to)
                            }
                    }
                }
            }
            .environment(\.editMode, .constant(.active))
            .overlay { if shelf.pinned.count < 2, shelf.folders.count < 2 { Text("No Folders or Pins").foregroundStyle(.secondaryText) } }
            .navigationTitle("Arrange")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } } }
        }
    }

    /// The rows may lack a pin whose service isn't signed in: places are looked up among all pins.
    private func movePin(_ rows: [ListedPlaylist], _ from: IndexSet, _ to: Int) {
        guard let first = from.first else { return }
        let target = to > first ? to - 1 : to
        let pins = model.pins.map(\.id)
        guard target != first, let source = pins.firstIndex(of: rows[first].ref), let place = pins.firstIndex(of: rows[target].ref) else { return }
        model.movePin(from: source, to: place)
    }
}
