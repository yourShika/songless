import OpenMusicCore
import PhotosUI
import SwiftUI
import UniformTypeIdentifiers

/// Import Playlist: a file (`.songless`, M3U8, CSV), or songs from text and screenshots. Songs without a service are then
/// looked up and checked like a converted playlist's (`ConvertSheet`).
struct PlaylistImportSheet: View {
    /// An M3U8 or CSV file opened from Files: only the service is asked for.
    var opened: SongList?
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var text = ""
    @State private var titleFirst = false
    @State private var found = SongListText.Found()
    @State private var service: ProviderID = .youtubeMusic
    @State private var pictures: [PhotosPickerItem] = []
    @State private var readingPictures = false
    @State private var choosesFile = false
    @State private var readingFile = false
    @State private var problem: String?
    /// The songs of a file, shown instead of the text field.
    @State private var list: SongList?
    @State private var request: ConvertRequest?
    @State private var shared: SharedPlaylist?
    @FocusState private var writing: Bool

    /// Something here would be lost with the sheet: a file opened meanwhile waits until it closes.
    private var holdsWork: Bool { !text.isEmpty || readingPictures || readingFile || list != nil || request != nil || shared != nil }

    var body: some View {
        Group {
            if let request {
                ConvertSheet(request: request)
            } else if let shared {
                SongFileSheet(file: shared)
            } else {
                form
            }
        }
        .onChange(of: holdsWork, initial: true) { _, holds in model.transfer.holdsWork = holds }
    }

