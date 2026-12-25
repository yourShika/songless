import OpenMusicCore
import SwiftUI

/// Library › Your Files and its parts (docs/own-files.md). Windows: OwnFilesPage.
struct OwnListPage: View {
    let list: OwnList

    var body: some View {
        switch list {
        case .hidden: OwnHiddenPage()
        case .refused: OwnRefusedPage()
        default: OwnSongsPage(list: list)
        }
    }
}

/// Songs, albums and artists; an album's or an artist's songs; or those to look at.
struct OwnSongsPage: View {
    enum Kind { case songs, albums, artists }

    let list: OwnList
    @Environment(AppModel.self) private var model
    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @AppStorage(OwnSongsPage.sortKey) private var sort = OwnSort.added
    @State private var kind = Kind.songs
    @State private var text = ""
    @State private var listing: OwnListing?
    @State private var choice: OwnChoice?
    @State private var isMaking = false
    @State private var makesAgain = false

    static let sortKey = "own.sort"
    static var savedSort: OwnSort { OwnSort(rawValue: UserDefaults.standard.string(forKey: sortKey) ?? "") ?? .added }

    private var query: String { text.trimmingCharacters(in: .whitespacesAndNewlines) }
    private struct Wanted: Equatable { var version: Int, query: String, sort: OwnSort }

    private var title: String {
        switch list {
        case .album(_, let title): title
        case .artist(let name): name
        case .toCheck: String(localized: "To Check", bundle: .app)
        case .noArtist: String(localized: "Details Missing", bundle: .app)
        default: String(localized: "Your Files", bundle: .app)
        }
    }

    private var context: PlaybackContext { list.context(title: title) }

    var body: some View {
        let own = model.own
        let wanted = Wanted(version: own.version, query: query, sort: sort)
        page
            .navigationTitle(title)
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { toolbar }
            .modifier(OwnImporter(choice: $choice))
            .onAppear {
                // See All in Search.
                if list == .all, let asked = model.ownSearch {
                    text = asked
                    model.ownSearch = nil
                }
            }
            .task(id: wanted) { await make() }
    }

    /// One at a time, and once more for whatever changed meanwhile: while many files are copied the songs change several times
    /// a second.
    private func make() async {
        guard !isMaking else { return makesAgain = true }
        isMaking = true
        defer { isMaking = false }
        repeat {
            makesAgain = false
            let made = await OwnListing.make(model.own.library, list, sort: sort, search: query, now: OwnCenter.now)
            // A list of thousands isn't compared row by row for a movement.
            withAnimation(reduceMotion || listing == nil || made.tracks.count > 500 ? nil : .easeInOut(duration: 0.25)) { listing = made }
        } while makesAgain
    }

    @ViewBuilder
    private var page: some View {
        if let listing {
            if list == .all, listing.count == 0, model.own.run == nil {
                empty
            } else if list == .all {
                songs(listing).searchable(text: $text, placement: .navigationBarDrawer(displayMode: .automatic), prompt: Text("Find in \(title)"))
            } else {
                songs(listing)
            }
        } else {
            ProgressView().controlSize(.large).frame(maxWidth: .infinity, maxHeight: .infinity).background { ColorWash(color: .blue) }
        }
    }

    // MARK: Empty

