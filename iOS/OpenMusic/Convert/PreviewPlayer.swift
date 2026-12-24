import AVFoundation
import Observation
import OpenMusicCore
import SoundCloudKit
import YouTubeMusicKit

/// Plays a 15-second snippet of a song, from about 30 % in, so a match can be checked by ear.
///
/// A player of its own (an `AVPlayer` beside the engines), fed by the same stream resolvers the app plays with, so a
/// preview never touches the queue, the lock screen or a crossfade. While it plays the main player is paused; once
/// previews stop (a short pause after the last one, or leaving the sheet) it resumes, if it was playing before.
/// Spotify's audio only plays in the Spotify app, so a Spotify song previews from its YouTube Music match; so does a
/// SoundCloud song SoundCloud can't play here (DRM-protected, blocked, a Go+ preview).
@MainActor
@Observable
final class PreviewPlayer {
    static let length: TimeInterval = 15

    /// The track id previewing now, or loading.
    private(set) var playing: String?
    private(set) var loading: String?
    /// When the current snippet started, for its progress ring.
    private(set) var startedAt: Date?
    /// Songs whose preview couldn't be found or played.
    private(set) var failed: Set<String> = []
    /// Songs that previewed from their YouTube Music match.
    private(set) var fromYouTube: Set<String> = []

    @ObservationIgnored private let model: AppModel
    @ObservationIgnored private let player = AVPlayer()
    @ObservationIgnored private var task: Task<Void, Never>?
    @ObservationIgnored private var resumeTask: Task<Void, Never>?
    /// The main player was playing when the first preview started.
    @ObservationIgnored private var pausedMain = false
    /// The music comes back only with `close()`, not after each snippet (the Recap plays one after another).
    @ObservationIgnored var holdsMain = false

    init(model: AppModel) {
        self.model = model
        player.automaticallyWaitsToMinimizeStalling = true
        player.allowsExternalPlayback = false
    }

    func isActive(_ track: Track) -> Bool { playing == track.id || loading == track.id }

    func toggle(_ track: Track) {
        if isActive(track) { stop(resumeSoon: true) } else { start(track) }
    }

    func start(_ track: Track) {
        task?.cancel()
        resumeTask?.cancel()
        player.pause()
        playing = nil
        startedAt = nil
        loading = track.id
        failed.remove(track.id)
        if model.player.isPlaying {
            model.player.pause()
            pausedMain = true
        }
        task = Task {
            do {
                let (stream, length) = try await resolve(track)
                guard !Task.isCancelled else { return }
                var options: [String: Any] = [:]
                if !stream.httpHeaders.isEmpty { options["AVURLAssetHTTPHeaderFieldsKey"] = stream.httpHeaders }
                let item = AVPlayerItem(asset: AVURLAsset(url: stream.url, options: options))
                item.preferredForwardBufferDuration = 8
                player.replaceCurrentItem(with: item)
                model.playback.audioSession.activate()
                // About 30 % in, where most songs are past the intro; at least a snippet before the end.
                let from = max(0, min(length * 0.3, length - Self.length - 2))
                _ = await player.seek(to: CMTime(seconds: from, preferredTimescale: 600),
                                      toleranceBefore: CMTime(seconds: 0.5, preferredTimescale: 600),
                                      toleranceAfter: CMTime(seconds: 0.5, preferredTimescale: 600))
                guard !Task.isCancelled else { return }
                player.volume = 0
                player.play()
                loading = nil
                playing = track.id
                startedAt = Date()
                diag("convert", "preview \(track.provider.displayName) \(track.title) from \(Int(from)) s")
                await ramp(to: 1, over: 0.4)
                try await Task.sleep(for: .seconds(Self.length - 1))
                await ramp(to: 0, over: 0.6)
                guard !Task.isCancelled else { return }
                stop(resumeSoon: true)
            } catch is CancellationError {
            } catch {
                guard !Task.isCancelled else { return }
                diag("convert", "no preview for \(track.title): \(error.localizedDescription)")
                failed.insert(track.id)
                loading = nil
                scheduleResume()
            }
        }
    }

