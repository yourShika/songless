import Foundation
import OpenMusicCore
import Observation

// The artist page across services: the artist it was opened with, the same artist found on the other services the
// listener can use (by name), each service's page loaded on its own, and the lists merged for "All".

// MARK: Finding the same artist

/// What a service has for an item from another service: remembered (UserDefaults) per item and service, so a page
/// asks each service once. A found item is asked again after a month, a miss after two days (it may be new there).
enum LinkLookup<Item: Equatable>: Equatable {
    /// Not asked yet, or the answer is old.
    case unknown
    /// The service doesn't have it.
    case missing
    /// Found; `score` says how exactly it agrees (100: the same name).
    case found(Item, score: Int)
}

@MainActor
final class ServiceLinkStore<Item: Codable & Equatable> {
    private struct Entry: Codable {
        var item: Item?
        var score: Int
        var date: Date
    }

    private let defaultsKey: String
    private let foundLifetime: TimeInterval = 30 * 86_400
    private let missLifetime: TimeInterval = 2 * 86_400
    private let limit = 400
    private var entries: [String: Entry]?

    init(defaultsKey: String) { self.defaultsKey = defaultsKey }

    private func key(_ id: String, _ service: ProviderID) -> String { "\(id)>\(service.rawValue)" }

    private func load() -> [String: Entry] {
        if let entries { return entries }
        let decoded = UserDefaults.standard.data(forKey: defaultsKey).flatMap { try? JSONDecoder().decode([String: Entry].self, from: $0) } ?? [:]
        entries = decoded
        return decoded
    }

    func lookup(_ id: String, on service: ProviderID) -> LinkLookup<Item> {
        guard let entry = load()[key(id, service)] else { return .unknown }
        let age = Date().timeIntervalSince(entry.date)
        guard let found = entry.item else { return age < missLifetime ? .missing : .unknown }
        return age < foundLifetime ? .found(found, score: entry.score) : .unknown
    }

    /// Remembers the answer and, given `back` (the item it was found for and its id there), the way back.
    func save(_ match: (item: Item, score: Int)?, for id: String, on service: ProviderID, back: (item: Item, matchID: String, service: ProviderID)? = nil) {
        var all = load()
        let now = Date()
        all[key(id, service)] = Entry(item: match?.item, score: match?.score ?? 0, date: now)
        if let match, let back { all[key(back.matchID, back.service)] = Entry(item: back.item, score: match.score, date: now) }
        if all.count > limit {
            for (old, _) in all.sorted(by: { $0.value.date < $1.value.date }).prefix(all.count - limit) { all.removeValue(forKey: old) }
        }
        entries = all
        if let data = try? JSONEncoder().encode(all) { UserDefaults.standard.set(data, forKey: defaultsKey) }
    }
}

/// Finds an artist on another service by name and remembers the answer, per artist and service.
enum ArtistLinks {
    typealias Lookup = LinkLookup<Artist>

    @MainActor private static let store = ServiceLinkStore<Artist>(defaultsKey: "artistLinks.v1")

    @MainActor static func lookup(_ artist: Artist, on service: ProviderID) -> Lookup {
        store.lookup(artist.id, on: service)
    }

    /// Remembers the answer, and the way back: the found artist links to this one.
    @MainActor static func save(_ match: (artist: Artist, score: Int)?, for artist: Artist, on service: ProviderID) {
        store.save(match.map { ($0.artist, $0.score) }, for: artist.id, on: service,
                   back: match.map { (artist, $0.artist.id, artist.provider) })
    }

    // MARK: Names

    /// How exactly two artist names agree, 0 to 100: 100 the same (case, accents and punctuation aside), 95 the same
    /// without spaces ("AC/DC" and "ACDC"), 85 the same but for "The" or a channel suffix ("ArtistVEVO",
    /// "Artist Official"). Below that they're different artists.
    static func score(_ candidate: String, for name: String) -> Int {
        let a = SongMatching.normalize(name), b = SongMatching.normalize(candidate)
        guard !a.isEmpty, !b.isEmpty else { return 0 }
        if a == b { return 100 }
        let ga = a.replacingOccurrences(of: " ", with: ""), gb = b.replacingOccurrences(of: " ", with: "")
        if ga == gb { return 95 }
        if bare(ga) == bare(gb), bare(ga).count >= 3 { return 85 }
        return 0
    }

