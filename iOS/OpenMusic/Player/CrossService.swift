import AVFoundation
import OpenMusicCore
import SonglessHubKit
import SoundCloudKit
import SwiftUI
import SpotifyKit
import UIKit
import YouTubeMusicKit

// MARK: YouTube Music stand-ins

extension AppModel {
    private var youtube: YouTubeMusicProvider? {
        if let real = providers.first(where: { $0.id == .youtubeMusic }) as? YouTubeMusicProvider { return real }
        #if DEBUG
        return debugYouTube
        #else
        return nil
        #endif
    }

    // MARK: The stand-in's version (Now Playing's version mark)

    /// The copies on YouTube Music that may stand in for the song `playing` stands in for, or for the song itself when it can't
    /// play, the same recording first.
    func standInVersions(for playing: Track) async throws -> [Track] {
        guard let youtube else { return [] }
        let copies = try await youtube.standInVersions(for: player.song(for: playing))
        // The song itself can't play here.
        return playing.extra["substituteFor"] == nil ? copies.filter { $0.id != playing.id } : copies
    }

    /// Choose Another Version, for a song that can't play: in the notice about it and in its menu in the queue.
    func chooseVersion(for song: Track) {
        versionRequest = song
        // Nobody could show it (something else came up): the next tap asks anew.
        Task {
            try? await Task.sleep(for: .milliseconds(500))
            if versionRequest == song { versionRequest = nil }
        }
    }

    /// The copy chosen for a song that can't play or was skipped (nil: the one found by itself again): it is kept and takes the
    /// song's place in the queue. What plays goes on, unless the player stopped at this very song.
    func chooseCopy(_ copy: Track?, for song: Track) {
        StandInChoices.set(copy, for: song.chosenID)
        let stand = copy.map { StandInMatch.standIn($0, for: song) }
        diag("player", "version: \(copy.map { "\($0.provider.rawValue) \($0.providerID)" } ?? "automatic") chosen for a \(song.provider.displayName) song")
        player.chooseCopy(stand, for: song)
        guard let stand, player.current?.chosenID == song.chosenID, !player.isPlaying, player.state != .loading else { return }
        player.replaceCurrent(with: stand, at: 0)
        player.resume()
    }

    /// Keeps `copy` as the stand-in for the song `playing` stands in for and plays it now; nil goes back to the copy
    /// found by itself. Another cut starts from the beginning, the same one goes on where it was.
    func chooseStandIn(_ copy: Track?, for playing: Track) async {
        guard let song = playing.extra["substituteFor"] else { return }
        StandInChoices.set(copy, for: song)
        let next: Track?, own = player.song(for: playing)
        if let copy {
            next = StandInMatch.standIn(copy, for: playing)
        } else if playsFrom(own) != nil {
            // Where the setting has it play from (SoundCloud as the Main Service).
            next = (try? await copyElsewhere(of: own)) ?? nil
        } else if let youtube {
            next = await youtube.matchSong(own)
        } else {
            next = nil
        }
        guard let next, next.providerID != playing.providerID, player.currentEntry?.track.id == playing.id else { return }
        let sameCut = abs((next.duration ?? 0) - (playing.duration ?? 0)) <= 3
        player.replaceCurrent(with: next, at: sameCut ? player.currentTime : 0)
    }

