import AppIntents
import OpenMusicCore

// Actions for what already plays, and switches. None of them opens Songless, except Auto Mode.

struct PauseIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Pause"

    @MainActor
    func perform() async throws -> some IntentResult {
        await AppModel.shared.readyToPlay()
        AppModel.shared.player.pause()
        return .result()
    }
}

struct NextSongIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Next Song"

    @MainActor
    func perform() async throws -> some IntentResult {
        await AppModel.shared.readyToPlay()
        AppModel.shared.player.next()
        if AppModel.shared.player.current != nil { await Siri.waitForSound() }
        return .result()
    }
}

struct PreviousSongIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Previous Song"

    @MainActor
    func perform() async throws -> some IntentResult {
        await AppModel.shared.readyToPlay()
        AppModel.shared.player.previous()
        if AppModel.shared.player.current != nil { await Siri.waitForSound() }
        return .result()
    }
}

struct LikeSongIntent: AppIntent {
    static let title: LocalizedStringResource = "Like This Song"
    static let description = IntentDescription("Adds the song that's playing to your liked songs.")

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        let model = AppModel.shared
        await model.readyToPlay()
        guard let track = model.player.current else { return .result(dialog: Siri.dialog(String(localized: "Nothing is playing", bundle: .app))) }
        guard model.canLike(track) else {
            return .result(dialog: Siri.dialog(String(localized: "Sign in to \(track.chosen.provider.displayName) to like its songs.", bundle: .app)))
        }
        // The service has to know it before iOS puts the app to sleep again.
        if !model.isLiked(track), let error = await model.toggleLike(track)?.value {
            return .result(dialog: Siri.dialog(error.localizedDescription))
        }
        return .result(dialog: Siri.dialog(String(localized: "“\(track.displayTitle)” is in your liked songs.", bundle: .app)))
    }
}

struct WhatsPlayingIntent: AppIntent {
    static let title: LocalizedStringResource = "What's Playing"
    static let description = IntentDescription("Says the song that's playing, and hands its title and artist to the next action.")

    @MainActor
    func perform() async throws -> some IntentResult & ReturnsValue<String> & ProvidesDialog {
        let model = AppModel.shared
        await model.readyToPlay()
        guard let track = model.player.current else {
            return .result(value: "", dialog: Siri.dialog(String(localized: "Nothing is playing", bundle: .app)))
        }
        let artists = track.artistLine
        let text = artists.isEmpty ? track.displayTitle : String(localized: "\(track.displayTitle) by \(artists)", bundle: .app)
        return .result(value: artists.isEmpty ? track.displayTitle : "\(track.displayTitle) – \(artists)", dialog: Siri.dialog(text))
    }
}

struct SleepTimerIntent: AppIntent {
    static let title: LocalizedStringResource = "Set Sleep Timer"
    static let description = IntentDescription("Stops the music after some minutes. 0 turns the timer off; left empty, it takes the length you used last.")
    static var parameterSummary: some ParameterSummary { Summary("Stop the music in \(\.$minutes) minutes") }

    @Parameter(title: "Minutes") var minutes: Int?

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        let length: SonglessCommand.Sleep = switch minutes {
        case nil: .lastLength
        case let wanted? where wanted <= 0: .off
        case let wanted?: .minutes(Double(min(wanted, 24 * 60)))
        }
        return .result(dialog: await Siri.run(.sleep(length)))
    }
}

struct TurnOnIntent: AppIntent {
    static let title: LocalizedStringResource = "Turn On"
    static let description = IntentDescription("Turns on Flow, a Private Session, Shuffle, Shuffle & Discover or Repeat.")
    static var parameterSummary: some ParameterSummary { Summary("Turn on \(\.$feature)") }

    @Parameter(title: "Switch") var feature: SiriSwitch

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        let answer = await Siri.run(feature.command(on: true))
        // A Private Session empties the iPhone's search, also in the background.
        if feature == .privateSession { await AppModel.shared.systemSearch.settled() }
        return .result(dialog: answer)
    }
}

struct TurnOffIntent: AppIntent {
    static let title: LocalizedStringResource = "Turn Off"
    static let description = IntentDescription("Turns off Flow, a Private Session, Shuffle, Shuffle & Discover or Repeat.")
    static var parameterSummary: some ParameterSummary { Summary("Turn off \(\.$feature)") }

    @Parameter(title: "Switch") var feature: SiriSwitch

    @MainActor
    func perform() async throws -> some IntentResult & ProvidesDialog {
        .result(dialog: await Siri.run(feature.command(on: false)))
    }
}

struct AutoModeIntent: AppIntent {
    static let title: LocalizedStringResource = "Open Auto Mode"
    static let description = IntentDescription("Opens Songless with the large cover and buttons for the car.")
    static let openAppWhenRun = true

    @MainActor
    func perform() async throws -> some IntentResult {
        await AppModel.shared.readyToPlay()
        _ = AppModel.shared.handle(.autoMode)
        return .result()
    }
}

extension SiriSwitch {
    nonisolated func command(on: Bool) -> SonglessCommand {
        switch self {
        case .flow: .flow(on ? .on : .off)
        case .privateSession: .privateSession(on ? .on : .off, hours: nil)
        case .shuffle: .shuffle(on ? .on : .off)
        case .discover: .shuffle(on ? .discover : .off)
        case .repeatAll: .repeating(on ? .all : .off)
        }
    }
}
