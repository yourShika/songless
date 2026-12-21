import Foundation
import Observation
import OpenMusicCore

/// What Convert Playlist starts from: an album or playlist on a service, one of the listener's own playlists, or songs of
/// a file, a text or a screenshot (`PlaylistImportSheet`), which are looked up the same way.
enum ConvertSource: Hashable {
    case item(MediaItem)
    case mix(UUID)
    case list(SongList)
}

/// The "Convert Playlist" sheet's request.
struct ConvertRequest: Identifiable {
    let id = UUID()
    let source: ConvertSource
    /// Chosen already: it starts at once.
    var target: ProviderID?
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
    /// The listener picked the choice here.
    var picked = false
    /// The search failed (network), not "nothing found".
    var failed = false
    /// The choice is in the new playlist already (a conversion that broke off): it stays as it is.
    var added = false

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
        /// The playlist exists on the service and gets its songs (`pending`).
        case filling
        /// That broke off: some songs are in. It can go on from there.
        case stopped(String)
        /// The unfinished playlist is being deleted.
        case deleting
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
    /// Songs were picked or skipped here: leaving asks first.
    private(set) var hasChanges = false
    /// The playlist being filled, or one that broke off.
    private(set) var pending: PendingConversion?
    /// The rows behind `pending`'s songs, in its order; empty when it was picked up from an earlier time.
    @ObservationIgnored private var sent: [Int] = []
    @ObservationIgnored private var work: Task<Void, Never>?

    init(source: ConvertSource, model: AppModel) {
        self.source = source
        self.model = model
        name = Self.title(of: source, model: model)
        // What is found on other services goes in too.
        saveAsMix = isList
    }

    /// The songs come from a list, not from a service.
    var isList: Bool { if case .list = source { true } else { false } }

    /// A service that only finds the songs: it can't make the playlist.
    var needsMix: Bool { target.map { unavailableReason($0) != nil } ?? true }

