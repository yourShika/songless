import Foundation
import Observation
import OpenMusicCore
#if DISCORD_SDK
import CDiscord
#endif

/// Settings › Discord: shows what Songless plays on the listener's Discord profile ("Listening to Songless", the
/// song, its artist, cover and time left), through Discord's Social SDK with the listener's own Discord account.
///
/// The SDK is not in this repository (its license allows shipping it inside the app only): builds find it through
/// `scripts/server-ios.py` and compile this with `DISCORD_SDK`; without it the page says Discord isn't in this build.
///
/// Sign-in: OAuth2 with PKCE through the Discord app on the iPhone (the SDK's `Authorize`), as a public client, so no
/// secret is in the app. The access and refresh tokens stay in the Keychain. The connection runs while Songless runs;
/// iOS keeps Songless running only while it plays, which is when there's something to show.
@MainActor
@Observable
final class DiscordPresence {
    enum Phase: Equatable {
        case off, signingIn, connecting, ready
        case failed(String)
    }

    /// The Songless application in the Discord Developer Portal.
    nonisolated static let applicationID: UInt64 = 1580950426822647970
    static let isAvailable: Bool = {
        #if DISCORD_SDK
        return true
        #else
        return false
        #endif
    }()

    private(set) var phase: Phase = .off
    var isLinked: Bool { tokens != nil }

    /// Settings › Discord › Lyrics in the Status: the line sung now stands under the title (as Overtone shows it) when the
    /// song has synced lyrics, and the artist moves to the cover. On unless the listener turned it off.
    var showsLyrics = UserDefaults.standard.object(forKey: DiscordPresence.lyricsKey) as? Bool ?? true {
        didSet {
            UserDefaults.standard.set(showsLyrics, forKey: Self.lyricsKey)
            scheduleUpdate()
        }
    }
    private static let lyricsKey = "discord.lyrics"

    nonisolated struct Tokens: Codable, Sendable {
        var access: String
        var refresh: String
        var expires: Date
    }
    /// iPhone only: the Keychain is read directly there (the Mac app's Keychain service has its own list).
    private static let tokensKey = "discord.token"
    @ObservationIgnored private var tokens: Tokens?
    @ObservationIgnored private weak var model: AppModel?
    @ObservationIgnored private var changeHandler: UUID?
    @ObservationIgnored private var pendingUpdate: Task<Void, Never>?
    @ObservationIgnored private var retryTask: Task<Void, Never>?
    @ObservationIgnored private var lastSent: String?
    @ObservationIgnored private var lastSentAt: Date = .distantPast
    /// The song and place of the last status, without its line: whether only the line changed since.
    @ObservationIgnored private var lastPlace: String?
    /// The coming send already waited once for a line to start.
    @ObservationIgnored private var waitedForLine = false
    /// Songs whose lyrics the status asked for (once per song while the app runs, as the lock-screen line does).
    @ObservationIgnored private var askedLyrics: Set<String> = []

    init(model: AppModel) {
        self.model = model
    }

    /// At launch: connects when the listener linked Discord before, and follows the player.
    func start() {
        guard Self.isAvailable, changeHandler == nil, let model else { return }
        tokens = Keychain.codable(Tokens.self, for: Self.tokensKey)
        changeHandler = model.player.addChangeHandler { [weak self] change in
            switch change {
            case .track, .state, .timing: self?.scheduleUpdate()
            case .queue: break
            }
        }
        if tokens != nil { connect() }
    }

    /// Private Session started or ended: clear the status now, or show it again.
    func privacyChanged() { scheduleUpdate(after: 0) }

    /// Settings › Discord › Connect: sign in through the Discord app, then connect.
    func link() {
        #if DISCORD_SDK
        phase = .signingIn
        engine.authorize { [weak self] result in
            guard let self else { return }
            switch result {
            case .failure(let failure):
                diag("discord", "sign-in failed: \(failure.message)")
                self.phase = .failed(failure.message)
            case .success(let tokens):
                diag("discord", "signed in")
                self.save(tokens)
                self.connect()
            }
        }
        #endif
    }