    /// Spotify on iPhone only plays through Spotify Connect, which needs the Spotify app awake. When it can't play, the same song
    /// plays from YouTube Music instead of being skipped. So does a SoundCloud song SoundCloud can't play in full here (a Go+
    /// preview, DRM-protected, blocked in this country, gone), and a YouTube Music song YouTube refuses plays from SoundCloud, as
    /// Settings › Playback › When a Song Can't Play says. One that no copy is found for is skipped, with a notice why.
    func installStandIns() {
        if let spotify = providers.first(where: { $0.id == .spotify }) as? SpotifyProvider {
            let waker = SpotifyWaker { [weak spotify] in spotify?.clientID }
            spotifyWaker = waker
            extensions.urlHandlers.insert({ [weak waker] url in waker?.handle(url) ?? false }, at: 0)
            spotify.engine.wakeSpotify = { uri in await waker.wake(playing: uri) }
        }
        YouTubeBotCheck.standInsPlay = songSources.hasFallback(.youtubeMusic)
        // Shuffle lets tempos follow each other where they are known (never measured for it).
        player.shuffleTempo = { track in
            let info = FlowAnalyzer.shared.cached(track)
            return (info?.intro.flatMap { $0.isTrusted ? $0 : nil } ?? info?.tail.flatMap { $0.isTrusted ? $0 : nil })?.bpm
        }
        // Another service is the Main Service, or its own only shows songs (Settings › Playback): the copy plays at once.
        player.playsElsewhere = { [weak self] track in
            guard let self else { return false }
            if track.provider == .local { return OwnShare.playsElsewhere(isHere: self.own.isHere(track), self.match(of: track)) }
            guard self.playsFrom(track) != nil else { return false }
            // Its own audio is on this iPhone.
            return self.downloads.song(track).map { $0.source != nil } ?? true
        }
        player.playsItself = { [weak self] track in
            guard let self else { return true }
            if track.provider == .local { return self.own.isHere(track) }
            return self.mainService.playsItself(track.provider, listed: self.songSources.shownOnly.contains(track.provider))
        }
        player.substitute = { [weak self] track, error in try await self?.copy(of: track, after: error) }
        // While a Spotify song plays from YouTube Music (Spotify can't play here now), the next Spotify song is matched
        // ahead of time: the engine then prepares and measures it, so Flow and crossfade reach it, and it starts without
        // trying Spotify first.
        player.standInAhead = { [weak self] next, current in
            guard let self else { return nil }
            let elsewhere = self.player.playsElsewhere?(next) == true
            if next.provider == .local { return elsewhere ? try await self.matchCopy(for: next, self.match(of: next)) : nil }
            guard elsewhere || (self.songSources.hasFallback(.spotify) && next.provider == .spotify && current.extra["substituteFrom"] == ProviderID.spotify.rawValue)
            else { return nil }
            if let saved = self.savedCopy(of: next) { return saved }
            guard let youtube = self.youtube else { return nil }
            if self.downloads.isOffline {
                // Nobody could be asked: that isn't "no copy", and it is asked again.
                if elsewhere { throw URLError(.notConnectedToInternet) }
                return nil
            }
            return elsewhere ? try await self.copyElsewhere(of: next) : try await youtube.findSong(next)
        }
        player.onStandInHeard = { [weak self] entry, error in self?.tellCopy(entry, error) }
        player.onSkipped = { [weak self] skipped in self?.tellSkipped(skipped) }
        player.onPassedOver = { [weak self] uid, song in self?.notePassedOver(uid, song) }
        // Without a network, and in sync.
        player.onLoadFailure = { [weak self] track, message in
            guard let self, !self.toldOutage(message) else { return }
            var text = message
            // SoundCloud can't play it and the stand-in found nothing (or is off): say both.
            if let known = SoundCloudUnavailable.known(for: track) {
                text = self.songSources.mayStandIn(for: .soundcloud) ? known.noCopyDescription : known.localizedDescription
            }
            // In sync the others play it, so this iPhone waits instead of skipping.
            let told = self.player.isInSync ? String(localized: "Couldn't play \(track.displayTitle): \(Self.short(text))", bundle: .app)
                : String(localized: "Skipped \(track.displayTitle): \(Self.short(text))", bundle: .app)
            self.show(Toast(text: told, symbol: "exclamationmark.triangle.fill"))
        }
    }

    /// A song that can't play is skipped, now or at its turn: which, why, and the way to another version of it.
    private func tellSkipped(_ skipped: SkippedSong) {
        guard !toldOutage(skipped.message) else { return }
        let song = skipped.track
        let isSearched = skipped.hasNoCopy && songSources.mayStandIn(for: song.provider)
        let reason = Self.short(SkipReason.text(song, skipped.error, searched: isSearched))
        var toast = Toast(text: String(localized: "Skipped \(song.displayTitle): \(reason)", bundle: .app), symbol: "exclamationmark.triangle.fill")
        // (Not for a missing sign-in and the like: another version wouldn't help.)
        if song.provider == .local {
            toast.undo = { [weak self] in self?.ownMatching = song }
            toast.action = String(localized: "Change Match…", bundle: .app)
        } else if SkipReason.offersVersion(skipped.error) {
            toast.undo = { [weak self] in self?.chooseVersion(for: song) }
            toast.action = String(localized: "Choose Another Version", bundle: .app)
        }
        show(toast)
    }

    private static func short(_ reason: String) -> String { reason.count > 90 ? String(reason.prefix(87)) + "…" : reason }

    /// No network, or YouTube blocks this one: one message says why, instead of one per song.
    private func toldOutage(_ message: String) -> Bool {
        if downloads.isOffline {
            show(Toast(text: String(localized: "You're offline. Downloaded songs still play.", bundle: .app), symbol: "wifi.slash"), seconds: 3)
            return true
        }
        guard YouTubeBotCheck.note(message) else { return false }
        show(Toast(text: String(localized: "YouTube is blocking this network for a while (too many requests). Try again later or switch between Wi-Fi and mobile data.", bundle: .app), symbol: "exclamationmark.triangle.fill"), seconds: 6)
        return true
    }

    /// Why a song in the queue will be skipped, as its notice says.
    func whySkipped(_ entry: QueueEntry) -> String? {
        guard let mark = player.passedOver(entry.uid) else { return nil }
        let song = entry.playsFor ?? entry.track
        return SkipReason.text(song, mark.error, searched: songSources.mayStandIn(for: song.provider))
    }

