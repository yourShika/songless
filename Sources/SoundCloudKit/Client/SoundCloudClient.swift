import Foundation
import OpenMusicCore

/// api-v2.soundcloud.com, the API soundcloud.com itself uses. SoundCloud gives no API keys to new apps, so requests
/// carry the web app's own `client_id`, read from soundcloud.com's scripts and kept in UserDefaults until SoundCloud
/// refuses it (then read again). Signed in, requests also carry the web session's token (`Authorization: OAuth …`).
///
/// An actor: requests and JSON decoding run off the main actor.
actor SoundCloudClient {
    static let apiBase = "https://api-v2.soundcloud.com"
    /// Desktop Safari: with another user agent soundcloud.com serves its mobile site, whose scripts are elsewhere.
    static let userAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.5 Safari/605.1.15"
    static let clientIDKey = "soundcloud.clientID"

    enum Auth {
        /// Never send the token.
        case none
        /// Send it when signed in (Go+ streams, private playlists); fall back to signed out if SoundCloud refuses it.
        case optional
        /// Only with the token; throws `notSignedIn` without one.
        case required
    }

    private var clientID: String?
    private var scrape: Task<String, any Error>?
    private var lastScrape: Date?
    private(set) var token: String?
    /// Called when SoundCloud refused the token on a request that then went through without it.
    private var onTokenRefused: (@Sendable () -> Void)?

    private let decoder: JSONDecoder = {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return decoder
    }()

    /// Where the client_id is kept between launches.
    private let defaults: UserDefaults
    /// Tests only (a stub `URLProtocol`): every request goes through this session. The app uses `HTTP`'s sessions.
    private let session: URLSession?

    init(token: String? = nil, defaults: UserDefaults = .standard, session: URLSession? = nil) {
        self.token = token
        self.defaults = defaults
        self.session = session
        clientID = defaults.string(forKey: Self.clientIDKey)
    }

    func setToken(_ token: String?) { self.token = token }

    func setTokenRefusedHandler(_ handler: @escaping @Sendable () -> Void) { onTokenRefused = handler }

    var hasToken: Bool { token != nil }

    // MARK: Requests

    /// Sends a request and returns the body. `path` is an api-v2 path ("/tracks/1") or a full URL (a `next_href`, a
    /// transcoding's URL), whose own query is kept as it is: SoundCloud refuses a `next_href` offset re-encoded.
    func data(_ method: String = "GET", _ path: String, query: [String: String] = [:], auth: Auth = .optional, body: Data? = nil) async throws -> Data {
        if auth == .required, token == nil { throw ProviderError.notSignedIn }
        var withToken = auth != .none && token != nil
        var refreshedClientID = false
        while true {
            let cid = try await currentClientID()
            var request = try Self.request(method, path, query: query, clientID: cid, token: withToken ? token : nil)
            if let body {
                request.httpBody = body
                request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            }
            let (data, status) = try await send(request, uncached: withToken || method != "GET")
            switch status {
            case 200..<300:
                return data
            case 401, 403:
                // Usually a client_id SoundCloud retired: read the current one and try once more.
                if !refreshedClientID, await refreshClientID(rejected: cid) {
                    refreshedClientID = true
                    continue
                }
                // A token SoundCloud no longer takes fails every request, public ones too: read signed out.
                if withToken, auth == .optional {
                    diag("soundcloud", "\(method) \(Self.logPath(request)) → \(status) with the sign-in; retrying signed out")
                    withToken = false
                    onTokenRefused?()
                    continue
                }
                diag("soundcloud", "\(method) \(Self.logPath(request)) → \(status)")
                throw ProviderError.notSignedIn
            case 404:
                diag("soundcloud", "\(method) \(Self.logPath(request)) → 404")
                throw ProviderError.notFound
            case 429:
                diag("soundcloud", "\(method) \(Self.logPath(request)) → 429")
                throw ProviderError.rateLimited
            default:
                // diag blanks what looks like a secret in it (LogRedaction).
                let body = String(decoding: data.prefix(200), as: UTF8.self)
                diag("soundcloud", "\(method) \(Self.logPath(request)) → \(status) \(body)")
                throw ProviderError.server(status, body)
            }
        }
    }

    func get<T: Decodable>(_ type: T.Type, _ path: String, query: [String: String] = [:], auth: Auth = .optional) async throws -> T {
        let body = try await data("GET", path, query: query, auth: auth)
        do {
            return try decoder.decode(T.self, from: body)
        } catch {
            let why = String(String(describing: error).prefix(240))
            diag("soundcloud", "unexpected JSON from \(path.split(separator: "?").first ?? ""): \(why)")
            throw ProviderError.decoding(String(localized: "SoundCloud sent something unexpected.", bundle: .app))
        }
    }

    private func send(_ request: URLRequest, uncached: Bool) async throws -> (Data, Int) {
        do {
            // Requests with the token never touch the URL cache, so nothing read as one account is served to another.
            let (data, response) = try await (session ?? (uncached ? HTTP.uncachedSession : HTTP.session)).data(for: request)
            return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
        } catch {
            diag("soundcloud", "\(request.httpMethod ?? "GET") \(Self.logPath(request)) failed: \(error.localizedDescription)")
            ConnectionErrors.note(error)
            throw ProviderError.network(error.localizedDescription)
        }
    }

    /// The request's path only: queries carry the client_id and track authorizations.
    private static func logPath(_ request: URLRequest) -> String { request.url?.path ?? "?" }

    static func request(_ method: String, _ path: String, query: [String: String], clientID: String, token: String?) throws -> URLRequest {
        let full = path.hasPrefix("https://") ? path : apiBase + path
        guard var components = URLComponents(string: full) else { throw ProviderError.decoding("Bad SoundCloud URL") }
        // Keep the URL's own query byte for byte; only the client_id and the new parameters are (re)written.
        var parts = (components.percentEncodedQuery ?? "").split(separator: "&").map(String.init)
        let replaced = Set(query.keys).union(["client_id"])
        parts.removeAll { part in replaced.contains(String(part.split(separator: "=", maxSplits: 1).first ?? "")) }
        for (name, value) in query.sorted(by: { $0.key < $1.key }) { parts.append("\(encode(name))=\(encode(value))") }
        parts.append("client_id=\(encode(clientID))")
        components.percentEncodedQuery = parts.joined(separator: "&")
        guard let url = components.url else { throw ProviderError.decoding("Bad SoundCloud URL") }
        var request = URLRequest(url: url)
        request.httpMethod = method
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.setValue(userAgent, forHTTPHeaderField: "User-Agent")
        if let token { request.setValue("OAuth \(token)", forHTTPHeaderField: "Authorization") }
        return request
    }

    private static let unreserved = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")

    private static func encode(_ value: String) -> String {
        value.addingPercentEncoding(withAllowedCharacters: unreserved) ?? value
    }

    // MARK: client_id

    private func currentClientID() async throws -> String {
        if let clientID { return clientID }
        return try await scrapeClientID()
    }

    /// After a 401/403 with `rejected`: true when there is now another client_id to try. Reads soundcloud.com at
    /// most once a minute, so a request SoundCloud refuses for another reason doesn't fetch the page each time.
    private func refreshClientID(rejected: String) async -> Bool {
        if let clientID, clientID != rejected { return true }
        if let lastScrape, Date().timeIntervalSince(lastScrape) < 60 { return false }
        guard let fresh = try? await scrapeClientID() else { return false }
        return fresh != rejected
    }

    /// One read at a time; callers arriving meanwhile wait for it.
    private func scrapeClientID() async throws -> String {
        if let scrape { return try await scrape.value }
        let session = self.session ?? HTTP.uncachedSession
        let task = Task { try await Self.findClientID(session: session) }
        scrape = task
        defer { scrape = nil }
        do {
            let id = try await task.value
            lastScrape = Date()
            clientID = id
            defaults.set(id, forKey: Self.clientIDKey)
            return id
        } catch {
            lastScrape = Date()
            diag("soundcloud", "couldn't read a client_id from soundcloud.com: \(error.localizedDescription)")
            throw error
        }
    }

    /// soundcloud.com lists its app bundles as `<script src="https://a-v2.sndcdn.com/assets/….js">`; one of the last
    /// sets `client_id:"…"`.
    nonisolated static func findClientID(session: URLSession = HTTP.uncachedSession) async throws -> String {
        let home = try await text(at: URL(string: "https://soundcloud.com/")!, session: session)
        let scripts = matches(#"<script[^>]+src="(https://a-v2\.sndcdn\.com/assets/[^"]+\.js)""#, in: home)
        guard !scripts.isEmpty else { throw ProviderError.decoding("soundcloud.com lists no app scripts") }
        for script in scripts.reversed() {
            guard let url = URL(string: script), let js = try? await text(at: url, session: session) else { continue }
            if let id = matches(#"client_id\s*[:=]\s*"?([0-9A-Za-z]{20,40})"#, in: js).first {
                diag("soundcloud", "read a new client_id from \(url.lastPathComponent)")
                return id
            }
        }
        throw ProviderError.decoding("no client_id in soundcloud.com's scripts")
    }

    private nonisolated static func text(at url: URL, session: URLSession) async throws -> String {
        var request = URLRequest(url: url)
        request.setValue(userAgent, forHTTPHeaderField: "User-Agent")
        let data = try await HTTP.data(for: request, session: session)
        return String(decoding: data, as: UTF8.self)
    }

    /// The first capture group of each match.
    nonisolated static func matches(_ pattern: String, in text: String) -> [String] {
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return [] }
        let ns = text as NSString
        return regex.matches(in: text, range: NSRange(location: 0, length: ns.length)).compactMap { match in
            match.numberOfRanges > 1 && match.range(at: 1).location != NSNotFound ? ns.substring(with: match.range(at: 1)) : nil
        }
    }
}