    /// Settings › Discord › Disconnect: clears the status, forgets the tokens.
    func unlink() {
        #if DISCORD_SDK
        engine.clearPresence()
        engine.disconnect()
        #endif
        retryTask?.cancel()
        pendingUpdate?.cancel()
        save(nil)
        lastSent = nil
        phase = .off
        diag("discord", "disconnected by the listener")
    }

    // MARK: Connection

    private func save(_ tokens: Tokens?) {
        self.tokens = tokens
        if !Keychain.setCodable(tokens, for: Self.tokensKey) { diag("discord", "Keychain didn't take the token") }
    }

    private func connect() {
        #if DISCORD_SDK
        guard let tokens else { return }
        retryTask?.cancel()
        phase = .connecting
        // Refresh a token that ran out (they last about a week) or will within a day.
        if tokens.expires < Date().addingTimeInterval(24 * 3600) {
            engine.refresh(tokens.refresh) { [weak self] result in
                guard let self else { return }
                switch result {
                case .success(let fresh):
                    diag("discord", "token refreshed")
                    self.save(fresh)
                    self.useToken(fresh.access)
                case .failure(let failure):
                    let message = failure.message
                    diag("discord", "token refresh failed: \(message)")
                    // A refresh token that's no longer valid: sign in again. A network problem: try later.
                    if message.localizedCaseInsensitiveContains("invalid") {
                        self.save(nil)
                        self.phase = .failed(String(localized: "Discord signed Songless out. Connect again.", bundle: .app))
                    } else {
                        self.phase = .failed(message)
                        self.retry(after: 60)
                    }
                }
            }
        } else {
            useToken(tokens.access)
        }
        #endif
    }

    private func useToken(_ access: String) {
        #if DISCORD_SDK
        engine.onStatus = { [weak self] status, name, error in self?.statusChanged(status, name: name, error: error) }
        engine.connect(token: access) { [weak self] message in
            diag("discord", "token not taken: \(message)")
            self?.phase = .failed(message)
            self?.retry(after: 60)
        }
        #endif
    }

    /// `status` is the SDK's Discord_Client_Status: 0 disconnected, 3 ready.
    private func statusChanged(_ status: Int, name: String, error: String?) {
        diag("discord", "status \(name)\(error.map { " (\($0))" } ?? "")")
        switch status {
        case 3:
            phase = .ready
            lastSent = nil
            lastPlace = nil
            scheduleUpdate(after: 0.2)
        case 0:
            guard isLinked else { phase = .off; return }
            if let error {
                phase = .failed(error)
                retry(after: 30)
            } else {
                phase = .connecting
            }
        default:
            if phase != .ready { phase = .connecting }
        }
    }