    private var empty: some View {
        List {
            VStack(spacing: 18) {
                TileUnavailableView(title: "Your Files", symbol: "folder.fill", color: .blue,
                                    message: Text("Music files from this device, next to your music services.")) {
                    VStack(spacing: 10) {
                        Button { choice = .files } label: { Label("Add Files…", systemImage: "plus").onAccentLabel().frame(maxWidth: 260) }
                            .buttonStyle(.glassProminent)
                        Button { choice = .folder } label: { Label("Copy Songs from Folder…", systemImage: "folder.badge.plus").frame(maxWidth: 260) }
                            .buttonStyle(.glass)
                    }
                    .tint(Color.songless)
                }
                VStack(spacing: 8) {
                    Text("Songless copies the files. The originals stay as they are.")
                    Text("New songs in that folder don't come along by themselves. For that, put them in the Songless folder in the Files app.")
                }
                .font(.footnote)
                .foregroundStyle(.secondaryText)
                .multilineTextAlignment(.center)
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 24)
            .listRowBackground(Color.clear)
            .listRowSeparator(.hidden)
            Section { OwnResultRow() }.listRowBackground(Color.clear)
            Section { more(nil) }.listRowBackground(Color.clear)
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background { ColorWash(color: .blue) }
    }

    // MARK: Songs

    private func songs(_ listing: OwnListing) -> some View {
        List {
            Group {
                header(listing)
                    .listRowSeparator(.hidden)
                    .listRowInsets(EdgeInsets(top: 8, leading: Metrics.gutter, bottom: 14, trailing: Metrics.gutter))
                if list == .all {
                    OwnRunRow()
                    OwnResultRow()
                    if query.isEmpty { toLookAt(listing) }
                    Picker("Your Files", selection: $kind) {
                        Text("Songs").tag(Kind.songs)
                        Text("Albums").tag(Kind.albums)
                        Text("Artists").tag(Kind.artists)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .listRowSeparator(.hidden)
                }
                switch kind {
                case .songs: rows(listing)
                case .albums: albums(listing.albums)
                case .artists: artists(listing.artists)
                }
                if case .artist = list, !listing.albums.isEmpty {
                    Section { albums(listing.albums) } header: { Text("Albums") }
                }
                if list == .all, query.isEmpty { more(listing) }
            }
            .listRowBackground(Color.clear)
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .scrollDismissesKeyboard(.immediately)
        .background { ColorWash(color: .blue) }
        .collapsingTitle(title, after: 70)
    }

    private func header(_ listing: OwnListing) -> some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 16) {
                if case .album = list, let first = listing.tracks.first {
                    ArtworkView(artwork: first.artwork, points: 96).frame(width: 96, height: 96).clipShape(.rect(cornerRadius: 10))
                } else {
                    ColorTile(symbol: symbol, color: .blue, size: 72)
                }
                VStack(alignment: .leading, spacing: 4) {
                    Text(verbatim: title)
                        .font(list == .all ? .largeTitle.bold() : .title2.bold())
                        .lineLimit(list == .all ? 1 : 3)
                        .minimumScaleFactor(0.7)
                        .accessibilityAddTraits(.isHeader)
                    if case .album = list, let artist = listing.tracks.first?.artistLine, !artist.isEmpty {
                        Text(verbatim: artist).font(.subheadline)
                    }
                    if !listing.tracks.isEmpty {
                        Text(verbatim: OwnRowLabel.songs(listing.tracks.count)).font(.subheadline.weight(.semibold)).foregroundStyle(.secondaryText)
                    }
                }
            }
            switch list {
            case .toCheck:
                Text("Songless isn't sure about these. Choose the right match, or leave them as they are.").font(.subheadline).foregroundStyle(.secondaryText)
            case .noArtist:
                Text("The file doesn't say who the artist is, so Songless doesn't look for a match by itself.").font(.subheadline).foregroundStyle(.secondaryText)
            default:
                if !listing.tracks.isEmpty {
                    let isCurrent = model.isSource(context)
                    TintedPlayButtons(tint: PageTint(palette: nil, scheme: scheme), isCurrentPlaying: isCurrent && model.player.isPlaying,
                                      play: { if model.togglesHere(isCurrent) { model.player.togglePlayPause() } else { play(listing.tracks) } },
                                      shuffle: { play(listing.tracks, shuffled: true) })
                }
            }
        }
    }

    private var symbol: String {
        switch list {
        case .artist: "music.mic"
        case .toCheck: "questionmark"
        case .noArtist: "tag.fill"
        default: "folder.fill"
        }
    }

    @ViewBuilder
    private func toLookAt(_ listing: OwnListing) -> some View {
        if listing.toCheck > 0 { count("To Check", "questionmark.circle", listing.toCheck, .toCheck) }
        if listing.noArtist > 0 { count("Details Missing", "tag", listing.noArtist, .noArtist) }
    }