    private static func bare(_ glued: String) -> String {
        var s = glued
        if s.hasPrefix("the"), s.count > 5 { s.removeFirst(3) }
        for suffix in ["official", "vevo", "music", "tv"] where s.hasSuffix(suffix) && s.count > suffix.count + 2 {
            s.removeLast(suffix.count)
            break
        }
        return s
    }

    /// The candidate that is this artist: the closest name, then the verified account, then the most followed, then
    /// the service's own order (it ranks by popularity).
    static func best(_ candidates: [Artist], for name: String) -> (artist: Artist, score: Int)? {
        let scored = candidates.enumerated().map { (index: $0.offset, artist: $0.element, score: score($0.element.name, for: name)) }
            .filter { $0.score >= 85 }
        func rank(_ c: (index: Int, artist: Artist, score: Int)) -> (Int, Int, Int, Int) {
            (c.score, c.artist.extra[Artist.verifiedKey] == "1" ? 1 : 0, ArtistStats.followers(c.artist) ?? -1, -c.index)
        }
        guard let best = scored.max(by: { rank($0) < rank($1) }) else { return nil }
        return (best.artist, best.score)
    }
}

// MARK: Listeners and followers

/// The audience numbers services give for an artist, shown under the name.
enum ArtistStats {
    struct Stat: Hashable, Identifiable {
        let service: ProviderID
        let text: String
        var id: ProviderID { service }
    }

    /// Followers (SoundCloud's count) or the number in a subtitle such as "3.4M subscribers".
    static func followers(_ artist: Artist) -> Int? {
        if let raw = artist.extra[Artist.followersKey], let n = Int(raw) { return n }
        guard let subtitle = artist.subtitle?.lowercased(),
              ["subscriber", "listener", "audience", "follower"].contains(where: { subtitle.contains($0) }) else { return nil }
        return number(in: subtitle)
    }

    /// The first number in `text`, with a K, M or B after it ("12.3M", "1,234", "980K").
    static func number(in text: String) -> Int? {
        let chars = Array(text)
        guard let start = chars.firstIndex(where: \.isNumber) else { return nil }
        var end = start
        while end < chars.count, chars[end].isNumber || chars[end] == "." || chars[end] == "," { end += 1 }
        var digits = String(chars[start..<end])
        // "1,234" groups thousands; "1,5" (a decimal comma) has one or two digits after it.
        if let comma = digits.lastIndex(of: ","), digits.distance(from: comma, to: digits.endIndex) - 1 < 3, !digits.contains(".") {
            digits.replaceSubrange(comma...comma, with: ".")
        }
        digits.removeAll { $0 == "," }
        guard var value = Double(digits) else { return nil }
        var next = end
        while next < chars.count, chars[next] == " " { next += 1 }
        if next < chars.count {
            switch chars[next] {
            case "k", "K": value *= 1_000
            case "m", "M": value *= 1_000_000
            case "b", "B": value *= 1_000_000_000
            default: break
            }
        }
        return Int(value)
    }

    /// "12 M monthly listeners", "1.2K followers" in the app's language; nil when the service gives no number.
    static func stat(_ detail: ArtistDetail) -> Stat? {
        let artist = detail.artist
        let subtitle = artist.subtitle?.lowercased() ?? ""
        // A small number is said in full: its word has a form of its own for one and for a few.
        func compact(_ n: Int) -> String { n.formatted(.number.notation(.compactName).locale(AppLanguage.locale)) }
        if let raw = artist.extra[Artist.followersKey], let n = Int(raw) {
            return Stat(service: artist.provider, text: n < 1000 ? String(localized: "\(n) followers", bundle: .app) : String(localized: "\(compact(n)) followers", bundle: .app))
        }
        guard let n = number(in: subtitle) else { return nil }
        if subtitle.contains("monthly") || subtitle.contains("listener") || subtitle.contains("audience") {
            return Stat(service: artist.provider, text: n < 1000 ? String(localized: "\(n) monthly listeners", bundle: .app) : String(localized: "\(compact(n)) monthly listeners", bundle: .app))
        }
        if subtitle.contains("subscriber") {
            return Stat(service: artist.provider, text: n < 1000 ? String(localized: "\(n) subscribers", bundle: .app) : String(localized: "\(compact(n)) subscribers", bundle: .app))
        }
        if subtitle.contains("follower") {
            return Stat(service: artist.provider, text: n < 1000 ? String(localized: "\(n) followers", bundle: .app) : String(localized: "\(compact(n)) followers", bundle: .app))
        }
        return nil
    }
}

