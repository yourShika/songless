import Foundation
import Observation
import OpenMusicCore

/// Every liked song of the signed-in services, kept in a file on this iPhone and brought up to date in the background:
/// the hearts and Search › Your Music read it instead of asking each service (`LikedIndex`, `LikedWalk`).
///
/// A page a second at most, each service on its own, and never while YouTube's bot-check pause runs. Usually the first
/// page is enough; the whole list is read once a week.
@MainActor
@Observable
final class LikedSongsIndex {
    /// The liked songs' ids (`Track.id`) of the accounts signed in now.
    private(set) var ids: Set<String> = []
    /// Bumped whenever the songs changed, so an open search looks again.
    private(set) var revision = 0
    /// Services whose list is being read for the first time.
    private(set) var reading: Set<ProviderID> = []
    /// Services whose last try broke off.
    private(set) var failed: Set<ProviderID> = []

    @ObservationIgnored private var index = LikedIndex()
    @ObservationIgnored private var accounts: [ProviderID: String] = [:]
    @ObservationIgnored private var walks: [ProviderID: (id: UUID, account: String, task: Task<Bool, Never>)] = [:]
    /// When each service's list was last brought up to date.
    @ObservationIgnored private var readAt: [ProviderID: Date] = [:]
    /// Likes and unlikes made here lately: a page the service sent before it knew of them doesn't undo them.
    @ObservationIgnored private var changes: [(track: Track, liked: Bool, date: Date)] = []
    @ObservationIgnored private var file: URL?
    @ObservationIgnored private var writing: Task<Void, Never>?

