import OpenMusicCore
import SwiftUI

/// Search › Your Music: the query in what is already yours — Songless playlists and their songs, downloads, liked
/// songs, saved albums and playlists on each service, and everything played (History, Stats).
struct YourMusicResults {
    var mixes: [Mix] = []
    var tracks: [Track] = []
    var items: [MediaItem] = []
    /// Services that didn't answer, so something of theirs may be missing.
    var unanswered: Set<ProviderID> = []
    /// Services whose liked songs are still being read for the first time.
    var reading: Set<ProviderID> = []
    /// Songs found by a line of their lyrics.
    var lines: [LyricsLibrary.Found] = []
    var isEmpty: Bool { mixes.isEmpty && tracks.isEmpty && items.isEmpty && lines.isEmpty }

    /// What may be missing from the results, and why. Nil when everything was searched.
    var missing: String? {
        func names(_ ids: Set<ProviderID>) -> String {
            ProviderID.everySource.filter(ids.contains).map(\.displayName).formatted(.list(type: .and).locale(AppLanguage.locale))
        }
        if !unanswered.isEmpty { return String(localized: "No answer from \(names(unanswered)): some of your music there may be missing here.", bundle: .app) }
        if !reading.isEmpty { return String(localized: "Your liked songs on \(names(reading)) are still being read. More may show up in a moment.", bundle: .app) }
        return nil
    }

    /// The songs that match, each once, at most 200.
    nonisolated static func songs(_ songs: [Track], matching words: [String]) -> [Track] {
        var seen = Set<String>()
        var out: [Track] = []
        for t in songs where matches(words, "\(t.title) \(t.artistLine) \(t.album?.title ?? "")") && seen.insert(t.id).inserted {
            out.append(t)
            if out.count == 200 { break }
        }
        return out
    }

    /// Every word of the query appears in the text (case and accents ignored).
    nonisolated static func matches(_ words: [String], _ text: String) -> Bool {
        let folded = text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
        return words.allSatisfy { folded.contains($0) }
    }

    static func words(_ query: String) -> [String] {
        query.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
            .split(whereSeparator: \.isWhitespace).map(String.init)
    }
}

/// Saved things read from a service, and whether it answered to the end.
typealias SavedThings = (items: [MediaItem], answered: Bool)
typealias SavedRead = Task<SavedThings, Never>

extension AppModel {
    /// The listener's playlists and songs that match, from what is on this iPhone: asks no service anything.
    func yourSongs(_ query: String) async -> YourMusicResults {
        let words = YourMusicResults.words(query)
        guard !words.isEmpty else { return YourMusicResults() }

        var results = YourMusicResults()
        results.mixes = mixes.mixes.filter { YourMusicResults.matches(words, $0.title) }

        // Songs: own playlists first, then downloads, the listener's own files, every liked song, then everything played (most played first).
        var songs = mixes.mixes.flatMap(\.tracks) + downloads.songs.map(\.track)
        songs += await own.found(query)
        for provider in providers where provider.isSignedIn && provider.capabilities.contains(.like) {
            songs += likedSongs.tracks(provider.id)
            guard !likedSongs.isComplete(provider.id) else { continue }
            if likedSongs.failed.contains(provider.id) { results.unanswered.insert(provider.id) } else { results.reading.insert(provider.id) }
        }
        var counts: [String: Int] = [:]
        var byID: [String: Track] = [:]
        for play in playLog.plays {
            counts[play.track.id, default: 0] += 1
            byID[play.track.id] = play.track
        }
        for play in player.recentlyPlayed { byID[play.track.id] = byID[play.track.id] ?? play.track }
        songs += byID.values.sorted { counts[$0.id, default: 0] > counts[$1.id, default: 0] }
        // Thousands of songs: off the main actor.
        results.tracks = await Task.detached(priority: .userInitiated) { [songs] in YourMusicResults.songs(songs, matching: words) }.value
        return results
    }