    private func retry(after seconds: Double) {
        retryTask?.cancel()
        retryTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled, let self, self.isLinked else { return }
            self.connect()
        }
    }

    // MARK: Presence

    /// Player changes come in bursts (a new song is track, state and timing at once): wait a moment, then send
    /// what's left, at most every few seconds (Discord takes about five updates in 20 seconds).
    private func scheduleUpdate(after delay: Double = 1) {
        guard phase == .ready else { return }
        wake(at: max(Date().addingTimeInterval(delay), lastSentAt.addingTimeInterval(4)))
    }

    /// One wake at a time: a player change replaces a wake for the next line (the status is worked out again then).
    private func wake(at due: Date) {
        pendingUpdate?.cancel()
        pendingUpdate = Task { [weak self] in
            try? await Task.sleep(for: .seconds(max(0, due.timeIntervalSinceNow)))
            guard !Task.isCancelled, let self else { return }
            self.sendPresence()
        }
    }

    /// Works out the status now (so a line is the one sung when it goes out, not when it was planned) and sends it when
    /// it isn't on the profile yet. While a line shows, wakes again when the line can change.
    private func sendPresence() {
        #if DISCORD_SDK
        guard phase == .ready, let player = model?.player else { return }
        guard player.isPlaying, !player.isPrivate, model?.privateSession.isOn != true, let track = player.currentEntry?.track else {
            if lastSent != "" {
                engine.clearPresence()
                lastSent = ""
                lastPlace = nil
                lastSentAt = Date()
                diag("discord", "status cleared (not playing)")
            }
            return
        }
        // Never more often than every 4 s, whatever woke it.
        let free = lastSentAt.addingTimeInterval(4)
        guard Date() >= free else { return wake(at: free) }
        let now = Date().timeIntervalSince1970
        let rate = player.rate > 0 ? player.rate : 1
        // To the tenth of a second (`currentTime` only moves on the engine's half-second ticks): the line must be the
        // one sung when it goes out, and the start must stay steady for the place below.
        let position = player.exactTime
        // By the clock, also for a song at another tempo.
        let start = now - position / rate
        let length = (player.duration ?? track.duration).map { $0 / rate }
        // The lyrics are at the listener's timing already (as the lock-screen line). One update stands about 4 s.
        let lyrics = statusLyrics(track)
        let view = lyrics.map { DiscordLyrics.at($0, seconds: position, reach: 4 * rate) }
        // Small drifts of the position aren't worth an update; a seek, a new song or another line is.
        let place = "\(track.id)|\(Int((start / 3).rounded()))"
        let signature = place + "|" + (view?.text ?? "")
        if signature != lastSent {
            // Only the line changed and the next one starts within 2 s of the free slot: send when it starts instead,
            // so the status shows it as it's sung. Once per send, so lines close together can't hold the status back.
            if place == lastPlace, !waitedForLine, let next = view?.next {
                let wait = (next - 0.25 - position) / rate
                if wait > 0, Date().addingTimeInterval(wait).timeIntervalSince(free) < 2 {
                    waitedForLine = true
                    return wake(at: Date().addingTimeInterval(wait + 0.05))
                }
            }
            // One of the listener's files goes out as the service's song it is matched to; without a match only its title and artist.
            let isOwn = track.chosen.provider == .local, shown = isOwn ? model?.sharedMatch(of: track) ?? track : track
            let isAlone = isOwn && shown.id == track.id
            let song = DiscordSong(
                title: shown.displayTitle,
                artist: shown.artistLine,
                album: isAlone ? nil : shown.album?.title,
                cover: isAlone ? nil : shown.artwork?.webURL(minPixels: 512)?.absoluteString,
                link: isAlone ? nil : shown.webURL?.absoluteString,
                line: view?.text,
                start: start,
                end: length.map { start + $0 })
            engine.setPresence(song) { message in
                if let message { diag("discord", "status not taken: \(message)") }
            }
            if lastPlace != place { diag("discord", "status: \(track.title) – \(track.artistLine)") }
            lastSent = signature
            lastPlace = place
            lastSentAt = Date()
            waitedForLine = false
        }
        // Lyrics: look again when the line can change, never before the next free slot (and not in a tight loop while
        // the song is stuck buffering at a line's start).
        if let lyrics, let change = DiscordLyrics.nextChange(lyrics, seconds: position, reach: 4 * rate) {
            let due = Date().addingTimeInterval(max(0.25, (change - position) / rate + 0.05))
            wake(at: max(due, lastSentAt.addingTimeInterval(4)))
        }
        #endif
    }

    /// The song's synced lyrics for the status; nil when the setting is off, the listener turned the song's lyrics off,
    /// or there are none (yet). Asks for them once per song, as the lock-screen line does, and looks again when they came.
    private func statusLyrics(_ track: Track) -> Lyrics? {
        guard showsLyrics, let model else { return nil }
        if let lyrics = model.cachedLyrics(track) ?? nil { return lyrics.isSynced ? lyrics : nil }
        if !model.knowsLyrics(track), askedLyrics.insert(track.id).inserted {
            Task { [weak self] in
                await model.prefetchLyrics(track)
                guard let self, model.player.currentEntry?.track.id == track.id,
                      (model.cachedLyrics(track) ?? nil)?.isSynced == true else { return }
                self.scheduleUpdate(after: 0)
            }
        }
        return nil
    }

    #if DISCORD_SDK
    @ObservationIgnored private lazy var engine = DiscordEngine()
    #endif
}