// MARK: Merging

/// "All": the services' lists made one, each song or release once.
enum ArtistMerge {
    struct Song: Identifiable, Hashable {
        /// The copy that plays: from the service the page was opened from when it has the song.
        let track: Track
        /// Every service that lists it.
        let services: [ProviderID]
        let key: String
        var id: String { track.id }
    }

    struct Release: Identifiable, Hashable {
        var album: Album
        /// The same release on the other services.
        var others: [Album]
        var id: String { album.id }
        var year: Int? { album.year ?? others.compactMap(\.year).first }
    }

    /// Same song: the same name and the same kind of recording ("Live" and "Remix" stay apart).
    static func songKey(_ track: Track) -> String {
        let parts = SongMatching.parts(track.title)
        let base = parts.base.isEmpty ? SongMatching.normalize(track.title) : parts.base
        guard !base.isEmpty else { return "" }
        return base + "|" + parts.versions.map(\.rawValue).sorted().joined(separator: ",")
    }

    /// The top songs of every service in one ranking: a song high on several services comes first (reciprocal rank),
    /// ties in the order the services are given (the page's own service first).
    static func topSongs(_ lists: [(ProviderID, [Track])]) -> [Song] {
        var score: [String: Double] = [:]
        var copy: [String: Track] = [:]
        var services: [String: [ProviderID]] = [:]
        var order: [String] = []
        for (service, tracks) in lists {
            var here = Set<String>()
            for (rank, track) in tracks.enumerated() {
                let key = songKey(track)
                guard !key.isEmpty, here.insert(key).inserted else { continue }
                score[key, default: 0] += 1 / Double(rank + 4)
                services[key, default: []].append(service)
                if let have = copy[key] {
                    if !have.isPlayable, track.isPlayable { copy[key] = track }
                } else {
                    copy[key] = track
                    order.append(key)
                }
            }
        }
        let position = Dictionary(uniqueKeysWithValues: order.enumerated().map { ($0.element, $0.offset) })
        return order
            .sorted { (score[$0] ?? 0, -(position[$0] ?? 0)) > (score[$1] ?? 0, -(position[$1] ?? 0)) }
            .compactMap { key in copy[key].map { Song(track: $0, services: services[key] ?? [], key: key) } }
    }

    static func releaseKey(_ album: Album) -> String { SongMatching.normalize(album.title) }

    /// Releases from every service, each once (by name) with its copies on the others, newest first where the year
    /// is known. `excluding`: keys already shown (a release one service calls an album and another a single).
    static func releases(_ lists: [[Album]], excluding: Set<String> = []) -> [Release] {
        var out: [Release] = []
        var index: [String: Int] = [:]
        for albums in lists {
            for album in albums {
                let key = releaseKey(album)
                guard !key.isEmpty, !excluding.contains(key) else { continue }
                if let i = index[key] {
                    if out[i].album.provider != album.provider, !out[i].others.contains(where: { $0.provider == album.provider }) {
                        out[i].others.append(album)
                    }
                    continue
                }
                index[key] = out.count
                out.append(Release(album: album, others: []))
            }
        }
        return out.enumerated()
            .sorted { l, r in
                let ly = l.element.year ?? Int.min, ry = r.element.year ?? Int.min
                return ly != ry ? ly > ry : l.offset < r.offset
            }
            .map(\.element)
    }

