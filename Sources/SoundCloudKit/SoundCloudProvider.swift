import Foundation
import Observation
import OpenMusicCore
import SwiftUI

/// SoundCloud through api-v2, the API soundcloud.com itself uses (see `SoundCloudClient` for the client_id).
///
/// Signed out it searches, opens playlists, albums and artists (SoundCloud users), and plays. Signed in (the web
/// session's token, from `SoundCloudSignInView`) it adds the listener's likes, playlists and follows, and liking.
/// Network and JSON work happens on `SoundCloudClient` and `SoundCloudStreamResolver` (actors); this class only
/// publishes results on the main actor.
@MainActor
@Observable
public final class SoundCloudProvider: MusicProvider {
    public let id: ProviderID = .soundcloud
    public private(set) var authStatus: AuthStatus = .signedOut

    @ObservationIgnored let client: SoundCloudClient
    @ObservationIgnored public let streamResolver: SoundCloudStreamResolver
    @ObservationIgnored public let playbackEngine: any PlaybackEngine
    /// The signed-in listener's user id: likes and playlists live under `/users/{id}`.
    @ObservationIgnored private var userID: String?
    /// Liked track ids, read once per session for the heart and kept up to date by `setLiked`.
    @ObservationIgnored private var likedIDs: Set<String>?
    /// Bumped by each sign-in and sign-out, so a slow sign-in that was overtaken doesn't land afterwards.
    @ObservationIgnored private var signInGeneration = 0
    @ObservationIgnored private var checkingToken = false

    /// How many tracks of a playlist load at once; the rest come as `playlistTracks(continuation:)` pages.
    static let pageSize = 50

    public init() {
        let client = SoundCloudClient()
        let resolver = SoundCloudStreamResolver(client: client)
        self.client = client
        self.streamResolver = resolver
        self.playbackEngine = AVPlaybackEngine(resolver: resolver)
    }

    public var capabilities: ProviderCapabilities {
        var caps: ProviderCapabilities = [.search, .home, .explore, .radio, .lyrics, .playback]
        if authStatus.isSignedIn { caps.formUnion([.library, .like, .follow, .playlistEditing, .playlistInsert]) }
        return caps
    }

    // MARK: Account

    public func resumeSavedSession() async {
        guard authStatus == .signedOut, let token = SoundCloudCredentials.loadToken(),
              let saved = Keychain.codable(AccountInfo.self, for: SoundCloudCredentials.accountKey) else { return }
        let generation = signInGeneration
        await client.setToken(token)
        guard generation == signInGeneration, authStatus == .signedOut else { return }
        userID = saved.id
        authStatus = .signedIn(saved)
    }

    public func restoreSession() async {
        let refused: @Sendable () -> Void = { [weak self] in
            guard let self else { return }
            Task { @MainActor in await self.tokenRefused() }
        }
        await client.setTokenRefusedHandler(refused)
        guard let token = SoundCloudCredentials.loadToken() else { return }
        await client.setToken(token)
        let cached = Keychain.codable(AccountInfo.self, for: SoundCloudCredentials.accountKey)
        if let cached {
            userID = cached.id
            authStatus = .signedIn(cached)
        }
        let generation = signInGeneration
        do {
            let info = Self.account(try await client.me())
            // Signed out or in as someone else while the answer was out.
            guard generation == signInGeneration else { return }
            userID = info.id
            Keychain.setCodable(info, for: SoundCloudCredentials.accountKey)
            authStatus = .signedIn(info)
        } catch ProviderError.notSignedIn {
            guard generation == signInGeneration else { return }
            // The session ended on SoundCloud (signed out on the web, password changed).
            diag("soundcloud", "the saved sign-in was refused at launch")
            await renewOrForget(refused: token)
        } catch {
            // Offline at launch: keep the saved account so the library stays.
            if cached == nil { authStatus = .signedIn(AccountInfo(name: "SoundCloud")) }
        }
    }