/// What the status shows.
nonisolated struct DiscordSong: Sendable {
    var title: String
    var artist: String
    var album: String?
    var cover: String?
    var link: String?
    /// The lyrics sung now (`DiscordLyrics`), nil for none: then the artist stands under the title.
    var line: String?
    var start: TimeInterval
    var end: TimeInterval?
}

#if DISCORD_SDK
/// The SDK's C interface (cdiscord.h), one client for the app's lifetime. Callbacks arrive in `Discord_RunCallbacks`,
/// which a timer calls on the main thread.
@MainActor
private final class DiscordEngine {
    private let client: UnsafeMutablePointer<Discord_Client>
    private var pump: Timer?
    var onStatus: ((Int, String, String?) -> Void)?

    init() {
        client = .allocate(capacity: 1)
        client.initialize(to: Discord_Client())
        Discord_Client_Init(client)
        Discord_Client_SetApplicationId(client, DiscordPresence.applicationID)
        let box = Box<(Discord_Client_Status, Discord_Client_Error, Int32) -> Void> { [weak self] status, error, detail in
            guard let self else { return }
            let name = C.text { Discord_Client_StatusToString(status, &$0) }
            let problem: String? = error.rawValue == 0 ? nil : "\(C.text { Discord_Client_ErrorToString(error, &$0) }) \(detail)"
            self.onStatus?(Int(status.rawValue), name, problem)
        }
        Discord_Client_SetStatusChangedCallback(client, { status, error, detail, userData in
            guard let userData else { return }
            let box = Unmanaged<Box<(Discord_Client_Status, Discord_Client_Error, Int32) -> Void>>.fromOpaque(userData).takeUnretainedValue()
            MainActor.assumeIsolated { box.value(status, error, detail) }
        }, C.release, Unmanaged.passRetained(box).toOpaque())
        pump = Timer.scheduledTimer(withTimeInterval: 0.2, repeats: true) { _ in Discord_RunCallbacks() }
    }

    func authorize(_ done: @escaping (Result<DiscordPresence.Tokens, Failure>) -> Void) {
        var verifier = Discord_AuthorizationCodeVerifier()
        Discord_Client_CreateAuthorizationCodeVerifier(client, &verifier)
        var challenge = Discord_AuthorizationCodeChallenge()
        Discord_AuthorizationCodeVerifier_Challenge(&verifier, &challenge)
        let verifierText = C.text { Discord_AuthorizationCodeVerifier_Verifier(&verifier, &$0) }
        Discord_AuthorizationCodeVerifier_Drop(&verifier)

        var args = Discord_AuthorizationArgs()
        Discord_AuthorizationArgs_Init(&args)
        Discord_AuthorizationArgs_SetClientId(&args, DiscordPresence.applicationID)
        var scopes = Discord_String()
        Discord_Client_GetDefaultPresenceScopes(&scopes)
        Discord_AuthorizationArgs_SetScopes(&args, scopes)
        Discord_Free(scopes.ptr)
        Discord_AuthorizationArgs_SetCodeChallenge(&args, &challenge)
        Discord_AuthorizationCodeChallenge_Drop(&challenge)

        let box = Box<(String?, String, String) -> Void> { [weak self] error, code, redirect in
            if let error { return done(.failure(Failure(message: error))) }
            self?.exchange(code: code, verifier: verifierText, redirect: redirect, done)
        }
        Discord_Client_Authorize(client, &args, { result, code, redirect, userData in
            let error = C.failure(result)
            let code = C.take(code), redirect = C.take(redirect)
            guard let userData else { return }
            let box = Unmanaged<Box<(String?, String, String) -> Void>>.fromOpaque(userData).takeUnretainedValue()
            MainActor.assumeIsolated { box.value(error, code, redirect) }
        }, C.release, Unmanaged.passRetained(box).toOpaque())
        Discord_AuthorizationArgs_Drop(&args)
    }

