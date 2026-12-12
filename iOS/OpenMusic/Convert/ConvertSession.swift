import Foundation
import Observation
import OpenMusicCore

/// What Convert Playlist starts from: an album or playlist on a service, or one of the listener's own playlists.
enum ConvertSource: Hashable {
    case item(MediaItem)
    case mix(UUID)
}

/// The "Convert Playlist" sheet's request.
struct ConvertRequest: Identifiable {
    let id = UUID()
    let source: ConvertSource
}

/// One song of the source and what it becomes on the target.
struct ConvertRow: Identifiable {
    /// Its place in the source (a playlist can hold a song twice).
    let id: Int
    let source: Track
    /// The target's search results, best first.
    var candidates: [ConvertCandidate] = []
    /// How sure the first search was; decides the group the row shows in.
    var confidence: SongMatching.Confidence = .notFound
    /// The song that goes into the new playlist. May come from another service (only a Songless Playlist holds it).
    var choice: Track?
    var skipped = false
    /// The choice was made in an earlier conversion.
    var remembered = false
    /// The search failed (network), not "nothing found".
    var failed = false

    var isIncluded: Bool { !skipped && choice != nil }
}

struct ConvertCandidate: Identifiable, Hashable {
    let track: Track
    let score: SongMatching.Score
    var id: String { track.id }
}

/// Matches a playlist's songs on another service, lets the listener check the unsure ones, and makes the new playlist.
///
/// Matching runs a few searches at once on the main actor (the providers do their network work off it). Each song is
/// searched by its name, version words and main artist; candidates are scored by `SongMatching` (title, artists,
/// length, and live/remix/acoustic/… must agree). Choices are remembered per song and target (`ConvertMemory`), so
/// converting the same or an updated playlist again starts from them.
@MainActor
@Observable
final class ConvertSession {
    enum Phase: Equatable {
        case choosing, loading, matching, review, creating
        case failed(String)
    }

    let source: ConvertSource
    @ObservationIgnored private let model: AppModel
    private(set) var phase: Phase = .choosing
    /// The service the songs are matched on. Nil until chosen.
    private(set) var target: ProviderID?
    private(set) var rows: [ConvertRow] = []
    /// Songs matched so far, for the progress bar.
    private(set) var matched = 0
    /// Make a Songless Playlist from the matches (it can hold songs from other services too).
    var saveAsMix = false
    var name: String
    /// Adds "(from Spotify)" to the new playlist's name.
    var namesOrigin = false
    @ObservationIgnored private var work: Task<Void, Never>?

    init(source: ConvertSource, model: AppModel) {
        self.source = source
        self.model = model
        name = Self.title(of: source, model: model)
    }

    static func title(of source: ConvertSource, model: AppModel) -> String {
        switch source {
        case .item(let item): item.title
        case .mix(let id): model.mixes.mix(id)?.title ?? String(localized: "Playlist", bundle: .app)
        }
    }

    /// The service the source lives on; nil for the listener's own playlists.
    var sourceProvider: ProviderID? {
        if case .item(let item) = source { return item.provider }
        return nil
    }

    /// Why a service can't take the new playlist, or nil when it can.
    func unavailableReason(_ id: ProviderID) -> String? {
        guard let provider = model.provider(id) else { return String(localized: "Not available", bundle: .app) }
        if id == sourceProvider { return String(localized: "The playlist is already on \(id.displayName).", bundle: .app) }
        guard provider.isSignedIn else { return String(localized: "Sign in to \(id.displayName) in Settings first.", bundle: .app) }
        guard provider.capabilities.contains(.playlistEditing) else {
            return String(localized: "\(id.displayName) doesn't let Songless make playlists.", bundle: .app)
        }
        return nil
    }

    /// The name the new playlist gets.
    var finalName: String {
        let base = name.trimmingCharacters(in: .whitespacesAndNewlines)
        let named = base.isEmpty ? Self.title(of: source, model: model) : base
        guard namesOrigin else { return named }
        let origin = sourceProvider?.displayName ?? "Songless"
        return String(localized: "\(named) (from \(origin))", bundle: .app)
    }

    // MARK: Matching