// MARK: - Endpoints

extension SoundCloudClient {
    func me() async throws -> SCUser {
        try await get(SCUser.self, "/me", auth: .required)
    }

    func searchTracks(_ q: String, limit: Int) async throws -> SCCollection<SCTrack> {
        try await get(SCCollection<SCTrack>.self, "/search/tracks", query: ["q": q, "limit": "\(limit)"])
    }

    func searchUsers(_ q: String, limit: Int) async throws -> SCCollection<SCUser> {
        try await get(SCCollection<SCUser>.self, "/search/users", query: ["q": q, "limit": "\(limit)"])
    }

    func searchPlaylists(_ q: String, albums: Bool, limit: Int) async throws -> SCCollection<SCPlaylist> {
        try await get(SCCollection<SCPlaylist>.self, albums ? "/search/albums" : "/search/playlists_without_albums",
                      query: ["q": q, "limit": "\(limit)"])
    }

    func suggestions(_ q: String) async throws -> [String] {
        let page = try await get(SCCollection<SCQuery>.self, "/search/queries", query: ["q": q, "limit": "8"])
        return page.items.compactMap { $0.output ?? $0.query }
    }

    func track(id: String) async throws -> SCTrack {
        try await get(SCTrack.self, "/tracks/\(id)")
    }

