import Foundation
import OpenMusicCore

/// The parts of a `/player` response the resolver needs.
struct PlayerInfo: Sendable {
    struct Format: Sendable, Hashable {
        var itag: Int
        var mimeType: String
        var bitrate: Int
        var url: URL?
        var isCiphered: Bool
        var contentLength: Int?
        var loudnessDb: Double?
        var audioTrackDefault: Bool
        /// DASH byte ranges: the header (`ftyp`+`moov`) and the segment index (`sidx`).
        var initRange: ClosedRange<Int>? = nil
        var indexRange: ClosedRange<Int>? = nil

        var isAudio: Bool { mimeType.hasPrefix("audio/") }
        /// AVPlayer plays AAC in MP4. It can't play WebM/Opus.
        var isAVPlayerCompatible: Bool { mimeType.hasPrefix("audio/mp4") }
    }

    var status: String
    var reason: String?
    var formats: [Format]
    var hlsManifestURL: URL?
    var expiresIn: TimeInterval?
    var loudnessDb: Double?
    var title: String?
    /// `videoDetails.author`: the uploading channel.
    var author: String?
    /// `videoDetails.lengthSeconds`: the length of what this video plays, which can differ from the
    /// catalog's for the song (an album track mapped to its official video).
    var lengthSeconds: TimeInterval?
    /// `videoDetails.shortDescription`: what the uploader wrote, where long sets list their songs (`Tracklist`).
    var description: String?
    /// The scrub-preview thumbnails' sprite sheets (`storyboards.playerStoryboardSpecRenderer.spec`).
    var storyboardSpec: String?

    init(_ root: JSONObject) {
        status = root.s("playabilityStatus", "status") ?? "ERROR"
        reason = root.s("playabilityStatus", "reason") ?? root.text("playabilityStatus", "errorScreen", "playerErrorMessageRenderer", "reason")
        let streaming = root.o("streamingData") ?? [:]
        let raw = (streaming["adaptiveFormats"] as? [Any] ?? []) + (streaming["formats"] as? [Any] ?? [])
        formats = raw.compactMap { item in
            guard let f = item as? JSONObject, let itag = f["itag"] as? Int, let mime = f["mimeType"] as? String else { return nil }
            return Format(
                itag: itag,
                mimeType: mime,
                bitrate: f["averageBitrate"] as? Int ?? f["bitrate"] as? Int ?? 0,
                url: (f["url"] as? String).flatMap(URL.init(string:)),
                isCiphered: f["signatureCipher"] != nil || f["cipher"] != nil,
                contentLength: (f["contentLength"] as? String).flatMap(Int.init),
                loudnessDb: f["loudnessDb"] as? Double,
                audioTrackDefault: f.b("audioTrack", "audioIsDefault") ?? true,
                initRange: Self.range(f["initRange"]),
                indexRange: Self.range(f["indexRange"])
            )
        }
        hlsManifestURL = (streaming["hlsManifestUrl"] as? String).flatMap(URL.init(string:))
        expiresIn = (streaming["expiresInSeconds"] as? String).flatMap(Double.init)
        loudnessDb = root.any(["playerConfig", "audioConfig", "loudnessDb"]) as? Double
        title = root.s("videoDetails", "title")
        author = root.s("videoDetails", "author")
        description = root.s("videoDetails", "shortDescription")
        storyboardSpec = root.s("storyboards", "playerStoryboardSpecRenderer", "spec")
        lengthSeconds = root.s("videoDetails", "lengthSeconds").flatMap(TimeInterval.init).flatMap { $0 > 0 ? $0 : nil }
    }

    private static func range(_ value: Any?) -> ClosedRange<Int>? {
        guard let o = value as? JSONObject, let a = (o["start"] as? String).flatMap(Int.init),
              let b = (o["end"] as? String).flatMap(Int.init), a <= b else { return nil }
        return a...b
    }