    private func count(_ title: LocalizedStringKey, _ symbol: String, _ number: Int, _ list: OwnList) -> some View {
        NavigationLink(value: Route.own(list)) {
            HStack {
                Label(title, systemImage: symbol)
                Spacer()
                Text(number, format: .number).foregroundStyle(.secondaryText).monospacedDigit()
            }
            .frame(minHeight: 30)
        }
    }

    @ViewBuilder
    private func rows(_ listing: OwnListing) -> some View {
        if listing.tracks.isEmpty {
            nothing("No Songs", "music.note")
        }
        ForEach(listing.tracks) { track in
            SongRow(track: track, source: context, subtitle: track.artistLine, showsDuration: true) {
                // What there is to do here is choosing the match.
                if list == .toCheck { model.ownMatching = track } else { play(listing.tracks, from: track) }
            }
            .swipeActions {
                Button("Remove from Songless", systemImage: "trash") { model.removeOwn([track.id]) }.tint(.red)
            }
        }
    }

    @ViewBuilder
    private func albums(_ albums: [OwnListing.Album]) -> some View {
        if albums.isEmpty { nothing("No Albums", "opticaldisc.fill") }
        ForEach(albums) { album in
            NavigationLink(value: Route.own(.album(album.id, title: album.title))) {
                HStack(spacing: 12) {
                    ArtworkView(artwork: album.first.artwork, points: 56).frame(width: 56, height: 56).clipShape(.rect(cornerRadius: 6))
                    VStack(alignment: .leading, spacing: 3) {
                        Text(verbatim: album.title).lineLimit(1)
                        Text(verbatim: [album.artist, OwnRowLabel.songs(album.count)].filter { !$0.isEmpty }.joined(separator: " · "))
                            .font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                    }
                }
            }
            .contextMenu { OwnGroupMenu(list: .album(album.id, title: album.title), title: album.title) }
        }
    }

    @ViewBuilder
    private func artists(_ artists: [OwnListing.Artist]) -> some View {
        if artists.isEmpty { nothing("No Artists", "music.mic") }
        ForEach(artists) { artist in
            NavigationLink(value: Route.own(.artist(artist.name))) {
                VStack(alignment: .leading, spacing: 3) {
                    Text(verbatim: artist.name).lineLimit(1)
                    Text(verbatim: OwnRowLabel.songs(artist.count)).font(.subheadline).foregroundStyle(.secondaryText)
                }
                .frame(minHeight: 40)
            }
            .contextMenu { OwnGroupMenu(list: .artist(artist.name), title: artist.name) }
        }
    }

    @ViewBuilder
    private func nothing(_ title: LocalizedStringKey, _ symbol: String) -> some View {
        Group {
            if query.isEmpty {
                TileUnavailableView(title: title, symbol: symbol, color: .blue)
            } else {
                TileUnavailableView(title: "No Results for “\(query)”", symbol: "magnifyingglass", message: Text("Check the spelling or try a new search."))
            }
        }
        .frame(maxWidth: .infinity, minHeight: 240)
        .listRowSeparator(.hidden)
    }

    private func play(_ tracks: [Track], from track: Track? = nil, shuffled: Bool? = nil) {
        // Those whose file is gone and that have no match stay out.
        let playable = tracks.filter { model.playsOwn($0) }
        guard !playable.isEmpty else {
            return model.show(AppModel.Toast(text: String(localized: "File not found.", bundle: .app), symbol: "nosign"))
        }
        model.play(playable, startAt: track.flatMap { track in playable.firstIndex { $0.id == track.id } }, shuffled: shuffled, from: context)
    }

    // MARK: Below the songs