    static var defaultURL: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("OpenMusic", isDirectory: true).appendingPathComponent("liked.json")
    }

    @ObservationIgnored private var restoring: Task<Void, Never>?

    /// Reads the file (off the main actor). A missing or damaged one is simply read from the services again.
    func restore(from url: URL) async {
        file = url
        let reading = Task { await read(url) }
        restoring = reading
        await reading.value
    }

    /// Returns once the file was read.
    func restored() async { await restoring?.value }

    private func read(_ url: URL) async {
        let saved = await Task.detached(priority: .userInitiated) {
            (try? Data(contentsOf: url)).flatMap { try? JSONDecoder().decode(LikedIndex.self, from: $0) }
        }.value
        guard let saved else { return }
        // What was read or tapped meanwhile is newer.
        for id in ProviderID.allCases where index[id] == nil { index[id] = saved[id] }
        publish()
    }

    /// The liked songs of one service, newest first.
    func tracks(_ id: ProviderID) -> [Track] {
        guard let service = index[id], service.account == accounts[id] else { return [] }
        return service.tracks
    }

    /// The service's whole list is known.
    func isComplete(_ id: ProviderID) -> Bool {
        guard let service = index[id], service.account == accounts[id] else { return false }
        return service.complete
    }

    /// When the whole list of each service that is signed out now was last read here.
    var signedOut: [Date] { ProviderID.allCases.compactMap { accounts[$0] == nil ? index[$0]?.read : nil } }

    /// Waits for the readings under way.
    func settled() async { for walk in walks.values { _ = await walk.task.value } }

    /// Who is signed in now: only their songs count.
    func use(_ accounts: [ProviderID: String]) {
        guard accounts != self.accounts else { return }
        self.accounts = accounts
        for (id, walk) in walks where accounts[id] != walk.account { walk.task.cancel() }
        readAt = [:]
        reading = reading.filter { accounts[$0] != nil }
        failed = failed.filter { accounts[$0] != nil }
        publish()
    }

    /// Brings each service's list up to date in the background. `read`: after a service answered, with when it was asked.
    func refresh(_ providers: [any MusicProvider], read: @escaping @MainActor (ProviderID, Date) -> Void = { _, _ in }) {
        for provider in providers {
            let id = provider.id
            guard let account = accounts[id] else { continue }
            if let walk = walks[id], walk.account == account { continue }
            let mine = UUID()
            let task = Task { [weak self] in
                let started = Date()
                let done = await self?.walk(provider, account: account) ?? false
                guard let self, self.walks[id]?.id == mine else { return done }
                self.walks[id] = nil
                self.reading.remove(id)
                if done { self.readAt[id] = Date(); self.failed.remove(id); read(id, started) } else if !Task.isCancelled { self.failed.insert(id) }
                return done
            }
            walks[id] = (mine, account, task)
        }
    }

    /// The service's whole list as it is now: waits for the reading under way. Nil when it wasn't read in the last
    /// minutes or isn't known in full.
    func current(_ id: ProviderID) async -> [Track]? {
        if let walk = walks[id] { _ = await walk.task.value }
        guard let date = readAt[id], Date().timeIntervalSince(date) < 600, isComplete(id) else { return nil }
        return tracks(id)
    }

    /// A like or unlike made in the app.
    func note(_ track: Track, liked: Bool) {
        changes.removeAll { $0.track.id == track.id || Date().timeIntervalSince($0.date) > 600 }
        changes.append((track, liked, Date()))
        guard let account = accounts[track.provider] else { return }
        var service = index[track.provider].flatMap { $0.account == account ? $0 : nil } ?? LikedIndex.Service(account: account)
        service.apply(track, liked: liked)
        index[track.provider] = service
        publish()
        save()
    }

    /// The service said whether a song is liked: the list is put right when it has it otherwise.
    func correct(_ track: Track, liked: Bool) {
        guard let service = index[track.provider], service.account == accounts[track.provider],
              ids.contains(track.id) != liked else { return }
        note(track, liked: liked)
    }

    // MARK: Reading

    /// Whether the service answered to the end.
    private func walk(_ provider: any MusicProvider, account: String) async -> Bool {
        let id = provider.id
        var walk = LikedWalk(index[id], account: account)
        if !isComplete(id) { reading.insert(id) }
        var token: String?
        var pages = 0
        repeat {
            if pages > 0 { try? await Task.sleep(for: .seconds(1)) }
            while id == .youtubeMusic, YouTubeBotCheck.isPaused, !Task.isCancelled {
                try? await Task.sleep(for: .seconds(60))
            }
            guard !Task.isCancelled, accounts[id] == account else { return false }
            let asked = token
            let page: Page<MediaItem>
            do {
                page = try await Retry.run(2, pause: .seconds(3)) { try await provider.library(.likedSongs, continuation: asked) }
            } catch {
                if !Task.isCancelled { diag("library", "liked songs of \(id.displayName), page \(pages + 1): \(error.localizedDescription)") }
                if pages > 0, accounts[id] == account { take(walk, for: id) }
                return false
            }
            guard !Task.isCancelled, accounts[id] == account else { return false }
            token = walk.take(page.items.compactMap { if case .track(let t) = $0 { t } else { nil } }, asked: asked, next: page.continuation)
            pages += 1
            // Songs show up while a long list is still being read.
            if token != nil, pages == 1 || pages % 10 == 0 { take(walk, for: id) }
        } while token != nil
        take(walk, for: id)
        diag("library", "liked songs of \(id.displayName): \(tracks(id).count) known, \(pages) page(s) read\(walk.isWhole ? " (whole list)" : "")")
        return true
    }

    private func take(_ walk: LikedWalk, for id: ProviderID) {
        var service = walk.service()
        for change in changes where change.track.provider == id && Date().timeIntervalSince(change.date) < 600 {
            service.apply(change.track, liked: change.liked)
        }
        guard service != index[id] else { return }
        index[id] = service
        publish()
        save()
    }

    private func publish() {
        let now = index.ids(for: accounts)
        if now != ids { ids = now }
        revision += 1
    }

    /// One write after the other, off the main actor; the newest one wins.
    private func save() {
        guard let file else { return }
        let index = index
        let before = writing
        before?.cancel()
        writing = Task.detached(priority: .utility) {
            await before?.value
            guard !Task.isCancelled, let data = try? JSONEncoder().encode(index) else { return }
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: file, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
        }
    }
}