    /// The copy of a song its own service can't play (`PlayerController.substitute`). Nil: there is none, or the settings want
    /// none. Throws when the other service couldn't be asked: that isn't "no copy".
    private func copy(of track: Track, after error: any Error) async throws -> Track? {
        // One of the listener's files: its match or nothing, nobody is asked for a song like it.
        if track.provider == .local { return try await substituteOwn(track, error) }
        // A downloaded copy plays at once, without a search (and offline).
        if track.extra["substituteFor"] == nil, let saved = savedCopy(of: track) { return saved }
        // Asked for in the settings: the copy simply plays.
        if error is PlaysElsewhereError { return try await copyElsewhere(of: track) }
        // The one the listener chose for this song, whatever the settings say.
        if let chosen = chosenCopy(of: track) { return chosen }
        guard songSources.mayStandIn(for: track.provider) else { return nil }
        switch track.provider {
        case .youtubeMusic: return try await soundCloudCopy(of: track, error: error)
        case .soundcloud: return Self.soundCloudNeedsStandIn(track, error) ? try await youtube?.findSong(track) : nil
        case .spotify: return try await youtube?.findSong(track)
        case .local: return nil
        }
    }

    /// The downloaded copy that plays in place of `song`: nil when the listener picked another version since, which can be reached.
    private func savedCopy(of song: Track) -> Track? {
        guard let saved = downloads.song(song), saved.source != nil,
              !saved.makesWay(for: chosenCopy(of: song), online: downloads.isOnline) else { return nil }
        return saved.playableTrack
    }

    /// What is on this iPhone for the match of one of the listener's files: its download, or the version of it they picked since,
    /// while that can be reached.
    func savedMatch(_ match: Track) -> Track? {
        guard let saved = downloads.song(match) else { return nil }
        if saved.source != nil, let chosen = chosenCopy(of: match), saved.makesWay(for: chosen, online: downloads.isOnline) { return chosen }
        return saved.playableTrack
    }

    private func chosenCopy(of song: Track) -> Track? {
        guard let chosen = StandInChoices.choice(for: song.id), !StandInMemory.isBroken(chosen.id) else { return nil }
        return StandInMatch.standIn(chosen, for: song)
    }

    /// A copy is heard in place of a song its own service can't play: where it comes from, and why.
    private func tellCopy(_ entry: QueueEntry, _ error: any Error) {
        guard let song = entry.playsFor else { return }
        let copy = entry.track
        if song.provider == .local { return tellNotHere(song, from: copy.provider) }
        if let source = downloads.song(song)?.source, source.id == copy.id {
            return show(Toast(text: DownloadedSong.sourceLabel(source), symbol: "arrow.down.circle.fill"), seconds: 3)
        }
        let text: String
        switch (song.provider, copy.provider) {
        case (.youtubeMusic, .soundcloud):
            text = switch YouTubeRefusal(message: error.localizedDescription) {
            case .ageRestricted?: String(localized: "From SoundCloud. Age-restricted on YouTube.", bundle: .app)
            case .botCheck?: String(localized: "From SoundCloud. YouTube is blocking this network right now.", bundle: .app)
            case .unavailable?, nil: String(localized: "From SoundCloud. Not available on YouTube.", bundle: .app)
            }
        case (.spotify, .youtubeMusic), (.soundcloud, .youtubeMusic):
            // Why the service couldn't, in its first sentence: the listener can tell "Spotify is closed" from a sign-in problem.
            let why = error.localizedDescription.split(separator: ".").first.map(String.init) ?? String(localized: "\(song.provider.displayName) can't play right now", bundle: .app)
            text = String(localized: "From YouTube Music. \(why).", bundle: .app)
        default:
            // Another upload on the same service, which the listener chose.
            return
        }
        show(Toast(text: text, symbol: "arrow.triangle.swap"), seconds: 4)
    }

    /// The service `song` plays from instead of its own (`MainService`), if that one is there.
    private func playsFrom(_ song: Track) -> ProviderID? {
        switch mainService.playsFrom(song.provider, listed: songSources.shownOnly.contains(song.provider)) {
        case .youtubeMusic?: youtube == nil ? nil : .youtubeMusic
        case .soundcloud?: soundCloud == nil ? nil : .soundcloud
        default: nil
        }
    }

    /// What plays an own song's match where its own service doesn't (`playsFrom`, and Spotify, which needs its app). Nil when it
    /// plays itself.
    func copyOfMatch(_ song: Track) async throws -> Track? {
        if playsFrom(song) != nil { return try await copyElsewhere(of: song) }
        guard song.provider == .spotify, songSources.hasFallback(.spotify), let youtube else { return nil }
        return try await youtube.findSong(song)
    }

    /// The copy there; nil when it has none. Throws when the service couldn't be asked.
    private func copyElsewhere(of song: Track) async throws -> Track? {
        guard let service = playsFrom(song) else { return nil }
        if service == .soundcloud {
            // The copy the listener chose for this song comes first.
            if let chosen = chosenCopy(of: song) { return chosen }
            guard songSources.shownOnly.contains(song.provider), song.provider != .youtubeMusic else { return try await soundCloud?.findStandIn(for: song) }
            if let copy = await soundCloud?.standIn(for: song) { return copy }
            // SoundCloud has none, and its own service only shows songs here.
        }
        return try await youtube?.findSong(song)
    }

    /// A SoundCloud song SoundCloud can't play in full here, whatever the reason: a Go+ preview, only DRM-protected streams,
    /// blocked in this country, gone, no stream this iPhone plays. Plays, previews and downloads from YouTube Music.
    static func soundCloudNeedsStandIn(_ track: Track, _ error: any Error) -> Bool {
        track.provider == .soundcloud && (LoadFailures.isFinal(error) || track.extra["policy"] == "SNIP" || SoundCloudUnavailable.known(for: track) != nil)
    }