    @ViewBuilder
    private func more(_ listing: OwnListing?) -> some View {
        let own = model.own
        let hidden = own.hidden.count, refused = own.refused.count
        Section {
            if hidden > 0 { count("Hidden", "eye.slash", hidden, .hidden) }
            if refused > 0 { count("Not Added", "exclamationmark.triangle", refused, .refused) }
            if own.inCloud > 0 {
                HStack {
                    Label(String(localized: "\(own.inCloud) files are only in the cloud", bundle: .app), systemImage: "icloud.and.arrow.down").foregroundStyle(.secondaryText)
                    Spacer()
                    Button("Try Again") { own.tryAgain() }.buttonStyle(.borderless).frame(minHeight: 44)
                }
            }
            Button { own.checkNow() } label: { Label("Check Now", systemImage: "arrow.clockwise") }
                .disabled(own.run != nil)
        }
        Section {
            if let listing, listing.count > 0 { OwnFetchRow(toFetch: listing.toFetch) }
            Toggle(isOn: Bindable(own).looksUp) { Label("Look Up Online", systemImage: "globe") }
                .tint(Color.songless)
            VStack(alignment: .leading, spacing: 6) {
                Text("Covers, lyrics and Canvas for your files. The services get title, artist, album and length, never the file.")
                if own.looksUp, model.isPrivateNow { Text("Paused in a Private Session.") }
                if listing != nil { Text("Songless copies the files. The originals stay as they are.") }
            }
            .font(.footnote)
            .foregroundStyle(.secondaryText)
            .listRowSeparator(.hidden)
        }
    }

    // MARK: Toolbar

    @ToolbarContentBuilder
    private var toolbar: some ToolbarContent {
        ToolbarItemGroup(placement: .topBarTrailing) {
            if list == .all, let listing, listing.count > 0 || model.own.run != nil {
                Menu("Add Files…", systemImage: "plus") {
                    Button("Add Files…", systemImage: "doc.badge.plus") { choice = .files }
                    Button("Copy Songs from Folder…", systemImage: "folder.badge.plus") { choice = .folder }
                }
            }
            if let listing, !listing.tracks.isEmpty {
                Menu {
                    if !isAlbum {
                        Picker("Sort By", selection: $sort) {
                            Text("Recently Added").tag(OwnSort.added)
                            Text("Title").tag(OwnSort.title)
                            Text("Artist").tag(OwnSort.artist)
                            Text("Album").tag(OwnSort.album)
                        }
                    }
                    OwnSongsMenu(title: title, tracks: listing.tracks, context: context)
                } label: {
                    Label("More", systemImage: "ellipsis")
                }
            }
        }
    }

    private var isAlbum: Bool { if case .album = list { true } else { false } }
}

extension OwnList {
    /// What a list of Your Files plays from. Each has an id of its own: an album, its artist and a list of the library can
    /// have one name. Windows: `OwnFiles.ContextOf`.
    @MainActor func context(title: String) -> PlaybackContext {
        let all = SuggestionCenter.ownFilesID
        let id = switch self {
        case .all: all
        case .album(let key, _): "\(all):album:\(key)"
        case .artist(let name): "\(all):artist:\(OwnListing.fold(name))"
        case .toCheck: "\(all):toCheck"
        case .noArtist: "\(all):noArtist"
        case .hidden: "\(all):hidden"
        case .refused: "\(all):refused"
        }
        return PlaybackContext(kind: .library, id: id, title: title)
    }
}

/// The menu of an album or artist in the list: its songs are looked up when something is chosen.
private struct OwnGroupMenu: View {
    let list: OwnList
    let title: String
    @Environment(AppModel.self) private var model

    var body: some View {
        Button("Play", systemImage: "play") { with { model.play($0, from: list.context(title: title)) } }
        Button("Shuffle", systemImage: "shuffle") { with { model.play($0, shuffled: true, from: list.context(title: title)) } }
        Divider()
        Button("Play Next", systemImage: "text.line.first.and.arrowtriangle.forward") { with { model.playNext($0, from: list.context(title: title)) } }
        Button("Add to Queue", systemImage: "text.line.last.and.arrowtriangle.forward") { with { model.addToQueue($0, from: list.context(title: title)) } }
        Menu("Add to Playlist", systemImage: "text.badge.plus") {
            Button("New Playlist…", systemImage: "plus") { with { model.newMix(tracks: $0) } }
            if !model.mixesToAddTo.isEmpty {
                Section("Songless Playlists") {
                    ForEach(model.mixesToAddTo) { mix in Button(mix.title) { with { model.add($0, toMix: mix.id) } } }
                }
            }
        }
        Button("Select Songs…", systemImage: "checkmark.circle") { with { songs in
            model.songSelection = SongSelection(title: title, source: .list { AppModel.TrackList(tracks: songs) })
        } }
    }