    /// Checks the token from the sign-in page with `/me`, then saves it. Throws, leaving the session as it was, when
    /// SoundCloud doesn't take it or the Keychain doesn't save it.
    func signIn(token: String) async throws {
        signInGeneration &+= 1
        let generation = signInGeneration
        let previous = authStatus
        authStatus = .signingIn
        do {
            let me: SCUser
            do {
                me = try await SoundCloudClient(token: token).me()
            } catch ProviderError.notSignedIn {
                throw SoundCloudSignInError.refused
            }
            guard generation == signInGeneration, !Task.isCancelled else { throw CancellationError() }
            try SoundCloudCredentials.storeToken(token)
            await client.setToken(token)
            let info = Self.account(me)
            userID = info.id
            likedIDs = nil
            Keychain.setCodable(info, for: SoundCloudCredentials.accountKey)
            authStatus = .signedIn(info)
        } catch {
            if generation == signInGeneration {
                let cancelled = error is CancellationError || Task.isCancelled
                authStatus = previous.isSignedIn ? previous : cancelled ? .signedOut : .failed(error.localizedDescription)
            }
            if !(error is SoundCloudSignInError) { diag("soundcloud", "sign-in failed: \(error.localizedDescription)") }
            throw error
        }
    }

    public func makeSignInView(onFinish: @escaping @MainActor () -> Void) -> AnyView {
        AnyView(SoundCloudSignInView(provider: self, onFinish: onFinish))
    }

    public func makeSettingsView() -> AnyView {
        AnyView(SoundCloudSettingsView())
    }

    public func signOut() async {
        try? await trySignOut()
    }

    /// Deletes the saved token first: if the Keychain refuses, this throws and the session stays.
    public func trySignOut() async throws {
        try SoundCloudCredentials.storeToken(nil)
        await forgetSignIn()
    }

    private func forgetSignIn() async {
        signInGeneration &+= 1
        try? SoundCloudCredentials.storeToken(nil)
        Keychain.setCodable(AccountInfo?.none, for: SoundCloudCredentials.accountKey)
        await client.setToken(nil)
        userID = nil
        likedIDs = nil
        authStatus = .signedOut
        // The web view's session too, so the next sign-in can pick another account.
        await SoundCloudWebSession.clear()
    }

    /// A request came back refused with the token (it then went through signed out). Signs out only when `/me`
    /// confirms the session is over, not for one odd answer.
    private func tokenRefused() async {
        guard authStatus.isSignedIn, !checkingToken else { return }
        checkingToken = true
        defer { checkingToken = false }
        do {
            _ = try await client.me()
        } catch ProviderError.notSignedIn {
            diag("soundcloud", "SoundCloud no longer accepts the saved sign-in")
            await renewOrForget(refused: await client.token)
        } catch {}
    }

    /// SoundCloud refused the saved token. The sign-in page's own web session may still be signed in, with a newer
    /// token (one SoundCloud let run out): that one is taken when SoundCloud takes it. Otherwise this signs out.
    private func renewOrForget(refused: String?) async {
        let generation = signInGeneration
        if !Self.keepsWebSessionAlone, let fresh = await SoundCloudWebSession.renewedToken(refusing: refused),
           let me = try? await SoundCloudClient(token: fresh).me(), generation == signInGeneration,
           (try? SoundCloudCredentials.storeToken(fresh)) != nil {
            await client.setToken(fresh)
            let info = Self.account(me)
            if info.id != userID { likedIDs = nil }
            userID = info.id
            Keychain.setCodable(info, for: SoundCloudCredentials.accountKey)
            authStatus = .signedIn(info)
            diag("soundcloud", "took the newer sign-in from the sign-in page's session")
            return
        }
        guard generation == signInGeneration else { return }
        diag("soundcloud", "no newer sign-in; signed out")
        await forgetSignIn()
    }