    /// YouTube Music, for the Canvas chooser.
    var canvasYouTube: YouTubeMusicProvider? { youtube }

    /// The listener's Canvas for a song: `.off`, a stretch of a video (`clip` is its cut file), or nil for automatic.
    /// A downloaded song's saved Canvas follows.
    func setCanvasChoice(_ choice: CanvasChoice?, for track: Track, clip: URL? = nil) {
        let key = YouTubeMusicProvider.canvasKey(track)
        CanvasChoices.set(choice, for: key)
        let record = choice.flatMap { try? HubJSON.from($0) }
        if choice == nil || record != nil { sharing.canvases?.changed(key, to: record) }
        canvasCache[key] = nil
        canvasMisses[key] = nil
        switch choice {
        case .video?: if let clip { downloads.setCanvas(clip, for: track) }
        // Off, or automatic (found and saved again on the next play).
        case .off?, nil: downloads.setCanvas(nil, for: track)
        }
        canvasRevision += 1
        switch choice {
        case .video?: show(Toast(text: String(localized: "Canvas set", bundle: .app), symbol: "video.fill"))
        case .off?: show(Toast(text: String(localized: "No Canvas for this song", bundle: .app), symbol: "video.slash"))
        case nil: show(Toast(text: String(localized: "Automatic Canvas", bundle: .app), symbol: "wand.and.stars"))
        }
    }

    /// A restored backup's Canvases, chosen by hand: they join the ones here. A changed song's saved clip goes, and the
    /// chosen stretch is cut when the song plays. `alsoChanged`: songs whose choice was taken back on another device.
    func restoreCanvasChoices(_ choices: [String: CanvasChoice], alsoChanged: Set<String> = []) {
        let changed = CanvasChoices.merge(choices).union(alsoChanged)
        guard !changed.isEmpty else { return }
        sharing.canvases?.restored()
        for key in changed {
            canvasCache[key] = nil
            canvasMisses[key] = nil
        }
        for song in downloads.songs where song.canvasFile != nil && changed.contains(YouTubeMusicProvider.canvasKey(song.track)) {
            downloads.setCanvas(nil, for: song.track)
        }
        canvasRevision += 1
    }

    /// Whose audio plays for a song that is still as listed (`PlayingCopy`).
    func playingCopy(_ track: Track, exact: Bool) -> PlayingCopy {
        .of(track, download: downloads.song(track), elsewhere: exact ? playsFrom(track) : nil, exact: exact)
    }

    /// The song as Flow measures and previews it, and the engine that resolves its stream: itself, or for Spotify
    /// (no audio of its own on iPhone) the YouTube Music copy, downloaded or matched. `exact`: the copy that will play, also
    /// where another service plays the song (as `standInAhead` finds it); nil when that one couldn't be asked.
    func flowPlayable(_ track: Track, exact: Bool = false) async -> (track: Track, engine: AVPlaybackEngine)? {
        var playable = track
        switch playingCopy(track, exact: exact) {
        case .itself: break
        case .saved(let copy): playable = copy
        case .on:
            var copy: Track?
            if exact, playsFrom(track) != nil {
                do {
                    copy = try await YouTubeBotCheck.$background.withValue(true) { try await copyElsewhere(of: track) }
                } catch {
                    diag("flow", "no answer about a copy of \(track.title): \(error.localizedDescription)")
                    return nil
                }
            }
            // There is no copy: it plays from its own service.
            if copy == nil, track.provider == .spotify { copy = await youtube?.matchSong(track) }
            guard copy != nil || track.provider != .spotify else { return nil }
            playable = copy ?? track
        }
        guard let engine = player.provider(for: playable.provider)?.playbackEngine as? AVPlaybackEngine else { return nil }
        return (playable, engine)
    }

    /// Once per launch, a while after it: every downloaded song's automatic Canvas is read for burnt-in lyrics (on the
    /// phone, each clip once), and a lyric video is swapped for the song's music video when one can be found now
    /// (otherwise it goes, and the next play looks again).
    func replaceLyricCanvases() {
        guard canvasEnabled else { return }
        Task(priority: .background) { [weak self] in
            try? await Task.sleep(for: .seconds(20))
            guard let self else { return }
            var replaced = 0, removed = 0
            for song in self.downloads.songs {
                guard let name = song.canvasFile else { continue }
                let track = song.track
                let key = YouTubeMusicProvider.canvasKey(track)
                guard CanvasChoices.choice(for: key) == nil else { continue }
                let url = DownloadStore.shared.fileURL(name)
                guard FileManager.default.fileExists(atPath: url.path),
                      await YouTubeMusicProvider.savedClipIsLyricVideo(url) else { continue }
                self.downloads.setCanvas(nil, for: track)
                self.canvasCache[track.extra["substituteFor"] ?? track.id] = nil
                removed += 1
                guard !self.downloads.isOffline, !YouTubeBotCheck.isPaused, let youtube = self.youtube else { continue }
                YouTubeMusicProvider.canvasOnExpensiveNetwork = self.downloads.isExpensive
                if case .file(let clip)? = await youtube.canvasClip(for: track) {
                    self.downloads.setCanvas(clip, for: track)
                    replaced += 1
                }
                // One song after the other, gently.
                try? await Task.sleep(for: .seconds(2))
            }
            if removed > 0 {
                diag("canvas", "downloads: \(removed) lyric video(s) found, \(replaced) replaced by a music video")
                self.canvasRevision += 1
            }
        }
    }

