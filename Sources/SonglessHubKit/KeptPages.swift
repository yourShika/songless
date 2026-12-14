import Foundation
import SonglessLogic

/// Playlists and albums as packs on disk (KeptPages.cs in the C# apps, the same rules): opened again, also after a restart
/// or on another of the listener's devices, a page comes from there while it is young enough, and its service isn't asked.
/// Thread-safe.
public final class KeptPages: @unchecked Sendable {
    /// As long as the pages of one run are kept; the listener's own playlists are changed elsewhere too, an album hardly
    /// ever is.
    public static let playlistAge: TimeInterval = 30 * 60, ownPlaylistAge: TimeInterval = 10 * 60, albumAge: TimeInterval = 7 * 24 * 3600
    private static let maxFiles = 300

    /// A page, and who is signed in at its service ("" for nobody): a playlist is kept for an account, an album for everybody.
    private struct Place: Hashable {
        var key: String
        var account: String
    }

    private let folder: URL
    private let packs: PackExchange?
    private let now: @Sendable () -> Date
    private let lock = NSLock()
    /// Which playlist goes on with a token.
    private var next: [String: Place] = [:]

    /// `packs`: the way to the other devices.
    public init(folder: URL, packs: PackExchange?, now: @escaping @Sendable () -> Date = { Date() }) {
        self.folder = folder
        self.packs = packs
        self.now = now
    }

    public static func playlistKey(_ service: ProviderID, _ id: String) -> String { "playlist:\(service.rawValue):\(id)" }
    public static func albumKey(_ service: ProviderID, _ id: String) -> String { "album:\(service.rawValue):\(id)" }

    private static func isAlbum(_ key: String) -> Bool { key.hasPrefix("album:") }

    /// Nil: nobody knows whose playlist it would be.
    private static func place(_ key: String, _ account: String?) -> Place? {
        isAlbum(key) ? Place(key: key, account: "") : account.map { Place(key: key, account: $0) }
    }

    /// The service of a page, by its key.
    public static func service(of key: String) -> ProviderID? {
        let parts = key.split(separator: ":", maxSplits: 2)
        return parts.count == 3 ? ProviderID(rawValue: String(parts[1])) : nil
    }

    /// Not a list of the account's own (liked songs) and no mix a service makes anew each time.
    static func isLasting(_ id: String) -> Bool {
        !id.isEmpty && !["LM", "VLLM", "LL", "VLLL", "SE", "VLSE", "collection"].contains(id) && !id.hasSuffix(":collection")
            && !id.hasPrefix("RD") && !id.hasPrefix("VLRD")
    }

    // MARK: Loading

    /// - Parameters:
    ///   - account: who is signed in at the service: "" for nobody, nil while that isn't known (it isn't kept then).
    ///   - fresh: the listener wants it as it is now.
    ///   - ask: the service.
    public func playlist(_ service: ProviderID, _ id: String, account: String?, fresh: Bool = false, isolation: isolated (any Actor)? = #isolation,
                         ask: () async throws -> PlaylistDetail) async throws -> PlaylistDetail {
        guard Self.isLasting(id), let place = Self.place(Self.playlistKey(service, id), account) else { return try await ask() }
        if !fresh {
            if let own = await read(place), let kept = Self.playlist(own) {
                remember(kept.continuation, place)
                return kept
            }
            let there = await packs?.ask(place.key, first: 1.5, whole: 4) { [self] pack -> PlaylistDetail? in
                guard isYoung(pack), let detail = Self.playlist(pack), detail.continuation == nil else { return nil }
                write(pack, place)
                return detail
            }
            if let there { return there }
        }
        let detail = try await ask()
        await off { self.keep(place, detail, at: nil) }
        return detail
    }

    public func album(_ service: ProviderID, _ id: String, fresh: Bool = false, isolation: isolated (any Actor)? = #isolation,
                      ask: () async throws -> AlbumDetail) async throws -> AlbumDetail {
        guard Self.isLasting(id), let place = Self.place(Self.albumKey(service, id), nil) else { return try await ask() }
        if !fresh {
            if let own = await read(place), let kept = Self.album(own) { return kept }
            let there = await packs?.ask(place.key, first: 1.5, whole: 4) { [self] pack -> AlbumDetail? in
                guard isYoung(pack), let detail = Self.album(pack) else { return nil }
                write(pack, place)
                return detail
            }
            if let there { return there }
        }
        let detail = try await ask()
        if !detail.tracks.isEmpty, let pack = Self.pack(place.key, detail, at: now()) { await off { self.write(pack, place) } }
        return detail
    }

    /// The next page of a playlist. With the last one it is kept whole, and can go to another device.
    public func tracks(_ token: String, isolation: isolated (any Actor)? = #isolation, ask: () async throws -> Page<Track>) async throws -> Page<Track> {
        let page = try await ask()
        guard let place = lock.withLock({ next.removeValue(forKey: token) }) else { return page }
        await off { [self] in
            guard let pack = readNow(place), var detail = Self.playlist(pack), detail.continuation == token else { return }
            // Round in circles, or with places of its own: from the service again the next time.
            guard page.positions == nil, page.unlistedEntries == nil, page.continuation != token, !page.items.isEmpty else { return remove(place) }
            detail.entryCount = (detail.entryCount ?? detail.tracks.count) + (page.entryCount ?? page.items.count)
            detail.tracks += page.items
            detail.continuation = page.continuation
            keep(place, detail, at: pack.items.first?.at)
        }
        return page
    }

    /// Files are read and written off the caller's actor.
    private func off<T: Sendable>(_ work: @escaping @Sendable () -> T) async -> T { await Task.detached(priority: .userInitiated, operation: work).value }

    // MARK: Keeping