    /// Stops the preview. `resumeSoon`: the main player picks up after a moment unless another preview starts.
    func stop(resumeSoon: Bool) {
        task?.cancel()
        task = nil
        player.pause()
        player.replaceCurrentItem(with: nil)
        playing = nil
        loading = nil
        startedAt = nil
        if resumeSoon { scheduleResume() } else { resumeMain() }
    }

    /// Leaving the sheet: stop now and give the music back.
    func close() {
        resumeTask?.cancel()
        stop(resumeSoon: false)
    }

    /// Something else plays now: stop without giving the music back.
    func release() {
        pausedMain = false
        stop(resumeSoon: false)
    }

    private func scheduleResume() {
        resumeTask?.cancel()
        guard pausedMain, !holdsMain else { return }
        resumeTask = Task {
            try? await Task.sleep(for: .seconds(1.5))
            guard !Task.isCancelled, playing == nil, loading == nil else { return }
            resumeMain()
        }
    }

    private func resumeMain() {
        resumeTask?.cancel()
        guard pausedMain else { return }
        pausedMain = false
        if !model.player.isPlaying { model.player.resume() }
    }

    private func ramp(to target: Float, over seconds: Double) async {
        let start = player.volume
        let steps = 12
        for i in 1...steps {
            try? await Task.sleep(for: .seconds(seconds / Double(steps)))
            if Task.isCancelled { return }
            player.volume = start + (target - start) * Float(i) / Float(steps)
        }
    }

    /// The stream to preview and the song's length. A downloaded song plays from the phone.
    private func resolve(_ track: Track) async throws -> (PlayableStream, TimeInterval) {
        if let local = DownloadStore.shared.playableStream(for: track) {
            return (local, local.duration ?? track.duration ?? 60)
        }
        switch track.provider {
        case .youtubeMusic:
            guard let youtube = model.provider(.youtubeMusic) as? YouTubeMusicProvider else { throw ProviderError.notFound }
            let stream = try await youtube.streamResolver.resolveStream(for: track)
            return (stream, stream.duration ?? track.duration ?? 60)
        case .soundcloud:
            guard let soundcloud = model.provider(.soundcloud) as? SoundCloudProvider else { throw ProviderError.notFound }
            if SoundCloudUnavailable.known(for: track) == nil {
                do {
                    let stream = try await soundcloud.streamResolver.resolveStream(for: track)
                    return (stream, stream.duration ?? track.duration ?? 60)
                } catch where !AppModel.soundCloudNeedsStandIn(track, error) {
                    throw error
                } catch {}
            }
            return try await youtubeCopy(of: track)
        case .spotify:
            // Spotify plays only in the Spotify app: the same song from YouTube Music stands in.
            return try await youtubeCopy(of: track)
        case .local:
            // The file, or its match while the file isn't here.
            if let file = model.own.file(of: track) { return (PlayableStream(url: file.url, duration: file.seconds), file.seconds) }
            guard let match = model.sharedMatch(of: track) else { throw ProviderError.unplayable(String(localized: "File not found.", bundle: .app)) }
            return try await resolve(match)
        }
    }

    /// The song's YouTube Music match, for a song its own service can't preview.
    private func youtubeCopy(of track: Track) async throws -> (PlayableStream, TimeInterval) {
        guard let youtube = model.provider(.youtubeMusic) as? YouTubeMusicProvider,
              let stand = await youtube.matchSong(track) else {
            throw ProviderError.unplayable(String(localized: "No YouTube Music copy of this song was found.", bundle: .app))
        }
        let stream = try await youtube.streamResolver.resolveStream(for: stand)
        fromYouTube.insert(track.id)
        return (stream, stream.duration ?? stand.duration ?? 60)
    }
}