    private func with(_ action: @escaping @MainActor ([Track]) -> Void) {
        let library = model.own.library, list = list
        Task {
            let songs = await OwnListing.make(library, list, sort: .album, search: "", now: OwnCenter.now).tracks
            if !songs.isEmpty { action(songs) }
        }
    }
}

// MARK: Progress

/// What is copied or read now, with Cancel. Nothing while there is nothing to do.
struct OwnRunRow: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let run = model.own.run {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text(verbatim: Self.text(run)).font(.subheadline.weight(.semibold)).monospacedDigit()
                    Spacer()
                    if run.step != .reading { Button("Cancel") { model.own.stopAdding() }.buttonStyle(.borderless).font(.subheadline).frame(minHeight: 32) }
                }
                if run.total > 0 { ProgressView(value: Double(min(run.done, run.total)), total: Double(run.total)).tint(Color.songless) } else { ProgressView() }
                if run.step == .copying {
                    Text("Copying pauses when you leave Songless and goes on when you come back.").font(.footnote).foregroundStyle(.secondaryText)
                }
            }
            .padding(.vertical, 4)
            .accessibilityElement(children: .contain)
        }
    }

    static func text(_ run: OwnCenter.Run) -> String {
        switch run.step {
        case .measuring: String(localized: "Checking how much space the copies need…", bundle: .app)
        case .copying: String(localized: "Copying: \(run.done) of \(run.total)", bundle: .app)
        case .reading: String(localized: "\(run.done) of \(run.total) read", bundle: .app)
        }
    }
}

/// "780 songs added, 20 files not added", with Add to Playlist for the new ones.
struct OwnResultRow: View {
    /// Shown where files are chosen for a playlist: only when some didn't get in, and without the way to other pages.
    var mix: UUID?
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let own = model.own
        if own.run == nil, let result = own.result, mix == nil || result.mix == mix && (result.refused > 0 || result.isFull || result.isStopped), let text = Self.text(result) {
            VStack(alignment: .leading, spacing: 8) {
                HStack(alignment: .top) {
                    Text(verbatim: text).font(.subheadline.weight(.semibold))
                    Spacer()
                    Button("Dismiss", systemImage: "xmark") { withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.2)) { own.result = nil } }
                        .labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(.secondaryText).frame(minWidth: 44, minHeight: 32)
                }
                if result.isStopped {
                    Text("Copying stopped. Choose the same files or folder again: only what's missing is copied.").font(.footnote).foregroundStyle(.secondaryText)
                }
                if mix == nil, !result.new.isEmpty {
                    OwnPlaylistMenu(tracks: result.new.compactMap(own.library.track)).buttonStyle(.borderless).font(.subheadline).frame(minHeight: 32)
                }
            }
            .padding(.vertical, 4)
            if mix == nil, result.refused > 0 { NavigationLink(value: Route.own(.refused)) { Label("Not Added", systemImage: "exclamationmark.triangle") } }
        }
    }

    private static func text(_ result: OwnCenter.Added) -> String? {
        var parts: [String] = []
        if !result.new.isEmpty { parts.append(String(localized: "\(result.new.count) songs added", bundle: .app)) }
        if result.refused > 0 { parts.append(String(localized: "\(result.refused) files not added", bundle: .app)) }
        if result.isFull { parts.append(String(localized: "Your Files holds 20,000 songs at most.", bundle: .app)) }
        if parts.isEmpty, !result.known.isEmpty, !result.isStopped { parts.append(String(localized: "Nothing new: these songs are already in Your Files.", bundle: .app)) }
        if parts.isEmpty, !result.isStopped { return nil }
        return parts.joined(separator: ", ")
    }
}

/// Get Covers and Lyrics: the button, how far it is, and what it found.
private struct OwnFetchRow: View {
    let toFetch: Int
    @Environment(AppModel.self) private var model