    /// Starts converting to a service (match, then review) or into a Songless Playlist (copied as it is).
    func start(_ target: ProviderID?) {
        work?.cancel()
        self.target = target
        phase = .loading
        work = Task {
            guard let tracks = await loadSource(), !Task.isCancelled else { return }
            guard !tracks.isEmpty else {
                phase = .failed(String(localized: "This playlist has no songs.", bundle: .app))
                return
            }
            guard let target else {
                // A Songless Playlist holds songs from every service: nothing to match.
                let mix = model.mixes.create(title: finalName, tracks: tracks)
                diag("convert", "\(tracks.count) songs copied into Songless playlist \(mix.id.uuidString.prefix(8))")
                finish(.mix(mix.id), text: String(localized: "Created \(mix.title)", bundle: .app))
                return
            }
            rows = tracks.enumerated().map { ConvertRow(id: $0.offset, source: $0.element) }
            matched = 0
            phase = .matching
            diag("convert", "matching \(tracks.count) songs from \(sourceProvider?.displayName ?? "Songless") on \(target.displayName)")
            await match(on: target)
            guard !Task.isCancelled else { return }
            let counts = Dictionary(grouping: rows, by: \.confidence).mapValues(\.count)
            diag("convert", "matched: \(counts[.confident] ?? 0) sure, \(counts[.unsure] ?? 0) unsure, \(counts[.notFound] ?? 0) not found, \(rows.filter(\.failed).count) failed")
            phase = .review
        }
    }

    func cancel() {
        work?.cancel()
        work = nil
    }

    private func loadSource() async -> [Track]? {
        switch source {
        case .mix(let id):
            return model.mixes.mix(id)?.tracks
        case .item(let item):
            guard let list = await model.allTracks(for: item) else {
                guard !Task.isCancelled else { return nil }
                phase = .failed(String(localized: "Couldn't load the songs.", bundle: .app))
                return nil
            }
            guard await model.confirmed(list) else {
                guard !Task.isCancelled else { return nil }
                phase = .choosing
                return nil
            }
            return list.tracks
        }
    }

    /// A few searches at once: enough to be quick, few enough that the services don't refuse (Spotify rate-limits).
    private func match(on target: ProviderID) async {
        nextRow = 0
        // YouTube Music: two at a time (a block of this network costs far more than a slower convert).
        let lanes = target == .spotify ? 3 : target == .youtubeMusic ? 2 : 4
        await withDiscardingTaskGroup { group in
            for _ in 0..<lanes {
                group.addTask { await self.lane(on: target) }
            }
        }
    }

    /// One of the parallel searches: takes the next song until none are left.
    private func lane(on target: ProviderID) async {
        while !Task.isCancelled {
            guard let i = takeRow() else { return }
            await matchRow(i, on: target)
            matched += 1
        }
    }

    @ObservationIgnored private var nextRow = 0

    private func takeRow() -> Int? {
        guard nextRow < rows.count else { return nil }
        defer { nextRow += 1 }
        return nextRow
    }

    private func matchRow(_ i: Int, on target: ProviderID) async {
        let song = rows[i].source
        // Already on the target: nothing to look for.
        if song.provider == target {
            rows[i].choice = song
            rows[i].confidence = .confident
            return
        }
        if let memory = ConvertMemory.shared.choice(for: song, on: target) {
            rows[i].choice = memory.track
            rows[i].skipped = memory.track == nil
            rows[i].confidence = .confident
            rows[i].remembered = true
            return
        }
        do {
            var results = try await search(SongMatching.query(for: song), on: target)
            guard !Task.isCancelled, rows.indices.contains(i), rows[i].source == song else { return }
            var (ranked, confidence) = SongMatching.rank(results, for: song)
            if confidence != .confident {
                // A second, plainer search: the name alone with the main artist (no version words, no extras).
                let plain = ([SongMatching.parts(song.title).base, song.artists.first.map { SongMatching.normalize($0.name) }]
                    .compactMap { $0 }).joined(separator: " ")
                if !plain.isEmpty, let more = try? await search(plain, on: target), !more.isEmpty {
                    results += more
                    (ranked, confidence) = SongMatching.rank(results, for: song)
                }
                guard !Task.isCancelled, rows.indices.contains(i), rows[i].source == song else { return }
            }
            rows[i].candidates = ranked.prefix(8)
                .filter { $0.score.value >= SongMatching.candidateScore / 2 }
                .map { ConvertCandidate(track: $0.track, score: $0.score) }
            rows[i].confidence = confidence
            rows[i].choice = confidence == .notFound ? nil : ranked.first?.track
        } catch is CancellationError {
        } catch {
            guard rows.indices.contains(i), rows[i].source == song else { return }
            rows[i].failed = true
            rows[i].confidence = .notFound
            diag("convert", "search failed for \(song.title): \(error.localizedDescription)")
        }
    }

    /// Songs on `target` for a query; waits and tries again when the service says "too many requests".
    func search(_ query: String, on target: ProviderID) async throws -> [Track] {
        guard let provider = model.provider(target) else { return [] }
        var wait = 2.0
        for attempt in 0..<4 {
            do {
                return try await provider.search(query, scope: .songs).tracks
            } catch ProviderError.rateLimited where attempt < 3 {
                diag("convert", "\(target.displayName) asks to slow down; waiting \(Int(wait)) s")
                try await Task.sleep(for: .seconds(wait))
                wait *= 2
            }
        }
        return []
    }

    // MARK: Choices

    func choose(_ track: Track, for rowID: Int) {
        guard let i = rows.firstIndex(where: { $0.id == rowID }) else { return }
        rows[i].choice = track
        rows[i].skipped = false
        rows[i].remembered = false
    }