    /// A short muted loop of the song's music video, or nil (no video, turned off, Low Power Mode, Low Data Mode without a
    /// saved one, sample data).
    func canvas(for track: Track) async -> CanvasClip? {
        guard canvasEnabled, !ProcessInfo.processInfo.isLowPowerModeEnabled else { return nil }
        // Turned off for this song by the listener.
        let key = YouTubeMusicProvider.canvasKey(track), choice = CanvasChoices.choice(for: key)
        if choice == .off { return nil }
        // One of the listener's files: with Look Up Online off or in a Private Session nobody is asked.
        let from = canvasFrom(key, isChosen: choice != nil, hasArtist: !track.artists.isEmpty)
        if from == .none { return nil }
        // Saved with a download: kept with it, offline too. A file's match has its own there, and a Canvas chosen for the file is
        // another one.
        let saved = choice != nil && OwnShare.isOwnOrFor(track) ? nil : downloads.song(track)
        if let file = saved?.canvasFile {
            let url = DownloadStore.shared.fileURL(file)
            if FileManager.default.fileExists(atPath: url.path) {
                // One chosen by the listener stays; an automatic one that turns out a lyric video goes.
                if choice != nil { return .file(url) }
                let lyrics = await YouTubeMusicProvider.savedClipIsLyricVideo(url)
                if !lyrics { return .file(url) }
                downloads.setCanvas(nil, for: track)
            }
        }
        if from == .saved { return YouTubeMusicProvider.savedCanvas(key).map { CanvasClip.file($0.file) } }
        guard let youtube else { return nil }
        if let known = canvasCache[key], case .file(let url)? = known, FileManager.default.fileExists(atPath: url.path) { return known }
        // No music video found a little while ago (or the lookup failed): don't search again for every open of Now
        // Playing. A song without one rests three days in `canvasClip` itself.
        if let missed = canvasMisses[key], Date().timeIntervalSince(missed) < 1800 { return nil }
        // Offline, and in Low Data Mode (the listener asked to save data): saved clips only. (While YouTube's bot check is
        // on, `canvasClip` asks the listener's devices, not YouTube.)
        guard !(downloads.isOffline || downloads.isConstrained) || YouTubeMusicProvider.savedCanvas(key) != nil else { return nil }
        // On cellular the clip is cut from 720p, about half the bytes of 1080p.
        YouTubeMusicProvider.canvasOnExpensiveNetwork = downloads.isExpensive
        // One of the listener's files: its match on YouTube Music is the better thing to start from than a search.
        let match = track.provider == .local ? match(of: track).flatMap { $0.song?.provider == .youtubeMusic ? $0 : nil } : nil
        let clip = await youtube.canvasClip(for: OwnShare.standIn(track, match) ?? track)
        // Left before the lookup began, or a Private Session began: that is no miss.
        if clip == nil, Task.isCancelled || !asksForCanvas(key) { return nil }
        if clip == nil, !YouTubeBotCheck.isPaused { canvasMisses[key] = Date() }
        // A downloaded song without a Canvas (none found then, or back to automatic) keeps this one for offline.
        if case .file(let url)? = clip, let saved, saved.canvasFile == nil { downloads.setCanvas(url, for: track) }
        // Only a clip saved on the phone is remembered: a streamed one (its link expires) or none at all (no network,
        // a cut that timed out) is looked up again the next time Now Playing opens.
        if case .file? = clip { canvasCache[key] = .some(clip) }
        return clip
    }
}

// MARK: Canvas view

/// Loops a canvas clip, muted, filling its frame. Calls `onReady` once the first frame is on screen.
struct CanvasVideo: UIViewRepresentable {
    let clip: CanvasClip
    let isPlaying: Bool
    var onReady: () -> Void = {}
    /// The loop stopped moving and reloading it didn't help: the screen should drop it.
    var onStuck: () -> Void = {}

    func makeUIView(context: Context) -> CanvasPlayerView {
        let view = CanvasPlayerView()
        view.onReady = onReady
        view.onStuck = onStuck
        view.load(clip)
        return view
    }

    func updateUIView(_ view: CanvasPlayerView, context: Context) {
        view.onReady = onReady
        view.onStuck = onStuck
        if view.clip != clip { view.load(clip) }
        view.setPlaying(isPlaying)
    }

    static func dismantleUIView(_ view: CanvasPlayerView, coordinator: ()) {
        view.unload()
    }
}