    /// The saved playlists, albums and artists that match, all services at once, and the services that didn't answer.
    func yourSavedThings(_ query: String) async -> (items: [MediaItem], unanswered: Set<ProviderID>) {
        let words = YourMusicResults.words(query)
        guard !words.isEmpty else { return ([], []) }
        let accounts = signedInAccounts
        let tasks = providers.filter(\.isSignedIn).map { provider in
            Task { (provider.id, await self.savedThings(on: provider, account: accounts[provider.id] ?? "")) }
        }
        return await withTaskCancellationHandler {
            var items: [MediaItem] = []
            var unanswered: Set<ProviderID> = []
            for task in tasks {
                let (id, found) = await task.value
                if !found.answered { unanswered.insert(id) }
                items += found.items.filter { item in
                    switch item {
                    case .track: false
                    case .playlist(let p): YourMusicResults.matches(words, "\(p.title) \(p.owner ?? "")")
                    case .album(let a): YourMusicResults.matches(words, "\(a.title) \(a.artistLine)")
                    case .artist(let a): YourMusicResults.matches(words, a.name)
                    }
                }
            }
            return (items, unanswered)
        } onCancel: {
            for task in tasks { task.cancel() }
        }
    }

    private static let savedKinds = [LibraryKind.playlists, .albums, .artists]

    private static func savedKey(_ kind: LibraryKind, _ id: ProviderID, _ account: String) -> String {
        "yours:\(id.rawValue):\(kind.rawValue):\(account)"
    }

    /// A service's saved playlists, albums and artists, one list after the other. A cancelled search asks for no
    /// further list.
    private func savedThings(on provider: any MusicProvider, account: String) async -> SavedThings {
        var all: SavedThings = ([], true)
        for kind in Self.savedKinds {
            guard !Task.isCancelled else { return (all.items, false) }
            let found = await saved(kind, on: provider, account: account)
            all.items += found.items
            if !found.answered { all.answered = false }
        }
        return all
    }

    /// One of those lists (at most ten pages). It is read once, also for searches that come meanwhile, and then kept in
    /// the page cache; what is saved or removed here goes into it (`noteSavedThings`).
    private func saved(_ kind: LibraryKind, on provider: any MusicProvider, account: String) async -> SavedThings {
        let key = Self.savedKey(kind, provider.id, account)
        if let known: [MediaItem] = cachedValue(key) { return (known, true) }
        if let running = savedReads[key] { return await running.value }
        let read = SavedRead {
            let first: Page<MediaItem>
            do { first = try await provider.library(kind, continuation: nil) } catch {
                YouTubePageCheck.tell(ifIn: [error])
                return ([], false)
            }
            let rest = await PagedLoad<MediaItem>.rest(after: first.continuation, maxPages: 9, retries: 1) { token in
                let page = try await provider.library(kind, continuation: token)
                return (page.items, page.continuation)
            }
            return (first.items + rest.items, rest.end != .failed)
        }
        savedReads[key] = read
        let found = await read.value
        // Changed or forgotten meanwhile: the next search reads it again.
        if savedReads[key] == read {
            savedReads[key] = nil
            if found.answered { cache.set(found.items, for: key) }
        }
        return found
    }

    /// An album, artist or playlist saved or removed here goes into the list kept of them. A like changes none of them.
    func noteSavedThings(_ edit: LibraryEdit) {
        guard let kind = Self.savedKinds.first(where: { edit.belongs(in: $0) }),
              let account = signedInAccounts[edit.item.provider] else { return }
        let key = Self.savedKey(kind, edit.item.provider, account)
        savedReads[key] = nil
        if let known: [MediaItem] = cachedValue(key) { cache.set(edit.applied(to: known), for: key) }
    }

    /// The sign-ins changed.
    func forgetSavedThings() {
        savedReads = [:]
        cache.invalidate(prefix: "yours:")
    }
}

struct YourMusicContent: View {
    let query: String
    @Environment(AppModel.self) private var model
    /// What this iPhone knows itself: there at once.
    @State private var songs: YourMusicResults?
    /// The query `songs` belong to.
    @State private var searched = ""
    /// The services' playlists, albums and artists, once they answered.
    @State private var saved: (items: [MediaItem], unanswered: Set<ProviderID>) = ([], [])
    @State private var savedFor: String?
    @State private var tries = 0

    /// The services are still being asked.
    private var asking: Bool { savedFor != query }

    private var results: YourMusicResults? {
        guard var results = songs, searched == query else { return nil }
        if !asking {
            results.items = saved.items
            results.unanswered.formUnion(saved.unanswered)
        }
        return results
    }

