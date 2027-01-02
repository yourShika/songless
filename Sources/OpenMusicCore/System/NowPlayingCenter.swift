#if os(macOS)
import AppKit
public typealias NowPlayingImage = NSImage
#else
import UIKit
public typealias NowPlayingImage = UIImage
#endif
import Foundation
import MediaPlayer

/// Publishes the current track to Control Center / the menu bar Now Playing widget and routes media keys,
/// AirPods and Touch Bar commands to the `PlayerController`.
///
/// Updates happen on track, state and seek changes only; the system extrapolates elapsed time from the rate,
/// so there is no per-tick work.
@MainActor
public final class NowPlayingCenter {
    private weak var player: PlayerController?
    private let infoCenter: MPNowPlayingInfoCenter
    private let commandCenter: MPRemoteCommandCenter
    private var handlerID: UUID?
    private var commandTargets: [(MPRemoteCommand, Any)] = []
    private var artworkTask: Task<Void, Never>?
    private var artworkTrackID: String?
    private var artworkCache: [URL: MPMediaItemArtwork] = [:]
    private var artworkOrder: [URL] = []
    private static let artworkCacheLimit = 24

    /// Shown as the heart in Control Center when set. Called with the current track.
    public var onLike: (@MainActor (Track) -> Void)? { didSet { updateFeedbackCommands() } }
    /// Don't Suggest Again beside it when set. Called with the current track.
    public var onDislike: (@MainActor (Track) -> Void)? { didSet { updateFeedbackCommands() } }
    /// Runs before a transport command (play, pause, next, previous, a seek) from the media keys, Control Center or a
    /// headset: the app's chance to treat it as the listener's newest playback choice.
    public var willRunTransportCommand: (@MainActor () -> Void)?
    /// Whether the current track is liked; drives the like command's active state.
    public var isCurrentTrackLiked = false { didSet { commandCenter.likeCommand.isActive = isCurrentTrackLiked } }
    /// Whether the current track isn't to be suggested again; drives the dislike command's active state.
    public var isCurrentTrackBlocked = false { didSet { commandCenter.dislikeCommand.isActive = isCurrentTrackBlocked } }
    /// The lyrics line sung now, shown in the artist's place (the artist moves to the album's): the lock screen, the
    /// Dynamic Island and a car's display then follow the song. Nil shows the artist.
    public var lyricLine: (@MainActor (Track, TimeInterval) -> String?)?
    /// The cover as the app shows it, from its own store first (a downloaded song's saved cover, offline too), then
    /// from the network with its other sizes and new tries. Nil: it is fetched here (audit 2026-12-20, BUG-33).
    public var artworkLoader: (@MainActor (Track) async -> NowPlayingArtworkImage?)?

    /// What another device plays, shown in place of this device's own song, with the buttons sent to `onElsewhereCommand`.
    /// Only seen while `AudioSessionController.setElsewhere` holds the sound: iOS shows the app that plays.
    public var elsewhere: Elsewhere? {
        didSet { if elsewhere != oldValue { publish(includeArtwork: elsewhere?.track.id != oldValue?.track.id) } }
    }
    public var onElsewhereCommand: (@MainActor (TransportCommand) -> Void)?

    public struct Elsewhere: Equatable, Sendable {
        public var track: Track
        /// The device's name, beside the artist.
        public var device: String
        public var isPlaying: Bool
        public var rate: Double
        /// Where the song was at `date`.
        public var position: TimeInterval
        public var date: Date

        public init(track: Track, device: String, isPlaying: Bool, rate: Double = 1, position: TimeInterval, date: Date = Date()) {
            (self.track, self.device, self.isPlaying, self.rate, self.position, self.date) = (track, device, isPlaying, rate, position, date)
        }

        public func elapsed(at now: Date = Date()) -> TimeInterval { position + (isPlaying ? max(0, now.timeIntervalSince(date)) * rate : 0) }
    }

    public enum TransportCommand: Equatable, Sendable {
        case play, pause, toggle, next, previous
        case seek(TimeInterval)
    }

    /// The cover behind an address only this device knows (`OwnCover`): one of the listener's own files. Nil when there is none;
    /// its match's picture then comes from the web.
    public static var localArtwork: (@MainActor (URL) async -> NowPlayingImage?)?

    public init(player: PlayerController, infoCenter: MPNowPlayingInfoCenter = .default(), commandCenter: MPRemoteCommandCenter = .shared()) {
        self.player = player
        self.infoCenter = infoCenter
        self.commandCenter = commandCenter
    }

