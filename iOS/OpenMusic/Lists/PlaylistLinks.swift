import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit

/// Keep Linked: a Songless playlist that follows one on a service. New songs there come in, removed ones stay, go or wait
/// for the listener, what the listener added stays. One way only: nothing is written to the service. Looked at when the
/// playlist is opened, and once a day where that was switched on. Windows: PlaylistLinks.cs.
@MainActor
@Observable
final class PlaylistLinks {
    @ObservationIgnored private unowned let model: AppModel
    private var looking: [UUID: Task<Outcome, Never>] = [:]
    /// Why the last look in this run failed.
    private(set) var errors: [UUID: String] = [:]
    /// When this iPhone last looked by itself, by playlist (unix ms), also when that failed.
    @ObservationIgnored private var tried: [String: Int64]
    @ObservationIgnored private let triedFile: SmallFile

    struct Outcome {
        /// Songs that came in.
        var added = 0
        /// Songs that went, because the listener wants that.
        var removed = 0
        var error: String?
    }

    enum Failure: LocalizedError {
        case noRoom, tooLong
        var errorDescription: String? {
            switch self {
            case .noRoom: String(localized: "There is no room for more linked playlists.", bundle: .app)
            case .tooLong: String(localized: "This playlist is too long to stay linked.", bundle: .app)
            }
        }
    }

    /// A playlist has no more pages than this (10,000 songs, 100 or 50 a page).
    private static let maxPages = 200

    init(model: AppModel, directory: URL?) {
        self.model = model
        triedFile = SmallFile("linked-checks.json", in: directory)
        tried = triedFile.read([String: Int64].self) ?? [:]
    }

    private var records: SharedCollection<PlaylistLink> { model.sharedRecords[.link] }

    func link(of id: UUID) -> PlaylistLink? { records[id.uuidString] }
    func isLinked(_ id: UUID) -> Bool { records.contains(id.uuidString) }
    func isLooking(_ id: UUID) -> Bool { looking[id] != nil }

    @discardableResult
    private func set(_ link: PlaylistLink, for id: UUID) -> Bool { records.set(link, for: id.uuidString, byHand: true).isDone }

    private static var now: Int64 { Int64(Date().timeIntervalSince1970 * 1000) }

    /// The service a link follows, while it can be asked.
    func service(of link: PlaylistLink) -> (any MusicProvider)? {
        guard let id = ProviderID(rawValue: link.source.provider), let service = model.provider(id),
              service.isSignedIn || AppModel.worksSignedOut(id) else { return nil }
        return service
    }

    static func serviceName(_ link: PlaylistLink) -> String { ProviderID(rawValue: link.source.provider)?.displayName ?? link.source.provider }

    /// Links `playlist` with a new Songless playlist, or with one there is (its songs stay). Cancelled, nothing is made.
    func create(_ playlist: Playlist, into: UUID?, removal: PlaylistLink.Removal, daily: Bool) async throws -> Mix {
        guard model.mixes.makeRoom(in: records) else { throw Failure.noRoom }
        guard let service = model.provider(playlist.provider) else { throw ProviderError.notFound }
        let loaded = try await Self.load(playlist.providerID, from: service, known: nil)
        try Task.checkCancellation()
        let existing = into.flatMap { model.mixes.mix($0) }
        let mix = existing ?? model.mixes.create(title: playlist.title)
        let source = PlaylistLink.Source(provider: playlist.provider.rawValue, id: playlist.providerID, title: playlist.title)
        let outcome = apply(loaded, to: mix.id, PlaylistLink(source: source, removed: removal, daily: daily))
        if outcome.error != nil {
            if existing == nil { model.mixes.delete(mix.id) }
            throw Failure.tooLong
        }
        return model.mixes.mix(mix.id) ?? mix
    }

    /// The removal choice or the daily look changed. Songs that were waiting for a choice have one with it: they go at once,
    /// or stay. Returns what undoes it when songs went.
    func setOptions(_ id: UUID, removal: PlaylistLink.Removal, daily: Bool) -> (@MainActor () -> Void)? {
        guard let before = link(of: id) else { return nil }
        var link = before
        let remove = Set(link.choose(removal))
        link.daily = daily ? true : nil
        set(link, for: id)
        guard let mix = model.mixes.mix(id), mix.tracks.contains(where: { remove.contains($0.id) }) else { return nil }
        model.mixes.setTracks(mix.tracks.filter { !remove.contains($0.id) }, of: id, keep: true)
        return { [weak self] in
            guard let self else { return }
            if var now = self.link(of: id) {
                (now.removed, now.daily, now.gone) = (before.removed, before.daily, before.gone)
                self.set(now, for: id)
            }
            self.model.mixes.setTracks(mix.tracks, of: id)
        }
    }

    /// The playlist keeps its songs and no longer follows. Returns what undoes it.
    func unlink(_ id: UUID) -> @MainActor () -> Void {
        let before = link(of: id)
        records.remove(id.uuidString)
        errors[id] = nil
        return { [weak self] in if let before { self?.set(before, for: id) } }
    }