    private func keep(_ place: Place, _ detail: PlaylistDetail, at: Int64?) {
        // Places of songs that aren't listed are needed to change the playlist, and only the service knows them.
        guard !detail.tracks.isEmpty, detail.positions == nil, detail.unlistedEntries == nil, !detail.playlist.isLikedSongs,
              let pack = Self.pack(place.key, detail, at: at.map { Date(timeIntervalSince1970: Double($0) / 1000) } ?? now()) else { return remove(place) }
        write(pack, place)
        remember(detail.continuation, place)
    }

    private func remember(_ token: String?, _ place: Place) {
        guard let token else { return }
        lock.withLock {
            if next.count > 200 { next = [:] }
            next[token] = place
        }
    }

    /// For another device: the page while it is young, and only with all its songs.
    public func give(_ key: String, account: String?) -> SongPack? {
        guard let place = Self.place(key, account), let pack = readNow(place), pack.items.first?.info["continuation"] == nil else { return nil }
        return pack
    }

    /// The page was changed here.
    public func forget(_ key: String, account: String?) {
        if let place = Self.place(key, account) { remove(place) }
    }

    private func remove(_ place: Place) { lock.withLock { try? FileManager.default.removeItem(at: file(place)) } }

    // MARK: Packs

    static func pack(_ key: String, _ detail: PlaylistDetail, at: Date) -> SongPack? {
        var info: [String: String] = [:]
        info["continuation"] = detail.continuation
        if detail.playlist.isEditable { info["own"] = "1" }
        info["entries"] = detail.entryCount.map(String.init)
        let encoder = JSONEncoder()
        guard let head = try? encoder.encode(detail.playlist), let songs = try? encoder.encode(detail.tracks) else { return nil }
        return SongPack(key: key, items: [PackItem(kind: PackKind.playlist, bytes: head, info: info, at: Int64(at.timeIntervalSince1970 * 1000)),
                                          PackItem(kind: PackKind.tracks, bytes: songs)])
    }

    static func pack(_ key: String, _ detail: AlbumDetail, at: Date) -> SongPack? {
        var info: [String: String] = [:]
        info["summary"] = detail.summary
        info["footnote"] = detail.footnote
        let encoder = JSONEncoder()
        guard let head = try? encoder.encode(detail.album), let songs = try? encoder.encode(detail.tracks) else { return nil }
        var pack = SongPack(key: key, items: [PackItem(kind: PackKind.album, bytes: head, info: info, at: Int64(at.timeIntervalSince1970 * 1000)),
                                              PackItem(kind: PackKind.tracks, bytes: songs)])
        if !detail.moreByArtist.isEmpty, let more = try? encoder.encode(detail.moreByArtist) { pack.items.append(PackItem(kind: PackKind.more, bytes: more)) }
        return pack
    }

    private static func decode<T: Decodable>(_ type: T.Type, _ item: PackItem?) -> T? {
        item.flatMap { try? JSONDecoder().decode(type, from: $0.bytes) }
    }

    static func playlist(_ pack: SongPack) -> PlaylistDetail? {
        guard let head = pack.item(PackKind.playlist), let playlist = decode(Playlist.self, head),
              let tracks = decode([Track].self, pack.item(PackKind.tracks)), !tracks.isEmpty else { return nil }
        return PlaylistDetail(playlist: playlist, tracks: tracks, continuation: head.info["continuation"], entryCount: head.info["entries"].flatMap { Int($0) })
    }

    static func album(_ pack: SongPack) -> AlbumDetail? {
        guard let head = pack.item(PackKind.album), let album = decode(Album.self, head),
              let tracks = decode([Track].self, pack.item(PackKind.tracks)), !tracks.isEmpty else { return nil }
        return AlbumDetail(album: album, tracks: tracks, summary: head.info["summary"], footnote: head.info["footnote"],
                           moreByArtist: decode([Album].self, pack.item(PackKind.more)) ?? [])
    }

    private func isYoung(_ pack: SongPack) -> Bool {
        guard let head = pack.items.first, let at = head.at else { return false }
        let age = now().timeIntervalSince1970 - Double(at) / 1000
        // Two devices' clocks are never quite the same.
        return age >= -60 && age < (Self.isAlbum(pack.key) ? Self.albumAge : head.info["own"] != nil ? Self.ownPlaylistAge : Self.playlistAge)
    }

    // MARK: Files

    private func file(_ place: Place) -> URL {
        folder.appendingPathComponent(PackExchange.name(of: Self.isAlbum(place.key) ? place.key : place.key + "|" + place.account) + "." + SongPack.format)
    }

    private func read(_ place: Place) async -> SongPack? { await off { self.readNow(place) } }

    private func readNow(_ place: Place) -> SongPack? {
        guard let data = lock.withLock({ try? Data(contentsOf: file(place)) }), let pack = SongPack(data), pack.key == place.key, isYoung(pack) else { return nil }
        return pack
    }

    private func write(_ pack: SongPack, _ place: Place) {
        guard let data = try? pack.data() else { return }
        lock.withLock {
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            guard (try? data.write(to: file(place), options: .atomic)) != nil,
                  let names = try? FileManager.default.contentsOfDirectory(atPath: folder.path), names.count > Self.maxFiles else { return }
            let dated = names.map { name -> (URL, Date) in
                let url = folder.appendingPathComponent(name)
                return (url, (try? FileManager.default.attributesOfItem(atPath: url.path)[.modificationDate] as? Date) ?? .distantPast)
            }
            for (url, _) in dated.sorted(by: { $0.1 < $1.1 }).prefix(names.count - Self.maxFiles * 9 / 10) { try? FileManager.default.removeItem(at: url) }
        }
    }
}