    public func start() {
        guard handlerID == nil, let player else { return }
        handlerID = player.addChangeHandler { [weak self] change in
            self?.playerChanged(change)
        }
        registerCommands()
        publish(includeArtwork: true)
    }

    public func stop() {
        if let handlerID { player?.removeChangeHandler(handlerID) }
        handlerID = nil
        for (command, target) in commandTargets { command.removeTarget(target) }
        commandTargets = []
        artworkTask?.cancel()
        infoCenter.nowPlayingInfo = nil
        setPlaybackState(.stopped)
    }

    // MARK: Info

    private func playerChanged(_ change: PlayerChange) {
        switch change {
        case .track: publish(includeArtwork: true)
        case .state, .timing: publish(includeArtwork: false)
        case .queue: updateTransportAvailability()
        }
    }

    /// The song shown: the other device's, unless this one plays itself.
    private var shownElsewhere: Elsewhere? { player?.isPlaying == true ? nil : elsewhere }

    private func publish(includeArtwork: Bool) {
        if let elsewhere = shownElsewhere {
            var info = Self.makeInfo(track: elsewhere.track, elapsed: elsewhere.elapsed(), duration: elsewhere.track.duration,
                                     isPlaying: elsewhere.isPlaying, rate: elsewhere.rate, queueIndex: nil, queueCount: 0)
            info[MPMediaItemPropertyArtist] = [elsewhere.track.artistLine, elsewhere.device].filter { !$0.isEmpty }.joined(separator: " · ")
            addArtwork(to: &info, for: elsewhere.track, load: includeArtwork)
            infoCenter.nowPlayingInfo = info
            setPlaybackState(elsewhere.isPlaying ? .playing : .paused)
            updateTransportAvailability()
            return
        }
        guard let player, let track = player.current else {
            infoCenter.nowPlayingInfo = nil
            setPlaybackState(.stopped)
            updateTransportAvailability()
            return
        }
        var info = Self.makeInfo(
            track: track,
            elapsed: player.currentTime,
            duration: player.duration,
            isPlaying: player.state == .playing,
            // (As it plays: after a transition a song may keep the tempo it came in at for a while.)
            rate: player.heardRate,
            queueIndex: player.currentIndex,
            queueCount: player.queue.count
        )
        if let line = lyricLine?(track, player.currentTime) {
            info[MPMediaItemPropertyAlbumTitle] = track.artistLine
            info[MPMediaItemPropertyArtist] = line
        }
        if player.isWaitingForConnection { info[MPMediaItemPropertyArtist] = String(localized: "Waiting for connection", bundle: .app) }
        addArtwork(to: &info, for: track, load: includeArtwork)
        infoCenter.nowPlayingInfo = info
        setPlaybackState(Self.playbackState(for: player.state))
        updateTransportAvailability()
    }

    private func addArtwork(to info: inout [String: Any], for track: Track, load: Bool) {
        guard let url = track.artwork?.url(minPixels: 600) else { return }
        if let cached = artworkCache[url] ?? Self.webCover(track, instead: url).flatMap({ artworkCache[$0] }) {
            info[MPMediaItemPropertyArtwork] = cached
        } else if load || artworkTrackID != track.id {
            loadArtwork(url, for: track)
        } else if let existing = infoCenter.nowPlayingInfo?[MPMediaItemPropertyArtwork] {
            info[MPMediaItemPropertyArtwork] = existing
        }
    }

    /// The `nowPlayingInfo` dictionary for a track, without artwork.
    static func makeInfo(track: Track, elapsed: TimeInterval, duration: TimeInterval?, isPlaying: Bool, rate: Double = 1, queueIndex: Int?, queueCount: Int) -> [String: Any] {
        var info: [String: Any] = [
            MPMediaItemPropertyTitle: shownTitle(track),
            MPMediaItemPropertyArtist: track.artistLine,
            MPNowPlayingInfoPropertyElapsedPlaybackTime: elapsed,
            MPNowPlayingInfoPropertyPlaybackRate: isPlaying ? rate : 0.0,
            MPNowPlayingInfoPropertyDefaultPlaybackRate: rate,
            MPNowPlayingInfoPropertyMediaType: MPNowPlayingInfoMediaType.audio.rawValue,
            MPNowPlayingInfoPropertyExternalContentIdentifier: track.id,
        ]
        if let album = track.album?.title { info[MPMediaItemPropertyAlbumTitle] = album }
        if let duration = duration ?? track.duration { info[MPMediaItemPropertyPlaybackDuration] = duration }
        if let number = track.trackNumber { info[MPMediaItemPropertyAlbumTrackNumber] = number }
        if let queueIndex {
            info[MPNowPlayingInfoPropertyPlaybackQueueIndex] = queueIndex
            info[MPNowPlayingInfoPropertyPlaybackQueueCount] = queueCount
        }
        return info
    }