    static func title(of source: ConvertSource, model: AppModel) -> String {
        switch source {
        case .item(let item): item.title
        case .mix(let id): model.mixes.mix(id)?.title ?? String(localized: "Playlist", bundle: .app)
        case .list(let list): list.name.isEmpty ? String(localized: "New Playlist", bundle: .app) : list.name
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

    /// Starts converting to a service (match, then review) or into a Songless Playlist (copied as it is; the songs of a
    /// list have to be looked up first).
    func start(_ target: ProviderID?) {
        let target = target ?? (isList ? model.browseProviders(.search).first?.id : nil)
        work?.cancel()
        self.target = target
        hasChanges = false
        phase = .loading
        work = Task {
            guard let tracks = await loadSource(), !Task.isCancelled else { return }
            guard !tracks.isEmpty else {
                phase = .failed(String(localized: "This playlist has no songs.", bundle: .app))
                return
            }
            guard let target else {
                // A Songless Playlist holds songs from every service: nothing to match.
                let songs = Mix.songs(tracks)
                guard !songs.isEmpty else {
                    phase = .failed(String(localized: "This playlist has no songs Songless can use.", bundle: .app))
                    return
                }
                let mix = model.mixes.create(title: finalName, tracks: songs)
                diag("convert", "\(songs.count) songs copied into Songless playlist \(mix.id.uuidString.prefix(8))")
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

    /// Waits until the songs are matched (Clean Up, which has no page for it).
    func finished() async { await work?.value }

    func cancel() {
        // A deletion the listener confirmed goes through, also when the sheet closes.
        if phase != .deleting { work?.cancel() }
        work = nil
        ConvertMemory.shared.flush()
    }

    private func loadSource() async -> [Track]? {
        switch source {
        case .mix(let id):
            return model.mixes.mix(id)?.tracks
        case .list(let list):
            return list.songs(on: target ?? .youtubeMusic)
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

    /// Nothing to look for, nor to remember: the song is on the target already, or it is a list's that has its service.
    private func isThere(_ song: Track, on target: ProviderID) -> Bool { !song.isListed && (isList || song.provider == target) }

    private func matchRow(_ i: Int, on target: ProviderID) async {
        let song = rows[i].source
        if isThere(song, on: target) {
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
        if song.isListed { return await matchListed(i, on: target) }
        do {
            let (ranked, confidence) = try await lookUp(song, on: target)
            guard !Task.isCancelled, rows.indices.contains(i), rows[i].source == song else { return }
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

    /// A service's songs for `song`, best first: by name, version words and main artist, and once more in plain words when
    /// that leaves a doubt.
    private func lookUp(_ song: Track, on target: ProviderID) async throws -> (ranked: [(track: Track, score: SongMatching.Score)], confidence: SongMatching.Confidence) {
        var results = try await search(SongMatching.query(for: song), on: target)
        var (ranked, confidence) = SongMatching.rank(results, for: song)
        if confidence != .confident, !Task.isCancelled {
            let plain = SongMatching.secondQuery(for: song, nothingFound: confidence == .notFound)
            if !plain.isEmpty, let more = try? await search(plain, on: target), !more.isEmpty {
                results += more
                (ranked, confidence) = SongMatching.rank(results, for: song)
            }
        }
        return (ranked, confidence)
    }

    /// A song of a list: looked up on the service its link names, then on the target, and on the others only when neither
    /// has it.
    private func matchListed(_ i: Int, on target: ProviderID) async {
        let song = rows[i].source
        let others = model.browseProviders(.search).map(\.id).filter { $0 != target }
        for service in others.filter({ $0 == song.provider }) + [target] + others.filter({ $0 != song.provider }) {
            let linked = service == song.provider ? song.listedID : nil
            do {
                if song.isOnlyLink {
                    guard let linked, let provider = model.provider(service) else { continue }
                    let track = try await provider.track(id: linked)
                    guard !Task.isCancelled, rows.indices.contains(i), rows[i].source == song else { return }
                    rows[i].choice = track
                    rows[i].confidence = .confident
                    return
                }
                var (ranked, confidence) = try await lookUp(song, on: service)
                guard !Task.isCancelled, rows.indices.contains(i), rows[i].source == song else { return }
                if let linked, let at = ranked.firstIndex(where: { $0.track.providerID == linked }) {
                    ranked.insert(ranked.remove(at: at), at: 0)
                    confidence = .confident
                }
                let found = ranked.prefix(8).filter { $0.score.value >= SongMatching.candidateScore / 2 }.map { ConvertCandidate(track: $0.track, score: $0.score) }
                rows[i].candidates = Array((rows[i].candidates + found).prefix(8))
                guard confidence != .notFound else { continue }
                rows[i].failed = false
                rows[i].confidence = confidence
                rows[i].choice = ranked.first?.track
                return
            } catch is CancellationError {
                return
            } catch {
                guard rows.indices.contains(i), rows[i].source == song else { return }
                rows[i].failed = true
                diag("convert", "search failed on \(service.displayName): \(error.localizedDescription)")
            }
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
        guard let i = rows.firstIndex(where: { $0.id == rowID }), !rows[i].added else { return }
        rows[i].choice = track
        rows[i].skipped = false
        rows[i].remembered = false
        rows[i].picked = true
        keep(rows[i])
    }

    func setSkipped(_ skipped: Bool, for rowID: Int) {
        guard let i = rows.firstIndex(where: { $0.id == rowID }), !rows[i].added else { return }
        rows[i].skipped = skipped
        keep(rows[i])
    }

    /// Every pick and every skip is saved at once, so nothing is lost when the sheet closes before the playlist is made.
    private func keep(_ row: ConvertRow) {
        hasChanges = true
        guard let target, !isThere(row.source, on: target) else { return }
        if row.skipped {
            ConvertMemory.shared.note(row.source, nil, on: target)
        } else if let choice = row.choice, row.picked || row.remembered {
            ConvertMemory.shared.note(row.source, choice, on: target)
        } else {
            // Not skipped after all, and no choice of the listener's own.
            ConvertMemory.shared.forget(row.source, on: target)
        }
    }

    func row(_ id: Int) -> ConvertRow? { rows.first { $0.id == id } }

    func group(_ confidence: SongMatching.Confidence) -> [ConvertRow] { rows.filter { $0.confidence == confidence } }

    /// Chosen songs from a service other than the target: only a Songless Playlist can hold them.
    var foreignCount: Int {
        guard let target else { return 0 }
        return rows.filter { $0.isIncluded && $0.choice?.provider != target }.count
    }

    /// What goes into the new playlist, in the source's order.
    var included: [Track] { includedRows.map(\.track) }

    private var includedRows: [ConversionChoices.Row] {
        rows.compactMap { row in
            guard row.isIncluded, let choice = row.choice else { return nil }
            if !saveAsMix, let target, choice.provider != target { return nil }
            return ConversionChoices.Row(row: row.id, track: choice)
        }
    }

    // MARK: Create

    func create() {
        guard let target, phase == .review else { return }
        if let pending {
            // Its songs were checked again: on in the same playlist, with the choices as they are now.
            remember(on: target)
            phase = .stopped("")
            resume(pending)
            return
        }
        let included = includedRows
        let tracks = included.map(\.track)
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
            let account = Self.account(provider)
            do {
                let origin = sourceProvider?.displayName ?? "Songless"
                let description = isList ? String(localized: "Made with Songless.", bundle: .app)
                    : String(localized: "Converted from \(origin) with Songless.", bundle: .app)
                let lost = await lostCreate(on: provider)
                let playlist: Playlist
                if let lost { playlist = lost } else { playlist = try await createOnce(on: provider, description: description, as: account) }
                let job = PendingConversion(source: sourceKey, target: target, playlist: playlist, tracks: tracks, date: Date(), account: account.accountID)
                PendingConversions.shared.save(job)
                model.cache.invalidate(prefix: "library")
                sent = included.map(\.row)
                await fill(job, with: provider, as: account, resumes: false)
            } catch {
                diag("convert", "creating the \(target.displayName) playlist failed: \(error.localizedDescription)")
                phase = .review
                model.report(error)
            }
        }
    }

    // MARK: A create whose answer got lost (audit 2026-12-20, BUG-29; ConvertSession.cs)

    /// The listener's own playlists of the name before a create whose answer didn't come (a network error, a server
    /// error): one more of that name there afterwards, and empty, is the one that create made.
    private var beforeLostCreate: (name: String, ids: Set<String>)?

    private func createOnce(on provider: any MusicProvider, description: String, as account: PlaylistWriteAccount) async throws -> Playlist {
        let name = finalName
        // Not known: a lost answer can't be told apart from a playlist of the same name, and nothing is taken.
        let before = try? await Self.namedPlaylists(name, on: provider)
        do {
            return try await provider.createPlaylist(title: name, description: description, as: account)
        } catch {
            guard let before, !Task.isCancelled, Self.answerMayBeLost(error) else { throw error }
            beforeLostCreate = (name, before)
            if let made = await lostCreate(on: provider) { return made }
            throw error
        }
    }

    /// The playlist an earlier create made though its answer was lost: the one new, empty playlist of the name. Nil when
    /// there is none (or it can't be looked at now: then the next try looks again).
    private func lostCreate(on provider: any MusicProvider) async -> Playlist? {
        guard let before = beforeLostCreate, before.name == finalName,
              let now = try? await Self.namedPlaylists(before.name, on: provider) else { return nil }
        beforeLostCreate = nil
        let fresh = now.subtracting(before.ids)
        guard fresh.count == 1, let id = fresh.first,
              let detail = try? await provider.uncachedPlaylist(id: id),
              detail.tracks.isEmpty, detail.continuation == nil else { return nil }
        diag("convert", "took the playlist an earlier try made")
        return detail.playlist
    }

    private static func namedPlaylists(_ name: String, on provider: any MusicProvider) async throws -> Set<String> {
        var ids = Set<String>()
        var next: String?
        for _ in 0..<5 {
            let page = try await provider.library(.playlists, continuation: next)
            for case .playlist(let p) in page.items where p.title == name { ids.insert(p.providerID) }
            next = page.continuation
            if next == nil { break }
        }
        return ids
    }

    /// The service may have made the playlist and only its answer went missing.
    private static func answerMayBeLost(_ error: Error) -> Bool {
        if error is URLError { return (error as? URLError)?.code != .cancelled }
        switch error as? ProviderError {
        case .network, .server: return true
        default: return false
        }
    }

    // MARK: Going on after a break

    /// What the source is remembered by.
    private var sourceKey: String {
        switch source {
        case .item(let item): item.id
        case .mix(let id): "mix:\(id.uuidString)"
        case .list(let list): "list:\(list.id.uuidString)"
        }
    }

    /// Conversions of this source that broke off earlier, each only for the account its playlist is on.
    var unfinished: [PendingConversion] {
        PendingConversions.shared.of(sourceKey).filter { job in model.provider(job.target).map { job.isOf(Self.account($0).accountID) } ?? false }
    }

    private static func account(_ provider: any MusicProvider) -> PlaylistWriteAccount {
        var id: String?
        if case .signedIn(let info) = provider.authStatus { id = info.id }
        return PlaylistWriteAccount(accountID: id, session: provider.session)
    }

    /// Every entry of a playlist as it is on the service now.
    private static func read(_ id: String, with provider: any MusicProvider) async throws -> [Track] {
        let first = try await provider.uncachedPlaylist(id: id)
        guard first.playlist.extra["itemsUnavailable"] != "true",
              let all = try await ConversionFill.all((first.tracks, first.continuation), more: { token in
                  let page = try await provider.uncachedPlaylistTracks(continuation: token)
                  return (page.items, page.continuation)
              }) else { throw ProviderError.decoding("the playlist's songs aren't listed to the end") }
        return all
    }

    /// Adds the songs that are missing, batch by batch. Each batch is written down before it goes out and when it went
    /// through, so going on never starts over and never adds a song twice (`ConversionFill`).
    private func fill(_ job: PendingConversion, with provider: any MusicProvider, as account: PlaylistWriteAccount, resumes: Bool) async {
        guard job.isOf(account.accountID) else {
            phase = .stopped(PlaylistEditError.accountChanged.localizedDescription)
            return
        }
        var job = resumes ? PendingConversions.shared.latest(job) : job
        pending = job
        phase = .filling
        let playlist = job.playlist.providerID
        let filling = ConversionFill(read: { try await Self.read(playlist, with: provider) },
                                     add: { try await provider.add($0, toPlaylist: playlist, as: account) },
                                     remove: { try await provider.remove($0, fromPlaylist: playlist, as: account) },
                                     save: { [weak self] job, rows in self?.note(job, rows) })
        do {
            job = try await filling.run(job, resumes: resumes, choices: sent.isEmpty ? nil : ConversionChoices(wanted: includedRows, sent: sent),
                                        batch: min(ConversionFill.batchSize, provider.playlistEditBatchSize ?? ConversionFill.batchSize))
            diag("convert", "created \(job.target.displayName) playlist with \(job.tracks.count) songs")
            PendingConversions.shared.remove(job)
            var shown = job.playlist
            shown.trackCount = job.tracks.count
            model.noteLibraryEdit(.playlist(shown), added: true)
            finish(.playlist(shown), text: String(localized: "Created \(shown.title) on \(job.target.displayName)", bundle: .app))
        } catch {
            diag("convert", "filling the \(job.target.displayName) playlist stopped at \(job.done) of \(job.tracks.count): \(error.localizedDescription)")
            phase = .stopped(Self.reason(error))
        }
    }

    private func note(_ job: PendingConversion, _ rows: [Int]) {
        PendingConversions.shared.save(job)
        pending = job
        sent = rows
        let inside = Set(rows.prefix(job.done))
        for i in self.rows.indices where self.rows[i].added != inside.contains(self.rows[i].id) { self.rows[i].added.toggle() }
    }

    /// What to say about a break; nothing when the listener stopped it.
    private static func reason(_ error: any Error) -> String {
        Task.isCancelled || error is CancellationError ? "" : error.localizedDescription
    }

    /// Cancel while songs are added: stops after what is in, and asks what to do with the playlist (`.stopped`).
    func stopFilling() {
        guard phase == .filling else { return }
        work?.cancel()
    }

    /// One that broke off earlier: asks what to do with it before anything is sent.
    func showUnfinished(_ job: PendingConversion) {
        guard phase == .choosing else { return }
        target = job.target
        pending = job
        sent = []
        phase = .stopped("")
    }

    /// Goes on where it broke off, in the same playlist.
    func resume(_ job: PendingConversion) {
        guard isStopped else { return }
        if let reason = unavailableReason(job.target) {
            phase = .stopped(reason)
            return
        }
        guard let provider = model.provider(job.target) else { return }
        phase = .filling
        work = Task { await fill(job, with: provider, as: Self.account(provider), resumes: true) }
    }

    /// Whether the songs of the conversion that broke off can be checked once more: they were matched here.
    var canCheckAgain: Bool { !sent.isEmpty }

    /// Back to the songs: the ones that aren't in the playlist yet can still be skipped or exchanged.
    func checkAgain() {
        guard isStopped, canCheckAgain else { return }
        phase = .review
    }

    /// Back from there, with the choices as they are.
    func backToStopped() {
        guard phase == .review, pending != nil else { return }
        phase = .stopped("")
    }

    /// Leaves the unfinished playlist as it is and converts anew.
    func startAnew() {
        guard let job = pending, isStopped else { return }
        PendingConversions.shared.remove(job)
        pending = nil
        sent = []
        start(job.target)
    }

    /// Deletes the unfinished playlist on its service.
    func deletePending() {
        guard let job = pending, isStopped, let provider = model.provider(job.target) else { return }
        guard job.isOf(Self.account(provider).accountID) else {
            phase = .stopped(PlaylistEditError.accountChanged.localizedDescription)
            return
        }
        phase = .deleting
        work = Task {
            do {
                do {
                    try await provider.deletePlaylist(id: job.playlist.providerID)
                } catch ProviderError.notFound {
                    // Gone already.
                }
                PendingConversions.shared.remove(job)
                model.noteLibraryEdit(.playlist(job.playlist), added: false)
                pending = nil
                sent = []
                for i in rows.indices { rows[i].added = false }
                model.show(AppModel.Toast(text: String(localized: "Deleted “\(job.playlist.title)”", bundle: .app), symbol: "trash"))
                // Back to the checked songs, or to the choice of service when it was picked up from there.
                phase = rows.isEmpty ? .choosing : .review
            } catch {
                diag("convert", "deleting the unfinished playlist failed: \(error.localizedDescription)")
                phase = .stopped(error.localizedDescription)
            }
        }
    }

    /// Leaves the playlist with the songs it has.
    func keepPending() {
        guard let job = pending, isStopped else { return }
        PendingConversions.shared.remove(job)
        var shown = job.playlist
        shown.trackCount = job.done
        model.noteLibraryEdit(.playlist(shown), added: true)
        created = .playlist(shown)
    }

    private var isStopped: Bool { if case .stopped = phase { true } else { false } }

    /// Set when the new playlist exists: the sheet closes and the page opens.
    private(set) var created: Route?

    private func finish(_ route: Route, text: String) {
        model.show(AppModel.Toast(text: text, symbol: "checkmark.circle.fill"), seconds: 3)
        created = route
    }

    private func remember(on target: ProviderID) {
        var choices: [(song: Track, choice: Track?)] = []
        for row in rows where !isThere(row.source, on: target) {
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

    private var saving: Task<Void, Never>?

    /// One choice (nil: skipped), saved a moment later together with the ones that follow.
    func note(_ song: Track, _ choice: Track?, on target: ProviderID) {
        var all = load()
        all[Self.key(song, target)] = Entry(track: choice, date: Date())
        entries = all
        saveSoon()
    }

    func forget(_ song: Track, on target: ProviderID) {
        var all = load()
        guard all.removeValue(forKey: Self.key(song, target)) != nil else { return }
        entries = all
        saveSoon()
    }

    private func saveSoon() {
        saving?.cancel()
        saving = Task {
            try? await Task.sleep(for: .seconds(1))
            if !Task.isCancelled { flush() }
        }
    }

    /// Saves now what `note` and `forget` changed.
    func flush() {
        guard saving != nil else { return }
        remember([], on: .youtubeMusic)
    }

    func remember(_ choices: [(song: Track, choice: Track?)], on target: ProviderID) {
        saving?.cancel()
        saving = nil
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
