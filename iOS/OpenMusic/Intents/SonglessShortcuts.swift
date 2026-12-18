import AppIntents

/// The sentences Siri knows without setting anything up ("Hey Siri, play music in Songless"). Every one has to name the
/// app; their German and Polish versions are in AppShortcuts.strings (one for each English one, so a language with more
/// ways to say it needs more English ones). iOS takes ten of these at most. After a change here run
/// `python3 scripts/app-intents.py`.
nonisolated struct SonglessShortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(
            intent: PlaySongsIntent(),
            phrases: [
                "Play music in \(.applicationName)",
                "Play music on \(.applicationName)",
                "Play something in \(.applicationName)",
                "Play something on \(.applicationName)",
                "Can you play something on \(.applicationName)",
                "Play a song in \(.applicationName)",
                "Play a song on \(.applicationName)",
                "Find music in \(.applicationName)",
            ],
            shortTitle: "Play Music",
            systemImageName: "play.fill"
        )
        AppShortcut(
            intent: PlayChoiceIntent(),
            phrases: [
                "Play \(\.$choice) in \(.applicationName)",
                "Play \(\.$choice) on \(.applicationName)",
                "Play \(\.$choice) with \(.applicationName)",
                "Can you play \(\.$choice) on \(.applicationName)",
                "Start \(\.$choice) in \(.applicationName)",
                "Play music by \(\.$choice) in \(.applicationName)",
                "Play the playlist \(\.$choice) in \(.applicationName)",
            ],
            shortTitle: "Play by Name",
            systemImageName: "music.note.list"
        )
        AppShortcut(
            intent: PlayLikedIntent(),
            phrases: [
                "Play my liked songs in \(.applicationName)",
                "Play my liked songs on \(.applicationName)",
                "Play my favorites in \(.applicationName)",
                "Play my favorites on \(.applicationName)",
            ],
            shortTitle: "Liked Songs",
            systemImageName: "heart.fill"
        )
        AppShortcut(
            intent: PlayDownloadsIntent(),
            phrases: [
                "Play my downloads in \(.applicationName)",
                "Play my downloads on \(.applicationName)",
                "Shuffle my downloads in \(.applicationName)",
                "Shuffle my downloads on \(.applicationName)",
            ],
            shortTitle: "Downloads",
            systemImageName: "arrow.down.circle.fill"
        )
        AppShortcut(
            intent: ResumeIntent(),
            phrases: [
                "Continue in \(.applicationName)",
                "Continue playing in \(.applicationName)",
                "Continue the music in \(.applicationName)",
                "Resume \(.applicationName)",
            ],
            shortTitle: "Continue Playing",
            systemImageName: "playpause.fill"
        )
        AppShortcut(
            intent: LikeSongIntent(),
            phrases: [
                "Like this song in \(.applicationName)",
                "Like this song on \(.applicationName)",
                "I like this song in \(.applicationName)",
            ],
            shortTitle: "Like This Song",
            systemImageName: "heart"
        )
        AppShortcut(
            intent: SleepTimerIntent(),
            phrases: [
                "Set the sleep timer in \(.applicationName)",
                "Start the sleep timer in \(.applicationName)",
                "Sleep timer in \(.applicationName)",
            ],
            shortTitle: "Sleep Timer",
            systemImageName: "moon.zzz.fill"
        )
        AppShortcut(
            intent: WhatsPlayingIntent(),
            phrases: [
                "What's playing in \(.applicationName)",
                "What's playing on \(.applicationName)",
                "Which song is playing in \(.applicationName)",
            ],
            shortTitle: "What's Playing",
            systemImageName: "waveform"
        )
        AppShortcut(
            intent: TurnOnIntent(),
            phrases: [
                "Turn on \(\.$feature) in \(.applicationName)",
                "Activate \(\.$feature) in \(.applicationName)",
            ],
            shortTitle: "Turn On",
            systemImageName: "switch.2"
        )
        AppShortcut(
            intent: TurnOffIntent(),
            phrases: [
                "Turn off \(\.$feature) in \(.applicationName)",
                "Deactivate \(\.$feature) in \(.applicationName)",
            ],
            shortTitle: "Turn Off",
            systemImageName: "power"
        )
    }
}

/// Every action. iOS looks them up by name in the app, and the release build leaves out what no code mentions, so an
/// action that isn't in a sentence above would be missing there (`SystemSearch.tellSiri` uses the list).
enum SiriActions {
    static let all: [any AppIntent.Type] = [
        PlaySongsIntent.self, PlayChoiceIntent.self, PlayPlaylistIntent.self, PlayLikedIntent.self, PlayDownloadsIntent.self,
        ResumeIntent.self, StartRadioIntent.self, PauseIntent.self, NextSongIntent.self, PreviousSongIntent.self,
        LikeSongIntent.self, WhatsPlayingIntent.self, SleepTimerIntent.self, TurnOnIntent.self, TurnOffIntent.self,
        AutoModeIntent.self, ControlCenterIntent.self,
    ]
}