    /// The listener's choice for songs that are no longer there: `remove` go, the others stay. Returns what undoes it.
    func settle(_ id: UUID, removing remove: Set<String>) -> @MainActor () -> Void {
        guard var link = link(of: id), let gone = link.gone, let mix = model.mixes.mix(id) else { return {} }
        link.settle(gone)
        set(link, for: id)
        if !remove.isEmpty { model.mixes.setTracks(mix.tracks.filter { !remove.contains($0.id) }, of: id, keep: true) }
        return { [weak self] in
            guard let self else { return }
            if var now = self.link(of: id) {
                now.gone = gone
                self.set(now, for: id)
            }
            if !remove.isEmpty { self.model.mixes.setTracks(mix.tracks, of: id) }
        }
    }

    // MARK: Looking

    /// The playlist was opened: looked at when the last time is half an hour ago. Nil: not now.
    func opened(_ id: UUID) async -> Outcome? {
        guard let link = link(of: id), link.isDue(now: Self.now, opened: true), service(of: link) != nil, model.downloads.isOnline else { return nil }
        return await check(id)
    }

    func check(_ id: UUID) async -> Outcome {
        if let running = looking[id] { return await running.value }
        let task = Task { await look(id) }
        looking[id] = task
        let outcome = await task.value
        looking[id] = nil
        return outcome
    }

    private func look(_ id: UUID) async -> Outcome {
        guard let link = link(of: id) else { return Outcome() }
        guard let service = service(of: link) else {
            return failed(id, String(localized: "Sign in to \(Self.serviceName(link)) to look at it.", bundle: .app))
        }
        do {
            let loaded = try await Self.load(link.source.id, from: service, known: link.version)
            errors[id] = nil
            guard var now = self.link(of: id), now.source == link.source, model.mixes.mix(id) != nil else { return Outcome() }
            guard loaded.tracks != nil else {
                // The service says it is the version looked at last.
                now.checked = Self.now
                set(now, for: id)
                return Outcome()
            }
            return apply(loaded, to: id, now)
        } catch {
            diag("library", "linked playlist: \(error.localizedDescription)")
            return failed(id, error.localizedDescription)
        }
    }

    private func failed(_ id: UUID, _ why: String) -> Outcome {
        errors[id] = why
        return Outcome(error: why)
    }

    private struct Loaded {
        /// Nil: it still is the version that is known.
        var tracks: [Track]?
        var isWhole = true
        var version: String?
    }

    /// The playlist's songs as the service has them now, past the page cache.
    private static func load(_ id: String, from service: any MusicProvider, known: String?) async throws -> Loaded {
        let detail = try await service.uncachedPlaylist(id: id)
        let version = detail.playlist.extra["snapshot"]
        if let version, version == known { return Loaded(version: version) }
        let rest = await PagedLoad<Track>.rest(after: detail.continuation, maxPages: maxPages) { token in
            let page = try await service.uncachedPlaylistTracks(continuation: token)
            return (page.items, page.continuation)
        }
        return Loaded(tracks: detail.tracks + rest.items, isWhole: rest.isComplete, version: version)
    }

    private func apply(_ loaded: Loaded, to id: UUID, _ link: PlaylistLink) -> Outcome {
        guard let mix = model.mixes.mix(id) else { return Outcome() }
        let change = link.compare(there: loaded.tracks ?? [], isWhole: loaded.isWhole, here: mix.tracks.map(\.id), version: loaded.version, now: Self.now)
        // First the record: were it refused (too large, no room), the next look would bring back what was taken out here.
        guard set(change.link, for: id) else { return Outcome(error: Failure.tooLong.errorDescription) }
        if !change.isEmpty {
            let remove = Set(change.remove)
            model.mixes.setTracks(mix.tracks.filter { !remove.contains($0.id) } + change.add, of: id, keep: !remove.isEmpty)
            diag("library", "linked playlist: \(change.add.count) new, \(remove.count) removed")
        }
        return Outcome(added: change.add.count, removed: change.remove.count)
    }

    /// Looks at the playlists that are due, only those with the daily look switched on.
    func checkDue() async {
        for mix in model.mixes.mixes {
            let key = mix.id.uuidString, now = Self.now
            guard let link = link(of: mix.id), link.isDue(now: now, opened: false, tried: tried[key]) else { continue }
            guard !model.privateSession.isOn, model.downloads.isOnline, !ProcessInfo.processInfo.isLowPowerModeEnabled else { return }
            if service(of: link) == nil || (link.source.provider == ProviderID.youtubeMusic.rawValue && YouTubeBotCheck.isPaused) { continue }
            tried[key] = now
            tried = tried.filter { records.contains($0.key) }
            triedFile.write(tried)
            _ = await check(mix.id)
        }
    }
}