    /// A soundcloud.com page (song, set or profile) as what it shows.
    func resolve(_ link: URL) async throws -> MediaItem {
        let data = try await data("GET", "/resolve", query: ["url": link.absoluteString])
        struct Kind: Decodable { var kind: String? }
        let decoder = JSONDecoder()
        switch try decoder.decode(Kind.self, from: data).kind {
        case "track":
            guard let track = SCMap.track(try decoder.decode(SCTrack.self, from: data)) else { throw ProviderError.notFound }
            return .track(track)
        case "playlist":
            return SCMap.item(try decoder.decode(SCPlaylist.self, from: data))
        case "user":
            return .artist(SCMap.artist(try decoder.decode(SCUser.self, from: data)))
        default:
            throw ProviderError.notFound
        }
    }

    /// Full tracks for `ids`, in the order asked, 50 a request. Ids SoundCloud doesn't return (removed, blocked
    /// here) are left out.
    func tracks(ids: [String]) async throws -> [SCTrack] {
        var byID: [String: SCTrack] = [:]
        for start in stride(from: 0, to: ids.count, by: 50) {
            let batch = ids[start..<min(start + 50, ids.count)]
            let found = try await get(Lossy<SCTrack>.self, "/tracks", query: ["ids": batch.joined(separator: ",")])
            for track in found.items { byID[track.id.value] = track }
        }
        return ids.compactMap { byID[$0] }
    }