    private func exchange(code: String, verifier: String, redirect: String,
                          _ done: @escaping (Result<DiscordPresence.Tokens, Failure>) -> Void) {
        let box = tokenBox(done)
        C.with(code) { code in C.with(verifier) { verifier in C.with(redirect) { redirect in
            Discord_Client_GetToken(client, DiscordPresence.applicationID, code, verifier, redirect,
                                    C.tokenCallback, C.release, Unmanaged.passRetained(box).toOpaque())
        } } }
    }

    func refresh(_ token: String, _ done: @escaping (Result<DiscordPresence.Tokens, Failure>) -> Void) {
        let box = tokenBox(done)
        C.with(token) { token in
            Discord_Client_RefreshToken(client, DiscordPresence.applicationID, token,
                                        C.tokenCallback, C.release, Unmanaged.passRetained(box).toOpaque())
        }
    }

    private func tokenBox(_ done: @escaping (Result<DiscordPresence.Tokens, Failure>) -> Void) -> TokenBox {
        TokenBox { error, access, refresh, expiresIn in
            if let error { return done(.failure(Failure(message: error))) }
            done(.success(.init(access: access, refresh: refresh, expires: Date().addingTimeInterval(TimeInterval(expiresIn)))))
        }
    }

    func connect(token: String, failed: @escaping (String) -> Void) {
        let box = Box<(String?) -> Void> { [weak self] error in
            if let error { return failed(error) }
            guard let self else { return }
            Discord_Client_Connect(self.client)
        }
        C.with(token) { token in
            Discord_Client_UpdateToken(client, Discord_AuthorizationTokenType_Bearer, token, { result, userData in
                let error = C.failure(result)
                guard let userData else { return }
                let box = Unmanaged<Box<(String?) -> Void>>.fromOpaque(userData).takeUnretainedValue()
                MainActor.assumeIsolated { box.value(error) }
            }, C.release, Unmanaged.passRetained(box).toOpaque())
        }
    }

    func disconnect() {
        Discord_Client_Disconnect(client)
    }

    func clearPresence() {
        Discord_Client_ClearRichPresence(client)
    }

    func setPresence(_ song: DiscordSong, done: @escaping (String?) -> Void) {
        var activity = Discord_Activity()
        Discord_Activity_Init(&activity)
        Discord_Activity_SetType(&activity, Discord_ActivityTypes_Listening)
        // The member list says "Listening to <song>" instead of the app's name.
        var display = Discord_StatusDisplayTypes_Details
        Discord_Activity_SetStatusDisplayType(&activity, &display)
        C.with(DiscordText.clip(song.title)) { text in var text = text; Discord_Activity_SetDetails(&activity, &text) }
        // With lyrics, the line stands under the title and the artist moves to the cover's text (as Overtone shows it).
        let state = song.line.map { "♪ " + $0 } ?? song.artist
        if !state.isEmpty { C.with(DiscordText.clip(state)) { text in var text = text; Discord_Activity_SetState(&activity, &text) } }

        var times = Discord_ActivityTimestamps()
        Discord_ActivityTimestamps_Init(&times)
        Discord_ActivityTimestamps_SetStart(&times, UInt64(max(0, song.start) * 1000))
        if let end = song.end { Discord_ActivityTimestamps_SetEnd(&times, UInt64(max(0, end) * 1000)) }
        Discord_Activity_SetTimestamps(&activity, &times)
        Discord_ActivityTimestamps_Drop(&times)

        var assets = Discord_ActivityAssets()
        Discord_ActivityAssets_Init(&assets)
        if let cover = song.cover, cover.hasPrefix("https://") {
            C.with(cover) { text in var text = text; Discord_ActivityAssets_SetLargeImage(&assets, &text) }
            // Shown as a third line: the artist while a line of lyrics shows, else only an album that isn't just the
            // song's own title (YouTube singles are). Discord wants at least two characters.
            if song.line != nil {
                if song.artist.count >= 2 {
                    C.with(DiscordText.clip(song.artist)) { text in var text = text; Discord_ActivityAssets_SetLargeText(&assets, &text) }
                }
            } else if let album = song.album, album.count >= 2, album.caseInsensitiveCompare(song.title) != .orderedSame {
                C.with(DiscordText.clip(album)) { text in var text = text; Discord_ActivityAssets_SetLargeText(&assets, &text) }
            }
        }
        Discord_Activity_SetAssets(&activity, &assets)
        Discord_ActivityAssets_Drop(&assets)

        if let link = song.link, link.hasPrefix("https://") {
            var button = Discord_ActivityButton()
            Discord_ActivityButton_Init(&button)
            C.with("Open song") { Discord_ActivityButton_SetLabel(&button, $0) }
            C.with(link) { Discord_ActivityButton_SetUrl(&button, $0) }
            Discord_Activity_AddButton(&activity, &button)
            Discord_ActivityButton_Drop(&button)
        }

        let box = Box<(String?) -> Void> { done($0) }
        Discord_Client_UpdateRichPresence(client, &activity, { result, userData in
            let error = C.failure(result)
            guard let userData else { return }
            let box = Unmanaged<Box<(String?) -> Void>>.fromOpaque(userData).takeUnretainedValue()
            MainActor.assumeIsolated { box.value(error) }
        }, C.release, Unmanaged.passRetained(box).toOpaque())
        Discord_Activity_Drop(&activity)
    }