    /// The title on the Lock Screen and in Control Center: on iPhone without upload noise while Clean Up Song Titles is
    /// on (`Track.displayTitle`); the Mac has no such setting and shows the service's title.
    static func shownTitle(_ track: Track) -> String {
        #if os(iOS)
        return track.displayTitle
        #else
        return track.title
        #endif
    }

    /// Publishes the current track again, for a change that alters what it shows (Clean Up Song Titles).
    public func republish() {
        guard handlerID != nil else { return }
        publish(includeArtwork: false)
    }

    /// `MPNowPlayingInfoCenter.playbackState` drives the menu bar widget on macOS. iOS reads the playback
    /// rate in `nowPlayingInfo` instead, and the property doesn't exist there.
    private func setPlaybackState(_ state: MPNowPlayingPlaybackState) {
        #if os(macOS)
        infoCenter.playbackState = state
        #endif
    }

    /// What was last published, for the in-app self-test (iOS has no readable `playbackState`).
    public var publishedInfo: [String: Any]? { infoCenter.nowPlayingInfo }

    static func playbackState(for state: PlaybackState) -> MPNowPlayingPlaybackState {
        switch state {
        case .playing, .buffering, .loading: .playing
        case .paused, .failed: .paused
        case .idle, .ended: .stopped
        }
    }

    private func loadArtwork(_ url: URL, for track: Track) {
        artworkTask?.cancel()
        let trackID = track.id
        artworkTrackID = trackID
        let loader = artworkLoader
        artworkTask = Task { [weak self] in
            var box: ImageBox?
            // Where the picture came from: a file without one of its own shows its match's, which another match replaces.
            var url = url
            let web = Self.webCover(track, instead: url)
            if OwnCover.song(of: url) != nil, let image = await Self.localArtwork?(url) {
                box = ImageBox(image)
            } else if let loader, let image = await loader(track) {
                box = ImageBox(Self.image(image.cgImage))
                url = web ?? url
            } else if loader == nil, let from = OwnCover.song(of: url) == nil ? url : web, let (data, response) = try? await HTTP.session.data(from: from),
                      // (YouTube sends a gray picture along with its 404.)
                      (response as? HTTPURLResponse).map({ (200..<300).contains($0.statusCode) }) ?? true {
                url = from
                // Decode off the main actor; NSImage(data:) and UIImage(data:) are thread-safe for this.
                box = await Task.detached(priority: .utility) { () -> ImageBox? in
                    NowPlayingImage(data: data).map(ImageBox.init)
                }.value
            }
            guard let self, !Task.isCancelled else { return }
            guard let box else {
                // None this time (offline, a dropped connection): the song's next publish asks again.
                if self.artworkTrackID == trackID { self.artworkTrackID = nil }
                return
            }
            let artwork = Self.artwork(from: box)
            self.cache(artwork, for: url)
            guard (self.shownElsewhere?.track ?? self.player?.current)?.id == trackID, var info = self.infoCenter.nowPlayingInfo else { return }
            info[MPMediaItemPropertyArtwork] = artwork
            self.infoCenter.nowPlayingInfo = info
        }
    }

    /// For one of the listener's own files, whose own cover (`url`) goes first: its match's picture.
    private static func webCover(_ track: Track, instead url: URL) -> URL? {
        OwnCover.song(of: url) == nil ? nil : track.artwork?.webURL(minPixels: 600)
    }

    /// MediaPlayer may call command handlers off the main thread. The handler is built in a nonisolated
    /// context so it carries no main-actor isolation check, then hops to the main actor itself.
    nonisolated private static func handler(_ run: @escaping @MainActor @Sendable (TimeInterval?) -> Bool) -> (MPRemoteCommandEvent) -> MPRemoteCommandHandlerStatus {
        { event in
            let position = (event as? MPChangePlaybackPositionCommandEvent)?.positionTime
            if Thread.isMainThread {
                return MainActor.assumeIsolated { run(position) } ? .success : .commandFailed
            }
            DispatchQueue.main.async { MainActor.assumeIsolated { _ = run(position) } }
            return .success
        }
    }

    private static func image(_ cgImage: CGImage) -> NowPlayingImage {
        #if os(macOS)
        NSImage(cgImage: cgImage, size: .zero)
        #else
        UIImage(cgImage: cgImage)
        #endif
    }