    var body: some View {
        let own = model.own
        VStack(alignment: .leading, spacing: 8) {
            if let fetching = own.fetching {
                HStack {
                    Label("Get Covers and Lyrics", systemImage: "sparkles")
                    Spacer()
                    if fetching.total > 0 { Text("\(fetching.done) of \(fetching.total)").foregroundStyle(.secondaryText).monospacedDigit() }
                }
                ProgressView(value: Double(min(fetching.done, fetching.total)), total: Double(max(1, fetching.total))).tint(Color.songless)
                if let note = note(own) { Text(verbatim: note).font(.footnote).foregroundStyle(.secondaryText) }
                HStack(spacing: 24) {
                    Button(fetching.isPaused ? "Continue" : "Pause") { own.pauseFetching(!fetching.isPaused) }
                    Button("Cancel") { own.stopFetching() }
                }
                .buttonStyle(.borderless)
                .font(.subheadline)
                .frame(minHeight: 32)
            } else {
                Button { own.fetch() } label: { Label("Get Covers and Lyrics", systemImage: "sparkles") }
                    .disabled(!own.looksUp || toFetch == 0)
                if let found = own.fetched {
                    Text(verbatim: found.covers + found.lyrics == 0 ? String(localized: "No new covers or lyrics found.", bundle: .app)
                         : String(localized: "\(found.covers) covers and \(found.lyrics) lyrics found", bundle: .app))
                        .font(.footnote).foregroundStyle(.secondaryText)
                }
            }
            Text("Canvas comes the first time you play a song.").font(.footnote).foregroundStyle(.secondaryText)
        }
        .padding(.vertical, 4)
    }

    /// Why it isn't going on.
    private func note(_ own: OwnCenter) -> String? {
        if model.isPrivateNow { return String(localized: "Paused in a Private Session.", bundle: .app) }
        if model.downloads.isOffline { return String(localized: "Waiting for connection", bundle: .app) }
        guard let until = own.restsUntil, until > Date() else { return nil }
        return String(localized: "A service asked for a break. Songless goes on at \(until.formatted(.dateTime.hour().minute().locale(AppLanguage.locale))).", bundle: .app)
    }
}

// MARK: Hidden and Not Added

private struct OwnHiddenPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let songs = model.own.hidden
        List {
            if songs.isEmpty {
                TileUnavailableView(title: "No Songs", symbol: "eye.slash.fill", color: .blue)
                    .frame(maxWidth: .infinity, minHeight: 320).listRowSeparator(.hidden).listRowBackground(Color.clear)
            }
            ForEach(songs) { song in
                let track = song.track
                HStack(spacing: 12) {
                    ArtworkView(artwork: track.artwork, points: 44).frame(width: 44, height: 44).clipShape(.rect(cornerRadius: 6))
                    VStack(alignment: .leading, spacing: 3) {
                        Text(track.displayTitle).lineLimit(1)
                        if !track.artists.isEmpty { Text(track.artistLine).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1) }
                    }
                    Spacer(minLength: 8)
                    Button("Show Again") { withAnimation { model.own.showAgain([song.id]) } }.buttonStyle(.borderless).frame(minHeight: 44)
                }
                .listRowBackground(Color.clear)
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background { ColorWash(color: .blue) }
        .navigationTitle("Hidden")
        .navigationBarTitleDisplayMode(.inline)
    }
}

private struct OwnRefusedPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let files = model.own.refused
        List {
            OwnRunRow().listRowBackground(Color.clear)
            ForEach(Array(files.enumerated()), id: \.offset) { _, file in
                VStack(alignment: .leading, spacing: 3) {
                    Text(verbatim: file.name).lineLimit(2).truncationMode(.middle)
                    Text(verbatim: AppModel.ownText(file.why)).font(.subheadline).foregroundStyle(.secondaryText)
                }
                .accessibilityElement(children: .combine)
                .listRowBackground(Color.clear)
            }
            Button { model.own.tryAgain() } label: { Label("Try Again", systemImage: "arrow.clockwise") }
                .disabled(model.own.run != nil)
                .listRowBackground(Color.clear)
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background { ColorWash(color: .blue) }
        .navigationTitle("Not Added")
        .navigationBarTitleDisplayMode(.inline)
    }
}