    /// Similar artists from every service, alternating, each name once, without the artist itself.
    static func related(_ lists: [[Artist]], excludingName name: String) -> [Artist] {
        var seen: Set<String> = [SongMatching.normalize(name)]
        var out: [Artist] = []
        let longest = lists.map(\.count).max() ?? 0
        for i in 0..<longest {
            for list in lists where i < list.count {
                let key = SongMatching.normalize(list[i].name)
                if !key.isEmpty, seen.insert(key).inserted { out.append(list[i]) }
            }
        }
        return out
    }

    static func playlists(_ lists: [[Playlist]]) -> [Playlist] {
        var seen = Set<String>()
        return lists.flatMap { $0 }.filter { seen.insert($0.id).inserted }
    }
}

// MARK: The page's state

@MainActor
@Observable
final class ArtistHub {
    enum Slot: Equatable {
        /// Looking for the artist on this service.
        case searching
        /// Found (or opened): its page is loading.
        case loading(Artist)
        case loaded(ArtistDetail)
        /// The service has no artist by that name, or the name match wasn't confirmed by shared songs.
        case missing
        case failed(String)
    }

    /// The artist the page was opened with.
    let origin: Artist
    private(set) var slots: [ProviderID: Slot] = [:]
    /// The services in the order the page shows them: the origin's first.
    private(set) var order: [ProviderID] = []
    /// Bumped by every change, for the arrival animation.
    private(set) var revision = 0
    /// Follow state after a tap, until the page reloads.
    private var followOverride: [ProviderID: Bool] = [:]
    /// Services matched by a looser name ("ArtistVEVO"): shown only once they share a song or release with the origin.
    private var looseMatches: Set<ProviderID> = []
    /// Page-cache key each service's detail was loaded under.
    private var cacheKeys: [ProviderID: String] = [:]

    init(origin: Artist) {
        self.origin = origin
        order = [origin.provider]
        slots[origin.provider] = .loading(origin)
    }

    // MARK: Reading

    func detail(_ service: ProviderID) -> ArtistDetail? {
        if case .loaded(let detail) = slots[service] { return detail }
        return nil
    }

    var originDetail: ArtistDetail? { detail(origin.provider) }

    /// Services with a page to show (loaded and confirmed), in order.
    var loadedServices: [ProviderID] { order.filter { detail($0) != nil && isConfirmed($0) } }

    /// Services for the switcher: loaded, or found and still loading.
    var switcherServices: [ProviderID] {
        order.filter { service in
            switch slots[service] {
            case .loaded: isConfirmed(service)
            case .loading: true
            default: false
            }
        }
    }

    func isLoading(_ service: ProviderID) -> Bool {
        switch slots[service] {
        case .searching, .loading: true
        default: false
        }
    }

    var isLoadingAny: Bool { order.contains(where: isLoading) }

    /// Nothing to show and nothing coming: every service failed or found nothing.
    var failure: String? {
        guard !isLoadingAny, loadedServices.isEmpty else { return nil }
        if case .failed(let message) = slots[origin.provider] { return message }
        return String(localized: "Not found.", bundle: .app)
    }

    /// A loosely named match counts once it shares a song or a release with the page's own service.
    private func isConfirmed(_ service: ProviderID) -> Bool {
        guard looseMatches.contains(service), service != origin.provider else { return true }
        guard let mine = originDetail, let theirs = detail(service) else { return false }
        let songs = Set(mine.topTracks.map(ArtistMerge.songKey))
        let releases = Set((mine.albums + mine.singles).map(ArtistMerge.releaseKey))
        return theirs.topTracks.contains { songs.contains(ArtistMerge.songKey($0)) }
            || (theirs.albums + theirs.singles).contains { releases.contains(ArtistMerge.releaseKey($0)) }
    }

    func isFollowed(_ service: ProviderID) -> Bool? { followOverride[service] ?? detail(service)?.isFollowed }

    func canFollow(_ service: ProviderID, _ model: AppModel) -> Bool {
        guard let provider = model.provider(service), provider.isSignedIn, provider.capabilities.contains(.follow) else { return false }
        return isFollowed(service) != nil
    }