    /// MediaPlayer calls the request handler on its own background queue, so it must not be main-actor
    /// isolated (an isolated closure traps there). `nonisolated` keeps the closure off the main actor.
    nonisolated private static func artwork(from box: ImageBox) -> MPMediaItemArtwork {
        let image = box.image
        let size = image.size
        return MPMediaItemArtwork(boundsSize: size) { @Sendable _ in image }
    }

    private func cache(_ artwork: MPMediaItemArtwork, for url: URL) {
        artworkCache[url] = artwork
        artworkOrder.removeAll { $0 == url }
        artworkOrder.append(url)
        while artworkOrder.count > Self.artworkCacheLimit {
            artworkCache[artworkOrder.removeFirst()] = nil
        }
    }

    // MARK: Commands

    private func registerCommands() {
        guard commandTargets.isEmpty else { return }
        add(commandCenter.playCommand) { _ in .play }
        add(commandCenter.pauseCommand) { _ in .pause }
        add(commandCenter.togglePlayPauseCommand) { _ in .toggle }
        add(commandCenter.nextTrackCommand) { _ in .next }
        add(commandCenter.previousTrackCommand) { _ in .previous }
        add(commandCenter.stopCommand) { _ in .pause }
        add(commandCenter.changePlaybackPositionCommand) { $0.map { .seek($0) } }
        add(commandCenter.likeCommand) { [weak self] player, _ in
            if let track = player.current { self?.onLike?(track) }
        }
        add(commandCenter.dislikeCommand) { [weak self] player, _ in
            if let track = player.current { self?.onDislike?(track) }
        }
        commandCenter.likeCommand.localizedTitle = String(localized: "Love", bundle: .app)
        commandCenter.dislikeCommand.localizedTitle = String(localized: "Don't Suggest Again", bundle: .app)
        updateFeedbackCommands()
        updateTransportAvailability()
    }

    private func add(_ command: MPRemoteCommand, _ asks: @escaping @MainActor (TimeInterval?) -> TransportCommand?) {
        add(command) { [weak self] _, position in
            guard let self, let asked = asks(position) else { return }
            if shownElsewhere != nil { onElsewhereCommand?(asked) } else { runHere(asked) }
        }
    }

    /// Runs a command on this device's own player.
    public func runHere(_ command: TransportCommand) {
        guard let player else { return }
        willRunTransportCommand?()
        switch command {
        case .play: player.resume()
        case .pause: player.pause()
        case .toggle: player.togglePlayPause()
        case .next: player.next()
        case .previous: player.previous()
        case .seek(let position):
            diag("player", String(format: "the lock screen goes to %.1f s", position))
            player.seek(to: position)
        }
    }

    private func add(_ command: MPRemoteCommand, _ action: @escaping @MainActor (PlayerController, TimeInterval?) -> Void) {
        let run: @MainActor @Sendable (TimeInterval?) -> Bool = { [weak self] position in
            guard let self, let player = self.player else { return false }
            action(player, position)
            return true
        }
        let target = command.addTarget(handler: Self.handler(run))
        command.isEnabled = true
        commandTargets.append((command, target))
    }

    private func updateFeedbackCommands() {
        // They mean this device's song.
        commandCenter.likeCommand.isEnabled = onLike != nil && shownElsewhere == nil
        commandCenter.dislikeCommand.isEnabled = onDislike != nil && shownElsewhere == nil
    }

    private func updateTransportAvailability() {
        guard let player, !commandTargets.isEmpty else { return }
        let elsewhere = shownElsewhere
        let hasTrack = elsewhere != nil || player.current != nil
        commandCenter.nextTrackCommand.isEnabled = hasTrack
        commandCenter.previousTrackCommand.isEnabled = hasTrack
        commandCenter.changePlaybackPositionCommand.isEnabled = hasTrack && (elsewhere.map { $0.track.duration } ?? player.duration) != nil
        updateFeedbackCommands()
    }
}

/// NSImage/UIImage isn't Sendable, but this one is never mutated after decoding, and MediaPlayer
/// calls the artwork handler from its own queue.
private final class ImageBox: @unchecked Sendable {
    let image: NowPlayingImage
    init(_ image: NowPlayingImage) { self.image = image }
}

/// A decoded cover for `NowPlayingCenter.artworkLoader`. `CGImage` is immutable, so sharing it across threads is safe.
public struct NowPlayingArtworkImage: @unchecked Sendable {
    public let cgImage: CGImage
    public init(_ cgImage: CGImage) { self.cgImage = cgImage }
}
