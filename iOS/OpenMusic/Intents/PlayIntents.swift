import AppIntents
import OpenMusicCore

// Actions that start music. They run in the background: Songless doesn't come up, and Siri says what plays.

/// "Play music in Songless": asks what to hear and plays the best match.
struct PlaySongsIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Play Music"
    static let description = IntentDescription("Plays a song, an artist, an album or a playlist by name. Left empty, Siri asks what you want to hear.")
    static var parameterSummary: some ParameterSummary { Summary("Play \(\.$wanted)") }

    @Parameter(title: "What to Play") var wanted: String?

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        guard let wanted, let request = MusicRequest(wanted, spoken: true) else {
            throw $wanted.needsValueError(Siri.dialog(String(localized: "What would you like to hear?", bundle: .app)))
        }
        return .result(dialog: await Siri.play { await $0.play(request) })
    }
}

/// "Play Road Trip in Songless", with the names Siri learned (`SiriSources.choices`).
struct PlayChoiceIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Play Playlist, Artist or Song"
    static let description = IntentDescription("Plays one of your Songless playlists, or an artist or song you play often.")
    static var parameterSummary: some ParameterSummary { Summary("Play \(\.$choice)") }

    @Parameter(title: "Playlist, Artist or Song") var choice: SiriChoice

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        .result(dialog: await Siri.play { _ in await SiriSources.play(choice) })
    }
}

struct PlayPlaylistIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Play Songless Playlist"
    static let description = IntentDescription("Plays one of your Songless playlists.")
    static var parameterSummary: some ParameterSummary { Summary("Play \(\.$playlist)") { \.$shuffled } }

    @Parameter(title: "Playlist") var playlist: SiriPlaylist
    @Parameter(title: "Shuffle", default: false) var shuffled: Bool

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        .result(dialog: await Siri.play { _ in await SiriSources.play(playlist: playlist.id, shuffled: shuffled) })
    }
}

struct PlayLikedIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Play Liked Songs"
    static let description = IntentDescription("Plays the liked songs of all your services.")
    static var parameterSummary: some ParameterSummary { Summary("Play liked songs") { \.$shuffled } }

    @Parameter(title: "Shuffle", default: true) var shuffled: Bool

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        .result(dialog: await Siri.play { await $0.playLiked(shuffled: shuffled) })
    }
}

struct PlayDownloadsIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Play Downloads"
    static let description = IntentDescription("Plays everything you downloaded. Works without a connection.")
    static var parameterSummary: some ParameterSummary { Summary("Play downloads") { \.$shuffled } }

    @Parameter(title: "Shuffle", default: true) var shuffled: Bool

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        .result(dialog: await Siri.play { $0.playDownloads(shuffled: shuffled) })
    }
}

struct ResumeIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Continue Playing"
    static let description = IntentDescription("Goes on where you stopped. With nothing in the queue, plays your liked songs or downloads.")

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        .result(dialog: await Siri.play { await $0.playAnything() })
    }
}

struct StartRadioIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Start Radio"
    static let description = IntentDescription("Plays songs like the one that's playing.")

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        .result(dialog: await Siri.play { await $0.run(.radio) })
    }
}

/// What the actions share.
@MainActor
enum Siri {
    static func dialog(_ text: String) -> IntentDialog { IntentDialog(stringLiteral: text) }

    /// Runs a songless:// command and says what it did.
    static func run(_ command: SonglessCommand) async -> IntentDialog {
        await AppModel.shared.readyToPlay()
        return said(await AppModel.shared.run(command))
    }

    /// Starts music, waits until it sounds (iOS would put the app to sleep before that) and says what plays.
    static func play(_ start: (AppModel) async -> AppModel.CommandAnswer?) async -> IntentDialog {
        let model = AppModel.shared
        await model.readyToPlay()
        let answer = await start(model)
        guard answer?.worked != false else { return said(answer) }
        // It sounds on another device.
        if model.hub?.playsThere == true { return said(answer) }
        await waitForSound()
        // Chosen, but it doesn't play: why.
        if model.player.state == .failed || model.player.isWaitingForConnection, let error = model.player.lastError, !error.isEmpty {
            return dialog(error)
        }
        return said(answer)
    }

    private static func said(_ answer: AppModel.CommandAnswer?) -> IntentDialog {
        dialog(answer?.text ?? String(localized: "Done", bundle: .app))
    }

    static func waitForSound() async {
        let model = AppModel.shared
        let began = ContinuousClock.now
        var wait = SoundWait()
        while !Task.isCancelled {
            // Nothing comes before the network does.
            if model.player.isWaitingForConnection, !model.downloads.isOnline { return }
            let sound: SoundWait.Sound = switch model.player.state {
            case .playing: .plays
            case .loading, .buffering: .loads
            case .idle, .paused, .ended, .failed: .quiet
            }
            if wait.isOver(sound, after: (ContinuousClock.now - began) / .seconds(1)) { return }
            try? await Task.sleep(for: .milliseconds(200))
        }
    }
}