    nonisolated struct Failure: Error, Sendable { let message: String }
}

/// A Swift closure handed to the SDK as callback user data.
private nonisolated final class Box<T>: @unchecked Sendable {
    let value: T
    init(_ value: T) { self.value = value }
}

private typealias TokenBox = Box<(String?, String, String, Int32) -> Void>

/// Glue for the C interface: strings in and out, results, the shared callbacks.
private nonisolated enum C {
    /// Releases a `Box` the SDK held as user data.
    static let release: Discord_FreeFn = { pointer in
        guard let pointer else { return }
        Unmanaged<AnyObject>.fromOpaque(pointer).release()
    }

    static let tokenCallback: Discord_Client_TokenExchangeCallback = { result, access, refresh, _, expiresIn, scopes, userData in
        let error = failure(result)
        let access = take(access), refresh = take(refresh)
        _ = take(scopes)
        guard let userData else { return }
        let box = Unmanaged<TokenBox>.fromOpaque(userData).takeUnretainedValue()
        MainActor.assumeIsolated { box.value(error, access, refresh, expiresIn) }
    }

    /// Lends `text` to the SDK for one call (the SDK copies what it keeps).
    static func with<R>(_ text: String, _ body: (Discord_String) -> R) -> R {
        var bytes = Array(text.utf8)
        return bytes.withUnsafeMutableBufferPointer { buffer in
            body(Discord_String(ptr: buffer.baseAddress, size: buffer.count))
        }
    }

    /// A string the SDK handed over: copied, then freed.
    static func take(_ string: Discord_String) -> String {
        guard let pointer = string.ptr else { return "" }
        defer { Discord_Free(pointer) }
        return String(decoding: UnsafeBufferPointer(start: pointer, count: string.size), as: UTF8.self)
    }

    /// A string the SDK writes into an out parameter.
    static func text(_ fill: (inout Discord_String) -> Void) -> String {
        var string = Discord_String()
        fill(&string)
        return take(string)
    }

    /// nil for a successful result, else its error text. Takes ownership of the result.
    static func failure(_ result: UnsafeMutablePointer<Discord_ClientResult>?) -> String? {
        guard let result else { return "no result" }
        defer { Discord_ClientResult_Drop(result) }
        if Discord_ClientResult_Successful(result) { return nil }
        let message = text { Discord_ClientResult_Error(result, &$0) }
        return message.isEmpty ? "failed" : message
    }
}
#endif