    var body: some View {
        Group {
            if let results, !(results.isEmpty && asking) {
                if results.isEmpty {
                    TileUnavailableView(title: "Nothing of Yours Matches “\(query)”", symbol: "magnifyingglass",
                                        message: emptyText(results)) {
                        if !results.unanswered.isEmpty {
                            Button("Try Again") { tryAgain() }.buttonStyle(.glass)
                        }
                    }
                } else {
                    list(results)
                }
            } else {
                ProgressView().frame(maxWidth: .infinity, minHeight: 200)
            }
        }
        // Again when more liked songs are known.
        .task(id: "\(query)#\(model.likedSongs.revision)#\(model.own.version)#\(tries)") {
            var found = await model.yourSongs(query)
            guard !Task.isCancelled else { return }
            func show() {
                songs = found
                searched = query
            }
            // What is found by name is there at once.
            if !found.isEmpty { show() }
            found.lines = await model.songsByLyrics(query)
            if !Task.isCancelled { show() }
        }
        // Again when the sign-ins changed.
        .task(id: "\(query)#\(model.refreshTick)#\(tries)") {
            let found = await model.yourSavedThings(query)
            guard !Task.isCancelled else { return }
            saved = found
            savedFor = query
        }
    }

    /// What was looked through, and what couldn't be.
    private func emptyText(_ results: YourMusicResults) -> Text {
        let looked = String(localized: "Your Music looks through your playlists, downloads, your files, liked songs and everything you played.", bundle: .app)
        return Text(verbatim: [looked, results.missing].compactMap { $0 }.joined(separator: "\n\n"))
    }

    private func tryAgain() {
        model.refreshLikedSongs()
        tries += 1
    }

    private func list(_ results: YourMusicResults) -> some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                if !results.mixes.isEmpty || !results.items.isEmpty || asking {
                    SectionTitle("Playlists, Albums and Artists")
                    ForEach(results.mixes) { mix in
                        NavigationLink(value: Route.mix(mix.id)) { MixRow(mix: mix) }
                            .buttonStyle(.plain)
                            .padding(.vertical, 6).padding(.horizontal, Metrics.gutter)
                    }
                    if asking {
                        ProgressView().frame(maxWidth: .infinity).padding(.vertical, 16)
                    } else {
                        ScrollView(.horizontal) {
                            HStack(alignment: .top, spacing: 16) {
                                ForEach(results.items) { MediaCard(item: $0, width: 150) }
                            }
                            .padding(.horizontal, Metrics.gutter)
                        }
                        .scrollIndicators(.hidden)
                        .padding(.vertical, 8)
                    }
                }
                if !results.tracks.isEmpty {
                    SectionTitle("Songs")
                    ForEach(Array(results.tracks.enumerated()), id: \.element.id) { i, track in
                        SongRow(track: track, source: nil, subtitle: track.artistLine, service: track.provider, showsDuration: true) {
                            model.play(Array(results.tracks[i...]), startAt: 0, from: PlaybackContext(kind: .search, title: query))
                        }
                        .padding(.vertical, 6)
                        .padding(.horizontal, Metrics.gutter)
                    }
                }
                if !results.lines.isEmpty {
                    SectionTitle("In the Lyrics")
                    LyricsHits(found: results.lines, query: query)
                }
                if let missing = results.missing {
                    VStack(alignment: .leading, spacing: 8) {
                        Text(missing).foregroundStyle(.secondaryText)
                        if !results.unanswered.isEmpty { Button("Try Again") { tryAgain() } }
                    }
                    .font(.footnote)
                    .padding(.horizontal, Metrics.gutter)
                    .padding(.top, 18)
                }
            }
            .padding(.top, 8)
            .padding(.bottom, 24)
        }
        .scrollDismissesKeyboard(.immediately)
    }
}

private struct SectionTitle: View {
    let title: LocalizedStringKey
    init(_ title: LocalizedStringKey) { self.title = title }

    var body: some View {
        Text(title)
            .font(.title3.weight(.bold))
            .padding(.horizontal, Metrics.gutter)
            .padding(.top, 14)
            .padding(.bottom, 4)
    }
}