    func setSkipped(_ skipped: Bool, for rowID: Int) {
        guard let i = rows.firstIndex(where: { $0.id == rowID }) else { return }
        rows[i].skipped = skipped
    }

    func row(_ id: Int) -> ConvertRow? { rows.first { $0.id == id } }

    func group(_ confidence: SongMatching.Confidence) -> [ConvertRow] { rows.filter { $0.confidence == confidence } }

    /// Chosen songs from a service other than the target: only a Songless Playlist can hold them.
    var foreignCount: Int {
        guard let target else { return 0 }
        return rows.filter { $0.isIncluded && $0.choice?.provider != target }.count
    }

    /// What goes into the new playlist, in the source's order.
    var included: [Track] {
        rows.compactMap { row in
            guard row.isIncluded, let choice = row.choice else { return nil }
            if !saveAsMix, let target, choice.provider != target { return nil }
            return choice
        }
    }

    // MARK: Create

    func create() {
        guard let target, phase == .review else { return }
        let tracks = included
        guard !tracks.isEmpty else { return }
        phase = .creating
        remember(on: target)
        work = Task {
            if saveAsMix {
                let mix = model.mixes.create(title: finalName, tracks: tracks)
                diag("convert", "created Songless playlist with \(tracks.count) songs")
                finish(.mix(mix.id), text: String(localized: "Created \(mix.title)", bundle: .app))
                return
            }
            guard let provider = model.provider(target) else { return }
            do {
                let origin = sourceProvider?.displayName ?? "Songless"
                let playlist = try await provider.createPlaylist(title: finalName,
                                                                 description: String(localized: "Converted from \(origin) with Songless.", bundle: .app))
                let size = provider.playlistEditBatchSize ?? 50
                for start in stride(from: 0, to: tracks.count, by: size) {
                    try Task.checkCancellation()
                    try await provider.add(Array(tracks[start..<min(tracks.count, start + size)]), toPlaylist: playlist.providerID)
                }
                diag("convert", "created \(target.displayName) playlist with \(tracks.count) songs")
                model.noteLibraryEdit(.playlist(playlist), added: true)
                var shown = playlist
                shown.trackCount = tracks.count
                finish(.playlist(shown), text: String(localized: "Created \(playlist.title) on \(target.displayName)", bundle: .app))
            } catch {
                diag("convert", "creating the \(target.displayName) playlist failed: \(error.localizedDescription)")
                phase = .review
                model.report(error)
            }
        }
    }

    /// Set when the new playlist exists: the sheet closes and the page opens.
    private(set) var created: Route?

    private func finish(_ route: Route, text: String) {
        model.show(AppModel.Toast(text: text, symbol: "checkmark.circle.fill"), seconds: 3)
        created = route
    }

    private func remember(on target: ProviderID) {
        var choices: [(song: Track, choice: Track?)] = []
        for row in rows where row.source.provider != target {
            if row.skipped {
                choices.append((song: row.source, choice: nil))
            } else if let choice = row.choice {
                choices.append((song: row.source, choice: choice))
            }
        }
        ConvertMemory.shared.remember(choices, on: target)
    }
}

/// Which song each converted song became on each service, kept across launches in Application Support
/// (`convert-choices.json`). Converting a playlist again, or a longer version of it, starts from these.
@MainActor
final class ConvertMemory {
    static let shared = ConvertMemory()

    struct Entry: Codable {
        /// Nil: the listener skipped the song.
        var track: Track?
        var date: Date
    }

    private var entries: [String: Entry]?
    private let url: URL = {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("OpenMusic", isDirectory: true).appendingPathComponent("convert-choices.json")
    }()

    private static func key(_ song: Track, _ target: ProviderID) -> String { "\(song.id)>\(target.rawValue)" }

    private func load() -> [String: Entry] {
        if let entries { return entries }
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        let loaded = (try? Data(contentsOf: url)).flatMap { try? decoder.decode([String: Entry].self, from: $0) } ?? [:]
        entries = loaded
        return loaded
    }

    func choice(for song: Track, on target: ProviderID) -> Entry? { load()[Self.key(song, target)] }

    func remember(_ choices: [(song: Track, choice: Track?)], on target: ProviderID) {
        var all = load()
        let now = Date()
        for (song, choice) in choices { all[Self.key(song, target)] = Entry(track: choice, date: now) }
        // The newest 4000 are plenty.
        if all.count > 4000 {
            for key in all.sorted(by: { $0.value.date < $1.value.date }).prefix(all.count - 4000).map(\.key) { all.removeValue(forKey: key) }
        }
        entries = all
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        do {
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try encoder.encode(all).write(to: url, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        } catch {
            diag("convert", "couldn't save the choices: \(error.localizedDescription)")
        }
    }
}