    /// Test runs with an isolated Keychain leave the shared web session alone.
    private static var keepsWebSessionAlone: Bool {
        #if DEBUG
        Keychain.isIsolated
        #else
        false
        #endif
    }

    static func account(_ me: SCUser) -> AccountInfo {
        AccountInfo(name: me.username ?? me.fullName ?? "SoundCloud",
                    avatar: SCMap.artwork(me.avatarUrl)?.url(minPixels: 300),
                    detail: me.permalink.map { "soundcloud.com/\($0)" },
                    id: me.id.value)
    }

    private func signedInUser() throws -> String {
        guard authStatus.isSignedIn, let userID else { throw ProviderError.notSignedIn }
        return userID
    }

    // MARK: Browse

    public func home() async throws -> [Shelf] {
        let client = self.client
        async let trending = client.trending(limit: 20)
        async let selections = client.selections()
        var shelves: [Shelf] = []
        if let uid = userID, authStatus.isSignedIn,
           let likes = try? await client.likes("/users/\(uid)/track_likes", limit: 20, auth: .required) {
            let tracks = likes.items.compactMap { $0.track.flatMap(SCMap.track) }
            if !tracks.isEmpty {
                shelves.append(Shelf(id: "soundcloud-likes", title: "Your Likes", subtitle: "SoundCloud", style: .trackList,
                                     items: tracks.map(MediaItem.track), moreToken: "likes"))
            }
        }
        let charts = try? await trending
        if let charts, !charts.isEmpty { shelves.append(Self.trendingShelf(charts)) }
        let rows = (try? await selections) ?? []
        // One of SoundCloud's own rows: Home already has every service's picks.
        if let first = rows.compactMap(Self.selectionShelf).first { shelves.append(first) }
        if shelves.isEmpty, charts == nil { throw ProviderError.network(String(localized: "SoundCloud didn't answer.", bundle: .app)) }
        return shelves
    }

    public func explore() async throws -> [Shelf] {
        let client = self.client
        async let trending = client.trending(limit: 30)
        async let selections = client.selections()
        var shelves: [Shelf] = []
        let charts = try? await trending
        if let charts, !charts.isEmpty { shelves.append(Self.trendingShelf(charts)) }
        shelves += ((try? await selections) ?? []).compactMap(Self.selectionShelf)
        if shelves.isEmpty, charts == nil { throw ProviderError.network(String(localized: "SoundCloud didn't answer.", bundle: .app)) }
        return shelves
    }

    public func shelf(moreToken: String) async throws -> Shelf {
        switch moreToken {
        case "trending":
            return Self.trendingShelf(try await client.trending(limit: 50))
        case "likes":
            let uid = try signedInUser()
            let likes = try await client.likes("/users/\(uid)/track_likes", limit: 100, auth: .required)
            return Shelf(id: "soundcloud-likes", title: "Your Likes", subtitle: "SoundCloud", style: .trackList,
                         items: likes.items.compactMap { $0.track.flatMap(SCMap.track) }.map(MediaItem.track))
        default:
            throw ProviderError.notFound
        }
    }

    private static func trendingShelf(_ tracks: [SCTrack]) -> Shelf {
        Shelf(id: "soundcloud-trending", title: "Trending on SoundCloud", style: .trackList,
              items: tracks.compactMap(SCMap.track).map(MediaItem.track), moreToken: "trending")
    }

    private static func selectionShelf(_ selection: SCSelection) -> Shelf? {
        let items = (selection.items?.items ?? []).filter { $0.kind == "playlist" || $0.kind == "system-playlist" }.map(SCMap.item)
        guard !items.isEmpty else { return nil }
        return Shelf(id: "soundcloud-" + (selection.urn ?? selection.title ?? "selection"), title: selection.title ?? "SoundCloud",
                     subtitle: "SoundCloud", style: .carousel, items: items)
    }

    // MARK: Search