    // MARK: Loading

    /// Loads the origin's page and, at the same time, looks for the artist on the other services and loads those.
    /// Each service shows as soon as it's ready; one failing doesn't stop the others.
    func load(_ model: AppModel, force: Bool) async {
        let origin = self.origin
        let others = model.browseProviders(.search).map(\.id).filter { $0 != origin.provider }
        let ordered = ProviderID.allCases.filter { others.contains($0) }
        order = [origin.provider] + ordered
        for gone in slots.keys where !order.contains(gone) { slots.removeValue(forKey: gone) }
        if force { followOverride = [:] }
        // Main-actor tasks side by side: each publishes as it finishes.
        let first = Task { await self.loadDetail(origin, model: model, force: force) }
        let tasks = [first] + ordered.map { service in
            Task {
                // Opened from a link, the artist has no name to look for until the page is there.
                if origin.name.isEmpty { await first.value }
                guard let named = origin.name.isEmpty ? self.originDetail?.artist : origin, !named.name.isEmpty else {
                    return self.set(service, .missing)
                }
                await self.link(service, name: named.name, model: model, force: force)
            }
        }
        await withTaskCancellationHandler {
            for task in tasks { await task.value }
        } onCancel: {
            for task in tasks { task.cancel() }
        }
    }

    private func set(_ service: ProviderID, _ slot: Slot) {
        guard slots[service] != slot else { return }
        slots[service] = slot
        revision += 1
    }

    private func loadDetail(_ artist: Artist, model: AppModel, force: Bool) async {
        let service = artist.provider
        guard let provider = model.provider(service) else { return set(service, .missing) }
        if detail(service) == nil { set(service, .loading(artist)) }
        let key = "artist:\(artist.id)"
        do {
            let detail: ArtistDetail = try await model.cached(key, force: force) { try await provider.artist(id: artist.providerID) }
            cacheKeys[service] = key
            set(service, .loaded(detail))
        } catch is CancellationError {
        } catch {
            // A failed refresh keeps what's shown.
            if detail(service) == nil { set(service, .failed(error.localizedDescription)) }
        }
    }

    private func link(_ service: ProviderID, name: String, model: AppModel, force: Bool) async {
        guard let provider = model.provider(service) else { return }
        var lookup: ArtistLinks.Lookup = force ? .unknown : ArtistLinks.lookup(origin, on: service)
        if lookup == .unknown {
            if detail(service) == nil { set(service, .searching) }
            do {
                let results = try await provider.search(name, scope: .artists)
                let match = ArtistLinks.best(results.artists, for: name)
                ArtistLinks.save(match, for: origin, on: service)
                lookup = match.map { .found($0.artist, score: $0.score) } ?? .missing
            } catch is CancellationError {
                return
            } catch {
                if detail(service) == nil { set(service, .failed(error.localizedDescription)) }
                return
            }
        }
        guard case .found(let artist, let score) = lookup else { return set(service, .missing) }
        if score < 100 { looseMatches.insert(service) } else { looseMatches.remove(service) }
        await loadDetail(artist, model: model, force: force)
    }

    // MARK: Follow

    func toggleFollow(_ service: ProviderID, _ model: AppModel) {
        guard let detail = detail(service), let current = isFollowed(service), let provider = model.provider(service) else { return }
        let follow = !current
        followOverride[service] = follow
        revision += 1
        Task {
            do {
                try await provider.setSaved(.artist(detail.artist), saved: follow)
                var updated = detail
                updated.isFollowed = follow
                if let key = cacheKeys[service] { model.cache.set(updated, for: key) }
                model.noteLibraryEdit(.artist(detail.artist), added: follow)
                let name = detail.artist.name
                model.show(AppModel.Toast(text: follow ? String(localized: "Following \(name)", bundle: .app)
                                                       : String(localized: "Unfollowed \(name)", bundle: .app),
                                          symbol: follow ? "person.crop.circle.badge.checkmark" : "person.crop.circle.badge.minus"))
            } catch {
                followOverride[service] = current
                revision += 1
                model.report(error)
            }
        }
    }
}