final class CanvasPlayerView: UIView {
    /// A sublayer, not the view's own layer: the letterbox zoom transforms it, and a transform on the view's own
    /// layer changes the view's frame, which SwiftUI then sets back, which changes the bounds the zoom is computed
    /// from — a layout loop that froze the whole app on songs whose clip had black bars.
    private let playerLayer = AVPlayerLayer()
    private let player = AVQueuePlayer()
    private var looper: AVPlayerLooper?
    /// A saved clip's other turn: before the one on screen ends, this one starts from the beginning and comes up over it,
    /// so the loop has no cut and no hitch. (A streamed clip would be loaded twice for that: it goes on with `looper`.)
    private let otherLayer = AVPlayerLayer()
    private let other = AVPlayer()
    /// The turn on screen is `other`'s.
    private var otherIsFront = false
    private var front: AVPlayer { otherIsFront ? other : player }
    /// Where a turn of the saved clip ends; nil for a streamed one.
    private var turnEnd: TimeInterval?
    private var turnObservers: [(player: AVPlayer, token: Any)] = []
    private var endObservers: [NSObjectProtocol] = []
    private var fadeTask: Task<Void, Never>?
    private static let turnFade: TimeInterval = 0.6
    private var readyObservation: NSKeyValueObservation?
    private var statusObservation: NSKeyValueObservation?
    nonisolated(unsafe) private var foreground: NSObjectProtocol?
    /// What the screen wants, kept so the loop picks up again after the app was in the background (iOS pauses it).
    private var wantsPlaying = true
    private var reloads = 0
    private(set) var clip: CanvasClip?
    var onReady: () -> Void = {}
    var onStuck: () -> Void = {}
    /// The loop's first frame was on screen once: only then can it be stuck (a reload that never shows counts too).
    private var displayed = false
    /// Notices a loop whose picture stopped moving while it should play (a stalled stream, mostly when several songs
    /// were skipped in a row and their loops all loaded at once).
    private var watchTask: Task<Void, Never>?
    private var stalls = 0
    /// Since when the loop has been moving without a stall: one that played a while has its stalls forgiven.
    private var movingSince: Date?
    /// Black bars found in the clip's picture, and the picture's size: zoomed away in `layoutSubviews`.
    private var letterbox: CanvasLetterbox.Box?
    private var videoSize: CGSize = .zero
    private var letterboxTask: Task<Void, Never>?
    private var lengthTask: Task<Void, Never>?