    private var form: some View {
        NavigationStack {
            Form {
                if list == nil { fileSection }
                if let problem {
                    Section {
                        Label { Text(verbatim: problem) } icon: { Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange) }
                    }
                }
                if list == nil { textSection }
                if !songs.isEmpty {
                    optionsSection
                    songsSection
                }
            }
            .scrollDismissesKeyboard(.interactively)
            .navigationTitle("Import Playlist")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                ToolbarItem(placement: .confirmationAction) { Button("Find Songs", action: find).disabled(songs.isEmpty) }
            }
        }
        .tint(Color.songless)
        .interactiveDismissDisabled(!text.isEmpty)
        .onAppear {
            if let first = services.first, !services.contains(service) { service = first }
            if let opened, list == nil { take(opened) }
        }
        .task(id: Reading(text: text, titleFirst: titleFirst)) {
            // Typing: read it once it pauses.
            try? await Task.sleep(for: .milliseconds(250))
            guard !Task.isCancelled else { return }
            let result = await Self.parse(text, titleFirst: titleFirst)
            guard !Task.isCancelled else { return }
            found = result
        }
    }

    private struct Reading: Hashable {
        let text: String
        let titleFirst: Bool
    }

    @concurrent private nonisolated static func parse(_ text: String, titleFirst: Bool) async -> SongListText.Found {
        SongListText.parse(text, titleFirst: titleFirst)
    }

    private var songs: [PlaylistFileEntry] { list?.entries ?? found.songs }

    /// Services that can search now, the main one first.
    private var services: [ProviderID] { model.browseProviders(.search).map(\.id) }

    // MARK: Parts

    private var fileSection: some View {
        Section {
            Button { choosesFile = true } label: {
                HStack {
                    Label("Choose File…", systemImage: "doc")
                    if readingFile {
                        Spacer()
                        ProgressView()
                    }
                }
            }
            .disabled(readingFile)
            .fileImporter(isPresented: $choosesFile, allowedContentTypes: Self.fileTypes) { result in
                if case .success(let url) = result { read(url) }
            }
        } header: {
            Text("From a File")
        } footer: {
            Text("A Songless playlist (.songless), M3U8 or CSV.")
        }
    }

    private static let fileTypes: [UTType] = [.songlessPlaylist, .m3uPlaylist, .commaSeparatedText, .text] + ["m3u8", "m3u"].compactMap { UTType(filenameExtension: $0) }

    private var textSection: some View {
        Section {
            TextEditor(text: $text)
                .focused($writing)
                .frame(minHeight: 150, maxHeight: 260)
                .autocorrectionDisabled()
                .textInputAutocapitalization(.never)
                .overlay(alignment: .topLeading) {
                    if text.isEmpty {
                        Text("One song per line, such as Artist - Title")
                            .foregroundStyle(.tertiary)
                            .padding(.top, 8)
                            .padding(.leading, 5)
                            .allowsHitTesting(false)
                            .accessibilityHidden(true)
                    }
                }
                .accessibilityLabel("Songs, one per line")
            PhotosPicker(selection: $pictures, maxSelectionCount: 20, selectionBehavior: .ordered, matching: .images) {
                HStack {
                    Label("Choose Screenshots…", systemImage: "photo.on.rectangle")
                    if readingPictures {
                        Spacer()
                        ProgressView()
                    }
                }
            }
            .disabled(readingPictures)
            .onChange(of: pictures) { _, items in
                guard !items.isEmpty else { return }
                pictures = []
                readPictures(items.count) { await items[$0].imageData() }
            }
            HStack {
                Text("Copied text or a copied picture")
                Spacer(minLength: 8)
                PasteButton(supportedContentTypes: [.image, .plainText]) { providers in paste(providers) }
                    .labelStyle(.titleOnly)
                    .buttonBorderShape(.capsule)
            }
            if !text.isEmpty { Toggle("The title comes first", isOn: $titleFirst) }
        } header: {
            Text("From Text or Screenshots")
        } footer: {
            Text("Lists from messages and notes, and screenshots of playlists in Spotify, YouTube Music or Apple Music. Pictures are read on this iPhone.")
        }
    }

    private var optionsSection: some View {
        Section {
            TextField("Playlist Name", text: $name, prompt: Text(verbatim: found.name ?? String(localized: "New Playlist", bundle: .app)))
            Picker("Find Songs On", selection: $service) {
                ForEach(services, id: \.self) { Text(verbatim: $0.displayName).tag($0) }
            }
        } footer: {
            Text("You check the songs Songless isn't sure about before anything is created.")
        }
    }

    private var songsSection: some View {
        Section {
            ForEach(Array(songs.prefix(Self.shown).enumerated()), id: \.offset) { _, song in
                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: song.title.isEmpty ? song.link : song.title).lineLimit(1)
                    if !song.artist.isEmpty { Text(verbatim: song.artist).font(.footnote).foregroundStyle(.secondaryText).lineLimit(1) }
                }
                .accessibilityElement(children: .combine)
            }
            if songs.count > Self.shown { Text("and \(songs.count - Self.shown) more").foregroundStyle(.secondaryText) }
        } header: {
            if songs.count == 1 { Text("1 song") } else { Text("\(songs.count) songs") }
        }
    }

    private static let shown = 200

    // MARK: Reading

    private func read(_ url: URL) {
        problem = nil
        readingFile = true
        Task {
            defer { readingFile = false }
            switch await PlaylistFileReader.read(url) {
            case .shared(let file): shared = file
            case .list(let list): take(list)
            case .problem(let text): problem = text
            }
        }
    }

    private func take(_ list: SongList) {
        self.list = list
        name = list.name
        // Looked up where its links lead.
        let linked = Dictionary(grouping: list.entries.compactMap(\.linkedService), by: { $0 }).max { $0.value.count < $1.value.count }?.key
        if let linked, services.contains(linked) { service = linked }
    }

    /// Reads pictures one after another and puts their songs under the ones before. One that doesn't load is empty.
    private func readPictures(_ count: Int, _ picture: @escaping (Int) async -> Data) {
        problem = nil
        writing = false
        readingPictures = true
        Task {
            defer { readingPictures = false }
            var songs: [PlaylistFileEntry] = []
            var title: String?
            for index in 0..<count {
                let seen = SongListText.parse(await ScreenshotText.read(await picture(index)))
                songs = SongListText.joined(songs, seen.songs)
                title = title ?? seen.name
            }
            diag("transfer", "\(count) pictures read: \(songs.count) songs")
            guard !songs.isEmpty else {
                problem = String(localized: "No songs found in the picture. A screenshot of the list with titles and artists works best.", bundle: .app)
                return
            }
            let before = text.trimmingCharacters(in: .whitespacesAndNewlines)
            if name.isEmpty, let title { name = title }
            let known = before.isEmpty ? [] : SongListText.parse(before, titleFirst: titleFirst).songs
            let added = SongListText.text(of: Array(SongListText.joined(known, songs).dropFirst(known.count)), titleFirst: titleFirst)
            text = before.isEmpty ? added : before + "\n" + added
        }
    }

    private func paste(_ providers: [NSItemProvider]) {
        let images = providers.filter { $0.hasItemConformingToTypeIdentifier(UTType.image.identifier) }
        if !images.isEmpty { return readPictures(images.count) { await images[$0].imageData() } }
        Task {
            for provider in providers {
                guard let pasted = await provider.pastedText(), !pasted.isEmpty else { continue }
                text = text.isEmpty ? pasted : text + "\n" + pasted
            }
        }
    }

    private func find() {
        let title = [name.trimmingCharacters(in: .whitespacesAndNewlines), found.name ?? ""].first { !$0.isEmpty } ?? ""
        writing = false
        request = ConvertRequest(source: .list(SongList(name: title, entries: songs)), target: service)
    }
}

private extension PhotosPickerItem {
    func imageData() async -> Data { (try? await loadTransferable(type: Data.self)) ?? Data() }
}

private extension NSItemProvider {
    func imageData() async -> Data {
        await withCheckedContinuation { waiting in
            _ = loadDataRepresentation(forTypeIdentifier: UTType.image.identifier) { data, _ in waiting.resume(returning: data ?? Data()) }
        }
    }

    func pastedText() async -> String? {
        await withCheckedContinuation { waiting in
            _ = loadObject(ofClass: String.self) { text, _ in waiting.resume(returning: text) }
        }
    }
}