    /// A playlist or album by numeric id, or one of SoundCloud's own (`soundcloud:system-playlists:…`).
    func playlist(id: String) async throws -> SCPlaylist {
        if id.hasPrefix("soundcloud:") {
            let escaped = id.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed.subtracting(CharacterSet(charactersIn: "/"))) ?? id
            return try await get(SCPlaylist.self, "/system-playlists/\(escaped)")
        }
        return try await get(SCPlaylist.self, "/playlists/\(id)")
    }

    func user(id: String) async throws -> SCUser {
        try await get(SCUser.self, "/users/\(id)")
    }

    func userTracks(_ path: String, limit: Int) async throws -> SCCollection<SCTrack> {
        try await get(SCCollection<SCTrack>.self, path, query: ["limit": "\(limit)"])
    }

    func userPlaylists(_ path: String, limit: Int) async throws -> SCCollection<SCPlaylist> {
        try await get(SCCollection<SCPlaylist>.self, path, query: ["limit": "\(limit)"])
    }

    func users(_ path: String, limit: Int, auth: Auth = .optional) async throws -> SCCollection<SCUser> {
        try await get(SCCollection<SCUser>.self, path, query: ["limit": "\(limit)"], auth: auth)
    }

    /// `/users/{id}/track_likes`, `/playlist_likes`, or a `next_href` of one of them.
    func likes(_ path: String, limit: Int, auth: Auth = .optional) async throws -> SCCollection<SCLike> {
        try await get(SCCollection<SCLike>.self, path, query: path.hasPrefix("https://") ? [:] : ["limit": "\(limit)"], auth: auth)
    }

    func related(trackID: String, limit: Int) async throws -> [SCTrack] {
        try await get(SCCollection<SCTrack>.self, "/tracks/\(trackID)/related", query: ["limit": "\(limit)"]).items
    }

    /// `/charts?kind=trending`: what's rising on SoundCloud, for a genre ("soundcloud:genres:all-music").
    func trending(genre: String = "soundcloud:genres:all-music", limit: Int) async throws -> [SCTrack] {
        try await get(SCCollection<SCChartEntry>.self, "/charts", query: ["kind": "trending", "genre": genre, "limit": "\(limit)"])
            .items.map(\.track)
    }

    /// SoundCloud's own home rows ("Curated by SoundCloud", "Trending by genre"), each a list of playlists.
    func selections() async throws -> [SCSelection] {
        try await get(SCCollection<SCSelection>.self, "/mixed-selections", query: ["limit": "10"]).items
    }

    /// The signed-in listener's liked track ids (for the heart), as many as SoundCloud gives in one request.
    func likedTrackIDs() async throws -> Set<String> {
        let body = try await data("GET", "/me/track_likes/ids", query: ["limit": "5000"], auth: .required)
        let root = try JSON.parse(body)
        let list = (root as? [String: Any])?["collection"] as? [Any] ?? root as? [Any] ?? []
        return Set(list.compactMap { item -> String? in
            if let n = item as? Int { return String(n) }
            if let s = item as? String { return s }
            if let dict = item as? [String: Any], let n = dict["id"] as? Int { return String(n) }
            return nil
        })
    }

    /// The ids of the accounts the signed-in listener follows (for the artist page's Follow button).
    func followedUserIDs() async throws -> Set<String> {
        let body = try await data("GET", "/me/followings/ids", query: ["limit": "5000"], auth: .required)
        let root = try JSON.parse(body)
        let list = (root as? [String: Any])?["collection"] as? [Any] ?? root as? [Any] ?? []
        return Set(list.compactMap { item -> String? in
            if let n = item as? Int { return String(n) }
            if let s = item as? String { return s }
            return nil
        })
    }

    /// PUT / DELETE / POST that needs the sign-in (likes, follows).
    func write(_ method: String, _ path: String) async throws {
        _ = try await data(method, path, auth: .required)
    }

    /// A new playlist of the signed-in account (private), holding `trackIDs` in order. Returns its id.
    /// The same request soundcloud.com's "Create playlist" sends.
    func createPlaylist(title: String, description: String?, trackIDs: [String]) async throws -> SCPlaylist {
        var playlist: [String: Any] = ["title": title, "sharing": "private", "_resource_type": "playlist",
                                       "tracks": trackIDs.compactMap { Int($0) }]
        if let description, !description.isEmpty { playlist["description"] = description }
        let body = try JSONSerialization.data(withJSONObject: ["playlist": playlist])
        let answer = try await data("POST", "/playlists", auth: .required, body: body)
        do { return try decoder.decode(SCPlaylist.self, from: answer) } catch {
            throw ProviderError.decoding(String(localized: "SoundCloud sent something unexpected.", bundle: .app))
        }
    }

    /// The ids of a playlist's tracks, in order, read fresh (no cache).
    func playlistTrackIDs(_ id: String) async throws -> [String] {
        let answer = try await data("GET", "/playlists/\(id)", auth: .required)
        struct IDs: Decodable { struct Item: Decodable { let id: SCID }; let tracks: [Item]? }
        return ((try? decoder.decode(IDs.self, from: answer))?.tracks ?? []).map(\.id.value)
    }

    /// Replaces a playlist's tracks with `trackIDs`, in order (SoundCloud edits a playlist as a whole).
    func setPlaylistTracks(_ id: String, trackIDs: [String]) async throws {
        let body = try JSONSerialization.data(withJSONObject: ["playlist": ["tracks": trackIDs.compactMap { Int($0) }]])
        _ = try await data("PUT", "/playlists/\(id)", auth: .required, body: body)
    }

    /// The playable URL behind one of a track's transcodings.
    func streamURL(_ transcoding: SCTranscoding, trackAuthorization: String?) async throws -> URL {
        var query: [String: String] = [:]
        if let trackAuthorization { query["track_authorization"] = trackAuthorization }
        let answer = try await get(SCStreamURL.self, transcoding.url, query: query)
        guard let url = URL(string: answer.url) else { throw ProviderError.decoding(String(localized: "SoundCloud didn't send this song's audio.", bundle: .app)) }
        return url
    }
}