    /// Best directly playable audio format: AAC, unciphered, default audio track, highest bitrate.
    var bestDirectAudio: Format? {
        formats
            .filter { $0.isAudio && $0.isAVPlayerCompatible && $0.url != nil && !$0.isCiphered && $0.audioTrackDefault }
            .max { $0.bitrate < $1.bitrate }
    }
}

extension YouTubeRefusal {
    /// From one client's `playabilityStatus`.
    init?(status: String, reason: String?) {
        if let kind = Self(message: (reason ?? "") + " " + status) {
            self = kind
        } else if status == "ERROR" || status == "UNPLAYABLE" {
            self = .unavailable
        } else {
            return nil
        }
    }
}

/// Resolves a YouTube Music track to an AVPlayer-playable audio stream.
///
/// Strategy (late 2026): ask InnerTube clients that still return playable googlevideo URLs without a
/// PO token or player-JS deciphering, in order, and verify what they return before handing it out.
///   1. VISIONOS (yt-dlp's only "JS-less" default client): HLS manifest + direct itag 140 URLs.
///   2. ANDROID_VR 1.60.19: direct itag 140 URLs (no HLS for VOD), also reports `loudnessDb`.
///   3. IOS: HLS manifest only (its direct formats need a PO token).
/// From each response we prefer the HLS audio-only rendition (itag 234, AAC ~128 kbps, the same audio as
/// itag 140) so AVPlayer skips video and gets exact durations; the direct URL is the fallback.
/// "Confirm you're not a bot" from any client stops the round at once (the network is refused, not the client); it gets
/// one retry with a fresh visitor id, at most once per bot-check pause (`YouTubeBotCheck.mayRefreshVisitor`). Background
/// lookups (`YouTubeBotCheck.background`) never take the pause's one try.
public actor YouTubeStreamResolver: StreamResolver, DownloadPlanning {
    public struct Resolution: Sendable {
        public var stream: PlayableStream
        public var client: String
        public var itag: Int?
    }

    let client: InnerTubeClient
    private var cache: [String: Resolution] = [:]
    private let memory: YouTubeMemory?
    /// Links from before this launch ("s|id" streams, "f|id" files): the network may be another one now, which they don't
    /// hold on, so the first use tries them once (a range request to the file server, not to YouTube's player).
    private var restored: Set<String> = []
    private static let cacheLimit = 150
    private var inFlight: [String: Task<Resolution, any Error>] = [:]
    private var directCache: [String: PlayableStream] = [:]
    private var directMisses: [String: Date] = [:]
    private var directInFlight: [String: Task<(stream: PlayableStream?, botCheck: Bool), Never>] = [:]
    /// When the direct lookup last met YouTube's bot check. It doesn't start the pause itself: the plain lookup that
    /// follows it does, after its own fresh-visitor try. Until then (or for `YouTubeBotCheck.probeInterval`) it asks
    /// nothing more.
    private var directBotCheck: Date?
    /// Songs YouTube refused for good (age gate, removed, no audio): not asked again for `refusedFor`.
    private var refused: [String: (at: Date, message: String)] = [:]
    static let refusedFor: TimeInterval = 30 * 60
    /// The client that worked last; tried first next time.
    private var preferred: String?
    /// The text under somebody's upload, by video (`checkText`).
    private var texts: [String: String] = [:]

    static let order: [(String, InnerTubeProfile)] = [
        ("VISIONOS", .visionOS),
        ("ANDROID_VR", .androidVR),
        ("IOS", .iOS),
    ]

    /// Replaces the InnerTube lookup. Tests only.
    private let fetchOverride: (@Sendable (String) async throws -> Resolution)?
    /// Uncached lookups performed. Tests and the probe.
    private(set) var fetchCount = 0

    init(client: InnerTubeClient, memory: YouTubeMemory? = nil, fetchOverride: (@Sendable (String) async throws -> Resolution)? = nil) {
        self.client = client
        self.memory = memory
        self.fetchOverride = fetchOverride
        if let saved = memory?.saved {
            cache = saved.streams.mapValues(\.resolution)
            directCache = saved.files.mapValues(\.resolution.stream)
            restored = Set(saved.streams.keys.map { "s|" + $0 }).union(saved.files.keys.map { "f|" + $0 })
        }
    }

    /// Whether a link of the last launch still serves the song here. Dropped when it's refused; without an answer it
    /// stays for another time, but isn't used now.
    private func stillServes(_ stream: PlayableStream, _ key: String) async -> Bool {
        var request = URLRequest(url: stream.url, timeoutInterval: 8)
        for (k, v) in stream.httpHeaders { request.setValue(v, forHTTPHeaderField: k) }
        request.setValue("bytes=0-1", forHTTPHeaderField: "Range")
        guard let (_, response) = try? await client.session.data(for: request), let http = response as? HTTPURLResponse else { return false }
        restored.remove(key)
        if http.statusCode == 206 || http.statusCode == 200 { return true }
        let id = String(key.dropFirst(2))
        if key.hasPrefix("s|") { cache[id] = nil } else { directCache[id] = nil }
        memory?.set(nil, for: id, asFile: key.hasPrefix("f|"))
        return false
    }

    /// The song's stream out of an answer YouTube's player gave within the last hour, without asking it again.
    private func fromRecent(_ videoId: String, directOnly: Bool = false) async -> Resolution? {
        for (name, profile) in Self.order where !(directOnly && name == "IOS") {
            guard let known = await client.recentPlayer(videoId: videoId, profile: profile),
                  let resolution = try? await usable(known.info, client: name, profile: profile, directOnly: directOnly, answered: known.at) else { continue }
            return resolution
        }
        return nil
    }

    public func resolveStream(for track: Track) async throws -> PlayableStream {
        try await resolveStream(for: track, forceRefresh: false)
    }

    public func resolveStream(for track: Track, forceRefresh: Bool) async throws -> PlayableStream {
        let stream = try await resolve(videoId: track.providerID, forceRefresh: forceRefresh).stream
        try await checkText(of: track)
        return stream
    }

    public func downloadPlan(for track: Track) async throws -> DownloadPlan {
        let plan = try await downloadPlan(videoId: track.providerID)
        try await checkText(of: track)
        return plan
    }

    /// Somebody's upload that stands in for a song may only say in the text under it that it is another recording ("8D
    /// Audio"). The player's answer holds that text, so nothing more is asked for. The song has no copy there then, unless the
    /// listener chose this one, or it is the match of one of their files.
    private func checkText(of track: Track) async throws {
        let videoId = track.providerID
        guard StandInRules.isUserUpload(track) else { return }
        for (_, profile) in Self.order {
            guard let text = await client.recentPlayer(videoId: videoId, profile: profile)?.info.description else { continue }
            // Its stream is kept longer than the answer.
            if texts.count >= 200 { texts.removeAll() }
            texts[videoId] = String(text.prefix(1000))
            break
        }
        guard let song = track.extra["substituteFor"], !OwnShare.isOwnOrFor(track), StandInChoices.choice(for: song)?.providerID != videoId,
              let text = texts[videoId], StandInRules.isAnother(track, description: text) else { return }
        diag("youtube", "\(videoId) is another recording, as the text under it says")
        // Nor from the stream kept for the next launch, when the text isn't known.
        invalidate(videoId: videoId)
        throw ProviderError.unplayable(String(localized: "No YouTube Music copy of this song was found.", bundle: .app))
    }

    /// The song's direct audio file (itag 140) instead of the HLS rendition, for Reduce Vocals: audio taps don't see
    /// HLS. Not cached, so the next normal play still gets HLS.
    /// Cached like `resolve` (Flow, the equalizer and Reduce Vocals ask for every song), and a song without one isn't
    /// asked again for half an hour. While YouTube's bot-check pause runs it asks nothing (the plain lookup may probe).
    public func processableStream(for track: Track) async throws -> PlayableStream? {
        try await processableStream(for: track, forceRefresh: false)
    }

    /// `forceRefresh`: a recovery after the file URL failed (googlevideo can revoke one well before `expiresAt`, an
    /// IP-bound one dies with a network change): the cached one is dropped and the service asked again.
    public func processableStream(for track: Track, forceRefresh: Bool) async throws -> PlayableStream? {
        guard let stream = await directStream(for: track, forceRefresh: forceRefresh) else { return nil }
        try await checkText(of: track)
        return stream
    }

    private func directStream(for track: Track, forceRefresh: Bool) async -> PlayableStream? {
        let videoId = track.providerID
        if forceRefresh {
            directCache.removeValue(forKey: videoId)
            directMisses.removeValue(forKey: videoId)
            restored.remove("f|" + videoId)
            await client.forgetPlayer(videoId: videoId)
        }
        if let hit = directCache[videoId], let expiry = hit.expiresAt, expiry.timeIntervalSinceNow > 600 {
            if !restored.contains("f|" + videoId) { return hit }
            if await stillServes(hit, "f|" + videoId) { return hit }
        }
        if let miss = directMisses[videoId], Date().timeIntervalSince(miss) < 30 * 60 { return nil }
        if YouTubeBotCheck.isPaused { return nil }
        if let directBotCheck, Date().timeIntervalSince(directBotCheck) < YouTubeBotCheck.probeInterval { return nil }
        if let task = directInFlight[videoId] { return await task.value.stream }
        let task = Task<(stream: PlayableStream?, botCheck: Bool), Never> {
            if let known = await self.fromRecent(videoId, directOnly: true) {
                self.memory?.set(known, for: videoId, asFile: true)
                return (known.stream, false)
            }
            for (name, profile) in Self.order where name != "IOS" {
                guard let info = try? await self.client.player(videoId: videoId, profile: profile) else { continue }
                guard info.status == "OK" else {
                    // The bot check for one client is the bot check for all: stop asking. The pause isn't started here:
                    // the plain lookup that follows (`AVPlaybackEngine.resolve`, `flowStream`) tries a fresh visitor id
                    // first, which usually clears it, and starts the pause when that doesn't.
                    if YouTubeRefusal(status: info.status, reason: info.reason) == .botCheck { return (nil, true) }
                    continue
                }
                guard let resolution = try? await self.usable(info, client: name, profile: profile, directOnly: true) else { continue }
                self.memory?.set(resolution, for: videoId, asFile: true)
                diag("youtube", "direct audio for the vocal filter from \(name), itag \(resolution.itag.map(String.init) ?? "?")")
                return (resolution.stream, false)
            }
            return (nil, false)
        }
        directInFlight[videoId] = task
        defer { directInFlight[videoId] = nil }
        let (stream, botCheck) = await task.value
        // The bot check isn't the song's fault: asked again once it's over.
        if botCheck {
            directBotCheck = Date()
            return nil
        }
        if let stream {
            YouTubeBotCheck.noteAnswered()
            directCache[videoId] = stream
            directMisses[videoId] = nil
            if directCache.count > Self.cacheLimit, let oldest = directCache.min(by: { ($0.value.expiresAt ?? .distantPast) < ($1.value.expiresAt ?? .distantPast) })?.key {
                directCache.removeValue(forKey: oldest)
            }
        } else {
            directMisses[videoId] = Date()
        }
        return stream
    }

    /// Resolve (or reuse a cached, unexpired resolution) and report which client produced it.
    /// `forceRefresh` drops the cached entry first: googlevideo can revoke a URL well before `expiresAt`.
    public func resolve(videoId: String, forceRefresh: Bool = false) async throws -> Resolution {
        let userInitiated = !YouTubeBotCheck.background
        if forceRefresh {
            cache.removeValue(forKey: videoId)
            restored.remove("s|" + videoId)
            await client.forgetPlayer(videoId: videoId)
        } else if let hit = cache[videoId], let expiry = hit.stream.expiresAt, expiry.timeIntervalSinceNow > 600 {
            if !restored.contains("s|" + videoId) { return hit }
            if await stillServes(hit.stream, "s|" + videoId) { return hit }
        }
        // An in-flight lookup is a new request to InnerTube, not the cached URL, so joining it is fine.
        if !forceRefresh, let known = refused[videoId], Date().timeIntervalSince(known.at) < Self.refusedFor {
            throw ProviderError.unplayable(known.message)
        }
        // Background work waits out the bot-check pause without asking, and without a lookup a played song could join.
        if !userInitiated, fetchOverride == nil, YouTubeBotCheck.isPaused {
            throw ProviderError.unplayable(Self.skippedForBotCheck)
        }
        if let task = inFlight[videoId] { return try await task.value }
        let task = Task { try await self.resolveUncached(videoId: videoId, userInitiated: userInitiated) }
        inFlight[videoId] = task
        defer { inFlight[videoId] = nil }
        let result: Resolution
        do {
            result = try await task.value
        } catch let ProviderError.unplayable(why) where fetchOverride == nil
                    && YouTubeRefusal(message: why).map({ $0 == .ageRestricted || $0 == .unavailable }) == true {
            // An answer about the song itself, not the network: asking again soon gets the same one.
            refused[videoId] = (Date(), why)
            if refused.count > 200, let oldest = refused.min(by: { $0.value.at < $1.value.at })?.key { refused.removeValue(forKey: oldest) }
            throw ProviderError.unplayable(why)
        }
        cache[videoId] = result
        memory?.set(result, for: videoId, asFile: false)
        // YouTube answers again (a fresh visitor id cleared the bot check): the direct lookup may ask too.
        directBotCheck = nil
        if cache.count > Self.cacheLimit, let oldest = cache.min(by: { ($0.value.stream.expiresAt ?? .distantPast) < ($1.value.stream.expiresAt ?? .distantPast) })?.key {
            cache.removeValue(forKey: oldest)
        }
        return result
    }

    /// Warm the cache for the next track so gapless/next-track starts don't wait on InnerTube. Background work:
    /// nothing is asked while YouTube's bot-check pause runs.
    public func prefetch(videoId: String) {
        guard !YouTubeBotCheck.isPaused else { return }
        Task { _ = try? await YouTubeBotCheck.$background.withValue(true) { try await self.resolve(videoId: videoId) } }
    }

    /// The song is asked for again, also when YouTube refused it a while ago.
    public func forgetRefusal(videoId: String) {
        refused[videoId] = nil
        directMisses[videoId] = nil
    }

    public func invalidate(videoId: String) {
        cache.removeValue(forKey: videoId)
        directCache.removeValue(forKey: videoId)
        memory?.set(nil, for: videoId, asFile: false)
        memory?.set(nil, for: videoId, asFile: true)
        Task { await client.forgetPlayer(videoId: videoId) }
    }

    private func resolveUncached(videoId: String, userInitiated: Bool = true) async throws -> Resolution {
        fetchCount += 1
        if let fetchOverride { return try await fetchOverride(videoId) }
        if let known = await fromRecent(videoId) { return known }
        // YouTube refused this network a few minutes ago and stand-ins can play, or it refused it and this isn't the
        // one try per few minutes (or it is, but this is background work, which never takes it): don't ask it again yet.
        if YouTubeBotCheck.skipsPlayer || !YouTubeBotCheck.mayAskPlayer(userInitiated: userInitiated) {
            throw ProviderError.unplayable(Self.skippedForBotCheck)
        }
        let probing = YouTubeBotCheck.isPaused
        do {
            let resolution = try await resolveOnce(videoId: videoId)
            YouTubeBotCheck.noteAnswered()
            return resolution
        } catch let ProviderError.unplayable(why) where why.contains("not a bot") {
            // The one try while paused, or a fresh visitor id was tried in the last half hour: still refused. No fresh
            // visitor id now, that's another round of requests.
            if probing || !YouTubeBotCheck.mayRefreshVisitor() {
                YouTubeBotCheck.note(why)
                YouTubeBotCheck.notePlayerRefusal()
                throw ProviderError.unplayable(why)
            }
            // The visitor id got flagged; a fresh one usually clears it (tried once per pause).
            await client.refreshVisitor()
            do {
                let resolution = try await resolveOnce(videoId: videoId)
                YouTubeBotCheck.noteAnswered()
                // Cleared this time; whatever no song needs stays quiet for a while all the same.
                YouTubeBotCheck.noteWarning()
                return resolution
            } catch {
                // Still refused with a fresh visitor id: this network is flagged for a while.
                if YouTubeBotCheck.note(error.localizedDescription) {
                    YouTubeBotCheck.notePlayerRefusal()
                    diag("youtube", "bot check for \(videoId): songs go to their stand-ins for \(Int(YouTubeBotCheck.playerSkip / 60)) min if allowed")
                }
                throw error
            }
        }
    }

    /// The failure while YouTube is left alone (`YouTubeBotCheck.skipsPlayer`): reads as the bot check it follows.
    static let skippedForBotCheck = "YouTube: Sign in to confirm you\u{2019}re not a bot (not asked again for a few minutes)"

    private func resolveOnce(videoId: String) async throws -> Resolution {
        var clients = Self.order
        if let only = LaunchEnvironment.current["OPENMUSIC_YTM_CLIENT"] { // testing: force one client
            clients = clients.filter { $0.0 == only }
        }
        if let preferred, let i = clients.firstIndex(where: { $0.0 == preferred }), i > 0 {
            clients.insert(clients.remove(at: i), at: 0)
        }
        var failures: [String] = []
        var refusals: Set<YouTubeRefusal> = []
        var unanswered: (any Error)?, isAnswered = false
        for (name, profile) in clients {
            do {
                let info = try await client.player(videoId: videoId, profile: profile)
                isAnswered = true
                guard info.status == "OK" else {
                    // LOGIN_REQUIRED ("confirm you're not a bot"), age gates and "made for kids" differ per client.
                    failures.append("\(name): \(info.reason ?? info.status)")
                    if let refusal = YouTubeRefusal(status: info.status, reason: info.reason) { refusals.insert(refusal) }
                    // The bot check for one client is the bot check for all (the network is refused): stop asking.
                    if refusals.contains(.botCheck) { break }
                    continue
                }
                if let resolution = try await usable(info, client: name, profile: profile) {
                    preferred = name
                    return resolution
                }
                failures.append("\(name): no playable audio")
            } catch {
                failures.append("\(name): \(error.localizedDescription)")
                unanswered = unanswered ?? error
            }
        }
        // No client got an answer: that says nothing about the song (`LoadFailures.isFinal`).
        if !isAnswered, let unanswered { throw unanswered }
        throw ProviderError.unplayable(Self.failureMessage(failures, refusals: refusals, videoId: videoId))
    }

    /// The clients' answers, joined. An age gate or a removed song (and no bot check) leads with a plain sentence for
    /// the listener; the clients' own words follow in parentheses, so the log keeps them and `YouTubeRefusal(message:)`
    /// still reads them. Playback never uses the signed-in account: no client that takes cookies plays without
    /// YouTube's player JavaScript (see docs/youtube-playback.md).
    static func failureMessage(_ failures: [String], refusals: Set<YouTubeRefusal>, videoId: String? = nil) -> String {
        let raw = failures.joined(separator: "; ")
        guard !refusals.contains(.botCheck) else { return raw }
        if refusals.contains(.ageRestricted) {
            if let videoId { diag("youtube", "\(videoId) is age-restricted (\(raw)); playback doesn't use the account") }
            return String(localized: "Age-restricted on YouTube; Songless can't play those.", bundle: .app) + " (\(raw))"
        }
        if refusals.contains(.unavailable) {
            return String(localized: "Not available on YouTube.", bundle: .app) + " (\(raw))"
        }
        return raw
    }

    private func usable(_ info: PlayerInfo, client name: String, profile: InnerTubeProfile, directOnly: Bool = false, answered: Date = Date()) async throws -> Resolution? {
        let expires = answered.addingTimeInterval(info.expiresIn ?? 6 * 3600)
        let headers = ["User-Agent": profile.userAgent]
        let mode = directOnly ? "direct" : LaunchEnvironment.current["OPENMUSIC_YTM_STREAM"] // "hls" | "direct" (testing)
        // The same audio as a file with a segment index: Skip Silence fetches its first and last seconds from it.
        let silence: SilenceSource? = info.bestDirectAudio.flatMap { f in
            guard let url = f.url, let initRange = f.initRange, let indexRange = f.indexRange else { return nil }
            return .indexed(url: url, headers: headers, initRange: initRange, indexRange: indexRange)
        }

        // 1. HLS audio-only rendition. Preferred: AVPlayer gets exact durations and precise seeking from it.
        //    (YouTube's fragmented itag-140 MP4s carry the full duration in both `mvhd` and the fragments,
        //    and AVFoundation adds them up, reporting twice the real length.)
        if mode != "direct", let manifest = info.hlsManifestURL, let audio = try? await audioRendition(manifest, headers: headers) {
            let stream = PlayableStream(url: audio.url, httpHeaders: headers, expiresAt: expires,
                                        loudnessDB: audio.loudnessDb ?? info.bestDirectAudio?.loudnessDb ?? info.loudnessDb,
                                        mimeType: "application/vnd.apple.mpegurl", bitrate: audio.bitrate,
                                        duration: info.lengthSeconds, silenceSource: silence)
            return Resolution(stream: stream, client: name + " HLS", itag: audio.itag)
        }
        // 2. Direct progressive URL (not from IOS: its direct formats need a PO token).
        if name != "IOS", mode != "hls", let format = info.bestDirectAudio, let url = format.url, await probe(url, headers: headers) {
            let stream = PlayableStream(url: url, httpHeaders: headers, expiresAt: expires,
                                        loudnessDB: format.loudnessDb ?? info.loudnessDb,
                                        mimeType: format.mimeType, bitrate: format.bitrate,
                                        duration: info.lengthSeconds, silenceSource: silence)
            return Resolution(stream: stream, client: name, itag: format.itag)
        }
        return nil
    }

    // MARK: Downloads

    /// The song's AAC file (itag 140, m4a) for offline listening, from a client that hands out direct URLs, in 4 MB
    /// ranges: googlevideo sends a whole file at about playback speed, ranges at full speed.
    public func downloadPlan(videoId: String) async throws -> DownloadPlan {
        // Downloads wait out YouTube's bot-check pause without asking.
        if YouTubeBotCheck.isPaused { throw ProviderError.unplayable(Self.skippedForBotCheck) }
        var failures: [String] = []
        var refusals: Set<YouTubeRefusal> = []
        // A row of songs asks one after the other, not as fast as it can.
        if await client.recentPlayer(videoId: videoId, profile: .visionOS) == nil {
            let wait = YouTubeRequests.takeDownloadTurn()
            if wait > 0 { try await Task.sleep(for: .seconds(wait)) }
            if YouTubeBotCheck.isPaused { throw ProviderError.unplayable(Self.skippedForBotCheck) }
        }
        for (name, profile) in Self.order where name != "IOS" {
            do {
                let info: PlayerInfo
                if let known = await client.recentPlayer(videoId: videoId, profile: profile) {
                    info = known.info
                } else {
                    info = try await client.player(videoId: videoId, profile: profile)
                }
                guard info.status == "OK" else {
                    failures.append("\(name): \(info.reason ?? info.status)")
                    if let refusal = YouTubeRefusal(status: info.status, reason: info.reason) { refusals.insert(refusal) }
                    // The bot check for one client is the bot check for all: stop asking (the download pauses).
                    if refusals.contains(.botCheck) { break }
                    continue
                }
                let headers = ["User-Agent": profile.userAgent]
                guard let format = info.bestDirectAudio, let url = format.url, let length = format.contentLength, length > 0 else {
                    failures.append("\(name): no downloadable audio")
                    continue
                }
                guard await probe(url, headers: headers) else {
                    failures.append("\(name): refused")
                    continue
                }
                return DownloadPlan(parts: DownloadPlan.ranges(of: url, length: length, headers: headers), fileExtension: "m4a",
                                    loudnessDB: format.loudnessDb ?? info.loudnessDb, duration: info.lengthSeconds,
                                    label: "\(name) itag \(format.itag), \(length / 1024) KB")
            } catch {
                failures.append("\(name): \(error.localizedDescription)")
            }
        }
        throw ProviderError.unplayable(Self.failureMessage(failures, refusals: refusals, videoId: videoId))
    }

    /// A 2-byte range request: googlevideo answers 403 when a URL needs a PO token or is bound elsewhere.
    private func probe(_ url: URL, headers: [String: String]) async -> Bool {
        var request = URLRequest(url: url, timeoutInterval: 8)
        for (k, v) in headers { request.setValue(v, forHTTPHeaderField: k) }
        request.setValue("bytes=0-1", forHTTPHeaderField: "Range")
        guard let (_, response) = try? await client.session.data(for: request),
              let http = response as? HTTPURLResponse else { return false }
        return http.statusCode == 206 || http.statusCode == 200
    }

    struct HLSRendition: Sendable {
        var url: URL
        var itag: Int?
        var bitrate: Int?
        var loudnessDb: Double?
    }

    /// Picks the AAC audio-only media playlist out of a YouTube HLS master playlist and checks it loads.
    private func audioRendition(_ manifest: URL, headers: [String: String]) async throws -> HLSRendition? {
        guard let master = try await fetchText(manifest, headers: headers),
              let rendition = Self.audioRendition(fromMaster: master),
              let media = try await fetchText(rendition.url, headers: headers), media.contains("#EXTINF") else { return nil }
        return rendition
    }

    private func fetchText(_ url: URL, headers: [String: String]) async throws -> String? {
        var request = URLRequest(url: url, timeoutInterval: 10)
        for (k, v) in headers { request.setValue(v, forHTTPHeaderField: k) }
        let (data, response) = try await client.session.data(for: request)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { return nil }
        return String(decoding: data, as: UTF8.self)
    }

    /// itag 234 is AAC ~128 kbps, 233 is AAC ~48 kbps.
    static func audioRendition(fromMaster text: String) -> HLSRendition? {
        var best: HLSRendition?
        for line in text.split(whereSeparator: \.isNewline) where line.hasPrefix("#EXT-X-MEDIA:") && line.contains("TYPE=AUDIO") {
            let attrs = parseAttributes(String(line.dropFirst("#EXT-X-MEDIA:".count)))
            guard let uri = attrs["URI"], let url = URL(string: uri) else { continue }
            let itag = attrs["GROUP-ID"].flatMap(Int.init)
            // YT-EXT-ABSOLUTE-LOUDNESS is LUFS; YouTube's loudnessDb is relative to -14 LUFS.
            let loudness = attrs["YT-EXT-ABSOLUTE-LOUDNESS"].flatMap(Double.init).map { $0 + 14 }
            let rank = itag == 234 ? 2 : itag == 233 ? 1 : 0
            let bestRank = best?.itag == 234 ? 2 : best?.itag == 233 ? 1 : (best == nil ? -1 : 0)
            if rank > bestRank {
                best = HLSRendition(url: url, itag: itag, bitrate: itag == 234 ? 128_000 : itag == 233 ? 48_000 : nil, loudnessDb: loudness)
            }
        }
        return best
    }

    static func parseAttributes(_ text: String) -> [String: String] {
        var out: [String: String] = [:]
        var key = ""
        var value = ""
        var inKey = true
        var quoted = false
        func flush() {
            if !key.isEmpty { out[key] = value }
            key = ""; value = ""; inKey = true
        }
        for ch in text {
            if inKey {
                if ch == "=" { inKey = false } else { key.append(ch) }
            } else if ch == "\"" {
                quoted.toggle()
            } else if ch == ",", !quoted {
                flush()
            } else {
                value.append(ch)
            }
        }
        flush()
        return out
    }
}