    override init(frame: CGRect) {
        super.init(frame: frame)
        for (player, shown) in [(player, playerLayer), (other, otherLayer)] {
            player.isMuted = true
            player.allowsExternalPlayback = false
            player.preventsDisplaySleepDuringVideoPlayback = false
            player.audiovisualBackgroundPlaybackPolicy = .pauses
            shown.player = player
            shown.videoGravity = .resizeAspectFill
            layer.addSublayer(shown)
        }
        otherLayer.opacity = 0
        clipsToBounds = true
        isUserInteractionEnabled = false
        backgroundColor = .clear
        foreground = NotificationCenter.default.addObserver(forName: UIApplication.didBecomeActiveNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.resume() }
        }
    }

    deinit {
        if let foreground { NotificationCenter.default.removeObserver(foreground) }
    }

    /// Back from the background or from another screen: play again, and rebuild the loop if it stopped for good.
    private func resume() {
        guard let clip, wantsPlaying else { return }
        if watchTask == nil { watch() }
        // Only a loop that really stopped: right after `load` the looper hasn't queued its items yet.
        if (looper == nil && turnEnd == nil) || looper?.status == .failed || front.currentItem?.status == .failed {
            guard reloads < 3 else { return }
            reloads += 1
            diag("canvas", "loop stopped, rebuilding it")
            load(clip)
        } else if front.rate == 0 {
            // It stopped on its last picture: the next turn.
            if let turnEnd, front.currentTime().seconds >= turnEnd - 0.05 { front.seek(to: .zero) }
            front.play()
        }
    }

    required init?(coder: NSCoder) { fatalError() }

    override func layoutSubviews() {
        super.layoutSubviews()
        applyLetterbox(animated: false)
    }

    /// Sizes the player layer to the view (bounds and position, never `frame`, which a transform makes undefined)
    /// and zooms it. Never touches the view itself, so it can't start another layout pass.
    private func applyLetterbox(animated: Bool) {
        let size = bounds.size
        let t = letterbox.map { CanvasLetterbox.transform(box: $0, video: videoSize, view: size) } ?? .identity
        let target = CGRect(origin: .zero, size: size)
        let center = CGPoint(x: size.width / 2, y: size.height / 2)
        let layers = [playerLayer, otherLayer]
        guard layers.contains(where: { $0.bounds != target || $0.position != center || $0.affineTransform() != t }) else { return }
        CATransaction.begin()
        if animated {
            CATransaction.setAnimationDuration(0.3)
        } else {
            CATransaction.setDisableActions(true)
        }
        for layer in layers {
            layer.bounds = target
            layer.position = center
            layer.setAffineTransform(t)
        }
        CATransaction.commit()
    }

    /// Finds black bars once per clip (remembered), then zooms them away.
    private func findLetterbox(_ asset: AVAsset, key: String, times: [Double]) {
        letterboxTask?.cancel()
        // A reload of the same clip keeps its zoom (no jump out and back); a new clip starts unzoomed.
        if let known = CanvasLetterbox.cached(key), known == letterbox {
        } else {
            letterbox = nil
            applyLetterbox(animated: false)
        }
        letterboxTask = Task { [weak self] in
            let size: CGSize
            if let track = try? await asset.loadTracks(withMediaType: .video).first,
               let (natural, turn) = try? await track.load(.naturalSize, .preferredTransform) {
                let r = CGRect(origin: .zero, size: natural).applying(turn)
                size = CGSize(width: abs(r.width), height: abs(r.height))
            } else { return }
            let box: CanvasLetterbox.Box?
            if let known = CanvasLetterbox.cached(key) {
                box = known
            } else {
                box = await CanvasLetterbox.detect(asset, at: times)
                guard !Task.isCancelled else { return }
                CanvasLetterbox.remember(box, for: key)
                if let box { diag("canvas", "black bars found, zooming (top \(Int(box.top * 100)) %, bottom \(Int((1 - box.bottom) * 100)) %)") }
            }
            guard let self, !Task.isCancelled else { return }
            self.videoSize = size
            self.letterbox = box
            self.applyLetterbox(animated: true)
        }
    }

    /// Loops a chosen clip of another length than the usual 8 s whole, once its length is known.
    private func readLength(_ asset: AVAsset, of clip: CanvasClip) {
        lengthTask?.cancel()
        lengthTask = Task { [weak self] in
            guard let seconds = try? await asset.load(.duration).seconds, seconds.isFinite,
                  seconds > 1, seconds < 15.5, abs(seconds - YouTubeMusicProvider.canvasLength) > 0.3 else { return }
            guard let self, !Task.isCancelled, self.clip == clip else { return }
            self.load(clip, fileLength: seconds)
        }
    }

    func load(_ clip: CanvasClip, fileLength: TimeInterval? = nil) {
        self.clip = clip
        looper?.disableLooping()
        looper = nil
        endTurns()
        player.removeAllItems()
        let item: AVPlayerItem
        switch clip {
        case .file(let url):
            item = AVPlayerItem(url: url)
            // A saved clip holds at least the Canvas length; its header may claim the whole video's length. A chosen
            // stretch is cut exactly (5 to 15 s) and its header says how long: looped whole once that is read.
            let end = (fileLength ?? YouTubeMusicProvider.canvasLength) - 0.1
            turnEnd = end
            item.forwardPlaybackEndTime = CMTime(seconds: end, preferredTimescale: 600)
            player.insert(item, after: nil)
            followTurns(of: player, item, end)
            if fileLength == nil { readLength(item.asset, of: clip) }
            findLetterbox(item.asset, key: url.lastPathComponent, times: [0.5, 3.5, 6.5])
        case .stream(let url, let start, let length, let agent):
            let asset = AVURLAsset(url: url, options: [AVURLAssetHTTPUserAgentKey: agent])
            item = AVPlayerItem(asset: asset)
            looper = AVPlayerLooper(player: player, templateItem: item, timeRange: CMTimeRange(start: CMTime(seconds: start, preferredTimescale: 600),
                                                                                             duration: CMTime(seconds: length, preferredTimescale: 600)))
            findLetterbox(asset, key: url.path, times: [start + 0.5, start + length / 2])
        }
        // KVO may call from any thread.
        readyObservation = playerLayer.observe(\.isReadyForDisplay, options: [.initial, .new]) { @Sendable [weak self] layer, _ in
            guard layer.isReadyForDisplay else { return }
            Task { @MainActor in
                guard let self else { return }
                self.displayed = true
                self.prepareOther()
                self.onReady()
            }
        }
        if wantsPlaying { watch() }
        let failed: @Sendable (String?) -> Void = { [weak self] reason in
            Task { @MainActor in
                diag("canvas", "loop failed: \(reason ?? "unknown")")
                self?.resume()
            }
        }
        if let looper {
            statusObservation = looper.observe(\.status, options: [.new]) { @Sendable looper, _ in
                if looper.status == .failed { failed(looper.error?.localizedDescription) }
            }
        } else {
            statusObservation = item.observe(\.status, options: [.new]) { @Sendable item, _ in
                if item.status == .failed { failed(item.error?.localizedDescription) }
            }
        }
        if wantsPlaying { player.play() }
    }

    // MARK: Turns of a saved clip

    /// The next turn starts a moment before this one ends (or, if that moment was missed, at its end).
    private func followTurns(of player: AVPlayer, _ item: AVPlayerItem, _ end: TimeInterval) {
        player.actionAtItemEnd = .pause
        let at = NSValue(time: CMTime(seconds: end - min(Self.turnFade, end / 4), preferredTimescale: 600))
        let token = player.addBoundaryTimeObserver(forTimes: [at], queue: .main) { [weak self, weak player] in
            MainActor.assumeIsolated {
                if let self, let player { self.nextTurn(after: player) }
            }
        }
        turnObservers.append((player, token))
        endObservers.append(NotificationCenter.default.addObserver(forName: AVPlayerItem.didPlayToEndTimeNotification, object: item, queue: .main) { [weak self, weak player] _ in
            MainActor.assumeIsolated {
                if let self, let player { self.nextTurn(after: player) }
            }
        })
    }

    /// The other player gets the clip once the first picture is on screen: songs skipped through need only one.
    private func prepareOther() {
        guard let turnEnd, case .file(let url)? = clip, other.currentItem == nil else { return }
        let item = AVPlayerItem(url: url)
        item.forwardPlaybackEndTime = CMTime(seconds: turnEnd, preferredTimescale: 600)
        other.replaceCurrentItem(with: item)
        followTurns(of: other, item, turnEnd)
    }

    private func nextTurn(after player: AVPlayer) {
        // Its end comes too, after the other one has taken over.
        guard player === front, wantsPlaying, let turnEnd else { return }
        prepareOther()
        let next = otherIsFront ? self.player : other
        guard next.currentItem?.status == .readyToPlay else {
            // Not there (or the phone has no second decoder free): this one starts again itself.
            if player.currentTime().seconds >= turnEnd - 0.05 {
                player.seek(to: .zero)
                player.play()
            }
            return
        }
        let (rising, under) = otherIsFront ? (playerLayer, otherLayer) : (otherLayer, playerLayer)
        otherIsFront.toggle()
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        under.zPosition = 0
        rising.zPosition = 1
        rising.opacity = 1
        CATransaction.commit()
        let fade = CABasicAnimation(keyPath: "opacity")
        fade.fromValue = 0
        fade.toValue = 1
        fade.duration = min(Self.turnFade, turnEnd / 4)
        rising.add(fade, forKey: "turn")
        next.play()
        fadeTask?.cancel()
        fadeTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(fade.duration + 0.1))
            guard let self, !Task.isCancelled else { return }
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            under.opacity = 0
            CATransaction.commit()
            // Back at its start, its first picture decoded for the next turn.
            player.pause()
            _ = await player.seek(to: .zero, toleranceBefore: .zero, toleranceAfter: .zero)
        }
    }

    private func endTurns() {
        fadeTask?.cancel()
        fadeTask = nil
        for (player, token) in turnObservers { player.removeTimeObserver(token) }
        turnObservers = []
        for observer in endObservers { NotificationCenter.default.removeObserver(observer) }
        endObservers = []
        turnEnd = nil
        otherIsFront = false
        player.pause()
        // As the looper of a streamed clip needs it.
        player.actionAtItemEnd = .advance
        other.pause()
        other.replaceCurrentItem(with: nil)
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        playerLayer.removeAnimation(forKey: "turn")
        otherLayer.removeAnimation(forKey: "turn")
        (playerLayer.opacity, otherLayer.opacity) = (1, 0)
        (playerLayer.zPosition, otherLayer.zPosition) = (0, 1)
        CATransaction.commit()
    }

    /// Called on every SwiftUI update of the screen: acts only when the wish changes or the loop really stopped.
    func setPlaying(_ playing: Bool) {
        let changed = playing != wantsPlaying
        wantsPlaying = playing
        if playing {
            if changed || front.rate == 0 { resume() }
        } else {
            watchTask?.cancel()
            watchTask = nil
            player.pause()
            other.pause()
        }
    }

    /// Once a second while the loop plays on screen and the app is in front: four seconds without its time moving (a
    /// loop jumping back to its start counts as moving) is a stall. The loop is loaded again, twice at most; after that
    /// the screen drops it and the cover comes back.
    private func watch() {
        watchTask?.cancel()
        watchTask = Task { [weak self] in
            var last = -1.0
            var still = 0
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(1))
                guard let self, !Task.isCancelled else { return }
                // Not watched while paused or in the background (`resume` starts it again on the way back).
                guard self.wantsPlaying, UIApplication.shared.applicationState == .active else {
                    self.watchTask = nil
                    return
                }
                guard self.displayed, self.window != nil else {
                    still = 0
                    last = -1
                    continue
                }
                let now = self.front.currentTime().seconds
                if now.isFinite, abs(now - last) > 0.05 {
                    last = now
                    still = 0
                    // Half a minute of moving: earlier stalls are forgiven.
                    if let since = self.movingSince {
                        if self.stalls > 0, Date().timeIntervalSince(since) > 30 { self.stalls = 0 }
                    } else {
                        self.movingSince = Date()
                    }
                    continue
                }
                self.movingSince = nil
                still += 1
                // A reload buffers from scratch: it gets longer before it counts as stuck again.
                guard still >= (self.stalls == 0 ? 4 : 10) else { continue }
                still = 0
                last = -1
                self.stalled()
            }
        }
    }

    private func stalled() {
        guard let clip else { return }
        if stalls < 2 {
            stalls += 1
            diag("canvas", "loop stalled, loading it again")
            load(clip)
        } else {
            diag("canvas", "loop stalled for good, dropping it")
            watchTask?.cancel()
            watchTask = nil
            onStuck()
        }
    }

    func unload() {
        watchTask?.cancel()
        watchTask = nil
        letterboxTask?.cancel()
        lengthTask?.cancel()
        readyObservation = nil
        statusObservation = nil
        looper?.disableLooping()
        looper = nil
        endTurns()
        player.removeAllItems()
    }
}