    public func search(_ query: String, scope: SearchScope) async throws -> SearchResults {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return SearchResults() }
        let client = self.client
        switch scope {
        case .songs:
            return SearchResults(tracks: try await client.searchTracks(q, limit: 50).items.compactMap(SCMap.track))
        case .artists:
            return SearchResults(artists: try await client.searchUsers(q, limit: 30).items.map(SCMap.artist))
        case .playlists:
            return SearchResults(playlists: try await client.searchPlaylists(q, albums: false, limit: 30).items.map(SCMap.playlist))
        case .albums:
            return SearchResults(albums: try await client.searchPlaylists(q, albums: true, limit: 30).items.map(SCMap.album))
        case .all:
            async let tracks = client.searchTracks(q, limit: 20)
            async let users = client.searchUsers(q, limit: 6)
            async let playlists = client.searchPlaylists(q, albums: false, limit: 10)
            async let albums = client.searchPlaylists(q, albums: true, limit: 8)
            // Each part on its own: one failing list doesn't cost the others.
            let t = try? await tracks, u = try? await users, p = try? await playlists, a = try? await albums
            // All four failed: report why the songs did.
            if t == nil, u == nil, p == nil, a == nil { _ = try await tracks }
            var results = SearchResults(tracks: (t?.items ?? []).compactMap(SCMap.track),
                                        albums: (a?.items ?? []).map(SCMap.album),
                                        artists: (u?.items ?? []).map(SCMap.artist),
                                        playlists: (p?.items ?? []).map(SCMap.playlist))
            // The top result only when an artist is exactly what was typed; otherwise the other services' top stands.
            if let artist = results.artists.first, Self.fold(artist.name) == Self.fold(q) { results.top = .artist(artist) }
            return results
        }
    }

    private static func fold(_ s: String) -> String {
        s.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil).filter { !$0.isWhitespace }
    }

    public func searchSuggestions(_ query: String) async throws -> [String] {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return [] }
        return try await client.suggestions(q)
    }

    // MARK: Entities

    public func track(id: String) async throws -> Track {
        guard let track = SCMap.track(try await client.track(id: id)) else { throw ProviderError.notFound }
        return track
    }

    /// What a soundcloud.com link points at: a song, a playlist or album, or an artist.
    public func resolve(link: URL) async throws -> MediaItem {
        try await client.resolve(link)
    }

    public func album(id: String) async throws -> AlbumDetail {
        let set = try await client.playlist(id: id)
        let tracks = try await allTracks(of: set)
        let minutes = Int((tracks.compactMap(\.duration).reduce(0, +) / 60).rounded())
        var footnote = tracks.count == 1 ? String(localized: "1 song", bundle: .app) : String(localized: "\(tracks.count) songs", bundle: .app)
        if minutes > 0 { footnote += ", " + String(localized: "\(minutes) minutes", bundle: .app) }
        if let year = SCMap.year(set.releaseDate ?? set.displayDate) { footnote += " · \(year)" }
        return AlbumDetail(album: SCMap.album(set), tracks: tracks,
                           summary: set.description.flatMap { $0.isEmpty ? nil : $0 }, footnote: footnote)
    }

    public func artist(id: String) async throws -> ArtistDetail {
        let client = self.client
        async let user = client.user(id: id)
        async let top = client.userTracks("/users/\(id)/toptracks", limit: 20)
        async let latest = client.userTracks("/users/\(id)/tracks", limit: 20)
        async let sets = client.userPlaylists("/users/\(id)/albums", limit: 30)
        async let playlists = client.userPlaylists("/users/\(id)/playlists_without_albums", limit: 20)
        async let related = client.users("/users/\(id)/relatedartists", limit: 12)
        let signedIn = authStatus.isSignedIn
        async let followings: Set<String>? = signedIn ? (try? await client.followedUserIDs()) : nil
        let u = try await user
        // Top tracks when SoundCloud ranks them; else the latest uploads (smaller artists have no ranking).
        var tracks = ((try? await top)?.items ?? []).compactMap(SCMap.track)
        if tracks.isEmpty { tracks = ((try? await latest)?.items ?? []).compactMap(SCMap.track) }
        let albums = ((try? await sets)?.items ?? []).map(SCMap.album)
        return ArtistDetail(
            artist: SCMap.artist(u),
            topTracks: tracks,
            albums: albums.filter { $0.kind == .album || $0.kind == .compilation },
            singles: albums.filter { $0.kind == .single || $0.kind == .ep },
            playlists: ((try? await playlists)?.items ?? []).map(SCMap.playlist),
            related: ((try? await related)?.items ?? []).map(SCMap.artist),
            bio: u.description.flatMap { $0.isEmpty ? nil : $0 },
            radioSeed: "user:\(id)",
            isFollowed: await followings.map { $0.contains(id) }
        )
    }

    /// Albums and single uploads: on SoundCloud most songs come out alone. Two requests.
    public func newReleases(artistID id: String) async throws -> [ArtistRelease] {
        async let latest = client.userTracks("/users/\(id)/tracks", limit: 20)
        async let sets = client.userPlaylists("/users/\(id)/albums", limit: 10)
        let songs = try await latest.items.compactMap { song in
            SCMap.track(song).map { ArtistRelease(item: .track($0), date: song.releaseDate ?? song.displayDate) }
        }
        let albums = ((try? await sets)?.items ?? []).map { ArtistRelease(item: .album(SCMap.album($0)), date: $0.releaseDate ?? $0.displayDate) }
        return albums + songs
    }

    /// The first `pageSize` tracks; the rest by id in the continuation (`ids:1,2,3`), fetched a page at a time.
    public func playlist(id: String) async throws -> PlaylistDetail {
        let set = try await client.playlist(id: id)
        let entries = set.tracks?.items ?? []
        let first = try await resolve(Array(entries.prefix(Self.pageSize)))
        let rest = entries.dropFirst(Self.pageSize).map(\.id.value)
        var playlist = SCMap.playlist(set)
        if playlist.artwork == nil { playlist.artwork = first.first(where: { $0.artwork != nil })?.artwork }
        return PlaylistDetail(playlist: playlist, tracks: first, continuation: Self.continuation(rest))
    }

    public func playlistTracks(continuation: String) async throws -> Page<Track> {
        guard continuation.hasPrefix("ids:") else { throw ProviderError.notFound }
        let ids = continuation.dropFirst(4).split(separator: ",").map(String.init)
        let page = try await client.tracks(ids: Array(ids.prefix(Self.pageSize))).compactMap(SCMap.track)
        return Page(items: page, continuation: Self.continuation(Array(ids.dropFirst(Self.pageSize))))
    }

    private static func continuation(_ ids: [String]) -> String? {
        ids.isEmpty ? nil : "ids:" + ids.joined(separator: ",")
    }

    /// A set's entries as tracks, in order: the full ones as they are, the stubs (`{id}` only) fetched.
    private func resolve(_ entries: [SCTrack]) async throws -> [Track] {
        let stubs = entries.filter(\.isStub).map(\.id.value)
        var fetched: [String: SCTrack] = [:]
        if !stubs.isEmpty {
            for track in try await client.tracks(ids: stubs) { fetched[track.id.value] = track }
        }
        return entries.compactMap { entry in (entry.isStub ? fetched[entry.id.value] : entry).flatMap(SCMap.track) }
    }

    private func allTracks(of set: SCPlaylist) async throws -> [Track] {
        try await resolve(set.tracks?.items ?? [])
    }

    // MARK: Library

    public func library(_ kind: LibraryKind, continuation: String?) async throws -> Page<MediaItem> {
        let uid = try signedInUser()
        switch kind {
        case .likedSongs:
            let page = try await client.likes(continuation ?? "/users/\(uid)/track_likes", limit: 50, auth: .required)
            return Page(items: page.items.compactMap { $0.track.flatMap(SCMap.track) }.map(MediaItem.track), continuation: page.nextHref)
        case .playlists:
            // The listener's own playlists (first page only, up to 200), then the ones they liked, page by page.
            var items: [MediaItem] = []
            if continuation == nil {
                let own = try await client.userPlaylists("/users/\(uid)/playlists_without_albums", limit: 200)
                items += own.items.map { MediaItem.playlist(SCMap.playlist($0)) }
            }
            let liked = try await client.likes(continuation ?? "/users/\(uid)/playlist_likes", limit: 50, auth: .required)
            items += liked.items.compactMap(\.playlist).filter { !SCMap.isAlbum($0) }.map { MediaItem.playlist(SCMap.playlist($0)) }
            return Page(items: items, continuation: liked.nextHref)
        case .albums:
            let liked = try await client.likes(continuation ?? "/users/\(uid)/playlist_likes", limit: 50, auth: .required)
            return Page(items: liked.items.compactMap(\.playlist).filter(SCMap.isAlbum).map { MediaItem.album(SCMap.album($0)) },
                        continuation: liked.nextHref)
        case .artists:
            let page = try await client.users(continuation ?? "/users/\(uid)/followings", limit: 50, auth: .required)
            return Page(items: page.items.map { MediaItem.artist(SCMap.artist($0)) }, continuation: page.nextHref)
        case .recentlyPlayed:
            // Best effort: History on this iPhone covers it when SoundCloud's own isn't readable.
            guard continuation == nil, let page = try? await client.likes("/me/play-history/tracks", limit: 25, auth: .required) else {
                return Page(items: [])
            }
            return Page(items: page.items.compactMap { $0.track.flatMap(SCMap.track) }.map(MediaItem.track))
        case .songs:
            // SoundCloud has no library of saved songs apart from likes (Liked Songs).
            return Page(items: [])
        }
    }

    public func setLiked(_ track: Track, liked: Bool) async throws {
        let uid = try signedInUser()
        try await client.write(liked ? "PUT" : "DELETE", "/users/\(uid)/track_likes/\(track.providerID)")
        if liked { likedIDs?.insert(track.providerID) } else { likedIDs?.remove(track.providerID) }
    }

    public func isLiked(_ track: Track) async throws -> Bool {
        guard authStatus.isSignedIn, let uid = userID else { return false }
        if let likedIDs { return likedIDs.contains(track.providerID) }
        let ids: Set<String>
        do {
            ids = try await client.likedTrackIDs()
        } catch {
            // The id list isn't readable: the latest likes are the next best thing.
            let page = try await client.likes("/users/\(uid)/track_likes", limit: 200, auth: .required)
            ids = Set(page.items.compactMap { $0.track?.id.value })
        }
        likedIDs = ids
        return ids.contains(track.providerID)
    }

    /// Songs are liked, playlists and albums liked, artists followed.
    public func setSaved(_ item: MediaItem, saved: Bool) async throws {
        let uid = try signedInUser()
        switch item {
        case .track(let track):
            try await setLiked(track, liked: saved)
        case .playlist(let p) where !p.providerID.hasPrefix("soundcloud:"):
            try await client.write(saved ? "PUT" : "DELETE", "/users/\(uid)/playlist_likes/\(p.providerID)")
        case .album(let a):
            try await client.write(saved ? "PUT" : "DELETE", "/users/\(uid)/playlist_likes/\(a.providerID)")
        case .artist(let a):
            try await client.write(saved ? "POST" : "DELETE", "/me/followings/\(a.providerID)")
        case .playlist:
            throw ProviderError.notSupported(String(localized: "Saving SoundCloud's own mixes", bundle: .app))
        }
    }

    /// A private playlist on the signed-in account (Convert Playlist makes these).
    public func createPlaylist(title: String, description: String?) async throws -> Playlist {
        let made = try await client.createPlaylist(title: title, description: description, trackIDs: [])
        diag("soundcloud", "created playlist \(made.id.value)")
        return SCMap.playlist(made)
    }

    public func deletePlaylist(id: String) async throws {
        _ = try signedInUser()
        try await client.write("DELETE", "/playlists/\(id)")
    }

    /// SoundCloud edits a playlist as a whole: its current tracks are read, the new ones appended, and the list sent back.
    public func add(_ tracks: [Track], toPlaylist playlistID: String) async throws {
        guard !tracks.isEmpty else { return }
        let current = try await client.playlistTrackIDs(playlistID)
        var seen = Set(current)
        let fresh = tracks.map(\.providerID).filter { seen.insert($0).inserted }
        guard !fresh.isEmpty else { return }
        try await client.setPlaylistTracks(playlistID, trackIDs: current + fresh)
    }

    public func remove(_ tracks: [Track], fromPlaylist playlistID: String) async throws {
        guard !tracks.isEmpty else { return }
        let gone = Set(tracks.map(\.providerID))
        let current = try await client.playlistTrackIDs(playlistID)
        guard current.contains(where: gone.contains) else { throw ProviderError.notFound }
        try await client.setPlaylistTracks(playlistID, trackIDs: current.filter { !gone.contains($0) })
    }

    public func insert(_ tracks: [Track], intoPlaylist playlistID: String, at position: Int) async throws {
        let current = try await client.playlistTrackIDs(playlistID)
        var seen = Set(current)
        let fresh = tracks.map(\.providerID).filter { seen.insert($0).inserted }
        guard !fresh.isEmpty else { return }
        var ids = current
        ids.insert(contentsOf: fresh, at: max(0, min(current.count, position)))
        try await client.setPlaylistTracks(playlistID, trackIDs: ids)
    }

    /// One request sets the whole list; batches keep each one a sensible size.
    public var playlistEditBatchSize: Int? { 100 }

    // MARK: Playback support

    /// SoundCloud's related tracks: what its own autoplay continues with.
    public func radio(seed: Track) async throws -> [Track] {
        try await client.related(trackID: seed.providerID, limit: 30).compactMap(SCMap.track).filter(\.isPlayable)
    }

    /// `user:{id}` (an artist's radio): their top tracks, then what's related to the first. A bare id is a track.
    public func radio(seedID: String) async throws -> [Track] {
        guard seedID.hasPrefix("user:") else {
            return try await client.related(trackID: seedID, limit: 30).compactMap(SCMap.track).filter(\.isPlayable)
        }
        let id = String(seedID.dropFirst(5))
        var tracks = try await client.userTracks("/users/\(id)/toptracks", limit: 20).items.compactMap(SCMap.track)
        if tracks.isEmpty { tracks = try await client.userTracks("/users/\(id)/tracks", limit: 20).items.compactMap(SCMap.track) }
        if let first = tracks.first, let more = try? await client.related(trackID: first.providerID, limit: 20) {
            let seen = Set(tracks.map(\.id))
            tracks += more.compactMap(SCMap.track).filter { !seen.contains($0.id) }
        }
        return tracks.filter(\.isPlayable)
    }

    /// SoundCloud has no lyrics; LRCLIB may, when the track names a known artist and song.
    public func lyrics(for track: Track) async throws -> Lyrics? {
        guard let artist = track.artists.first?.name else { return nil }
        // Uploads often read "Artist - Song": search for the song part.
        var title = track.title
        if let dash = title.range(of: " - "), title[..<dash.lowerBound].localizedCaseInsensitiveContains(artist) {
            title = String(title[dash.upperBound...])
        }
        return try await LRCLibClient().lyrics(title: title, artist: artist, album: track.album?.title, duration: track.duration)
    }
}

enum SoundCloudSignInError: LocalizedError {
    case refused

    var errorDescription: String? {
        switch self {
        case .refused: String(localized: "SoundCloud didn't accept this sign-in. Sign in again.", bundle: .app)
        }
    }
}
