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
    var isEmpty: Bool { mixes.isEmpty && tracks.isEmpty && items.isEmpty }

    /// What may be missing from the results, and why. Nil when everything was searched.
    var missing: String? {
        func names(_ ids: Set<ProviderID>) -> String {
            ProviderID.allCases.filter(ids.contains).map(\.displayName).formatted(.list(type: .and).locale(AppLanguage.locale))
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

extension AppModel {
    func searchYourMusic(_ query: String) async -> YourMusicResults {
        let words = YourMusicResults.words(query)
        guard !words.isEmpty else { return YourMusicResults() }

        var results = YourMusicResults()
        results.mixes = mixes.mixes.filter { YourMusicResults.matches(words, $0.title) }

        // Songs: own playlists first, then downloads, every liked song, then everything played (most played first).
        var songs = mixes.mixes.flatMap(\.tracks) + downloads.songs.map(\.track)
        let services = providers.filter(\.isSignedIn)
        for provider in services where provider.capabilities.contains(.like) {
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

        // Saved things on each service, all services at once.
        let tasks = services.map { provider in (provider.id, Task { await self.savedThings(on: provider) }) }
        for (id, task) in tasks {
            let (items, answered) = await task.value
            if !answered { results.unanswered.insert(id) }
            results.items += items.filter { item in
                switch item {
                case .track: false
                case .playlist(let p): YourMusicResults.matches(words, "\(p.title) \(p.owner ?? "")")
                case .album(let a): YourMusicResults.matches(words, "\(a.title) \(a.artistLine)")
                case .artist(let a): YourMusicResults.matches(words, a.name)
                }
            }
        }
        return results
    }

    /// A service's saved playlists, albums and artists (at most ten pages of each), and whether it answered for all of
    /// them. Whole lists are kept in the page cache until the library changes.
    private func savedThings(on provider: any MusicProvider) async -> (items: [MediaItem], answered: Bool) {
        var all: [MediaItem] = []
        var answered = true
        for kind in [LibraryKind.playlists, .albums, .artists] {
            let key = "library:yours:\(provider.id.rawValue):\(kind.rawValue)"
            if let known: [MediaItem] = cachedValue(key) { all += known; continue }
            guard let first = try? await provider.library(kind, continuation: nil) else { answered = false; continue }
            let rest = await PagedLoad<MediaItem>.rest(after: first.continuation, maxPages: 9, retries: 1) { token in
                let page = try await provider.library(kind, continuation: token)
                return (page.items, page.continuation)
            }
            let items = first.items + rest.items
            all += items
            if rest.end == .failed { answered = false } else { cache.set(items, for: key) }
        }
        return (all, answered)
    }
}

struct YourMusicContent: View {
    let query: String
    @Environment(AppModel.self) private var model
    @State private var results: YourMusicResults?
    /// The query `results` belong to.
    @State private var searched = ""
    @State private var tries = 0

    var body: some View {
        Group {
            if let results, searched == query {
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
        .task(id: "\(query)#\(model.likedSongs.revision)#\(tries)") {
            let found = await model.searchYourMusic(query)
            guard !Task.isCancelled else { return }
            results = found
            searched = query
        }
    }

    /// What was looked through, and what couldn't be.
    private func emptyText(_ results: YourMusicResults) -> Text {
        let looked = String(localized: "Your Music looks through your playlists, downloads, liked songs and everything you played.", bundle: .app)
        return Text(verbatim: [looked, results.missing].compactMap { $0 }.joined(separator: "\n\n"))
    }

    private func tryAgain() {
        model.refreshLikedSongs()
        tries += 1
    }

    private func list(_ results: YourMusicResults) -> some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                if !results.mixes.isEmpty || !results.items.isEmpty {
                    SectionTitle("Playlists, Albums and Artists")
                    ForEach(results.mixes) { mix in
                        NavigationLink(value: Route.mix(mix.id)) { MixRow(mix: mix) }
                            .buttonStyle(.plain)
                            .padding(.vertical, 6).padding(.horizontal, Metrics.gutter)
                    }
                    ScrollView(.horizontal) {
                        HStack(alignment: .top, spacing: 16) {
                            ForEach(results.items) { MediaCard(item: $0, width: 150) }
                        }
                        .padding(.horizontal, Metrics.gutter)
                    }
                    .scrollIndicators(.hidden)
                    .padding(.vertical, 8)
                }
                if !results.tracks.isEmpty {
                    SectionTitle("Songs")
                    ForEach(Array(results.tracks.enumerated()), id: \.element.id) { i, track in
                        SongRow(track: track, subtitle: track.artistLine, service: track.provider, showsDuration: true) {
                            model.play(Array(results.tracks[i...]), from: PlaybackContext(kind: .search, title: query))
                        }
                        .padding(.vertical, 6)
                        .padding(.horizontal, Metrics.gutter)
                    }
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
