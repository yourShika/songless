import SwiftUI
import WidgetKit

/// Control Center buttons (also for the Lock Screen and the Action button): Like, Sleep Timer and Your Mix. Each runs its
/// songless:// command in the app without opening it, also with the iPhone locked (`ControlCenterIntent`, built into both).
struct LikeControl: ControlWidget {
    var body: some ControlWidgetConfiguration {
        StaticControlConfiguration(kind: "dev.openmusic.songless.control.like") {
            ControlWidgetButton(action: ControlCenterIntent(command: "like")) { Label("Like", systemImage: "heart") }
        }
        .displayName("Like")
        .description("Likes the song that plays.")
    }
}

struct SleepTimerControl: ControlWidget {
    var body: some ControlWidgetConfiguration {
        StaticControlConfiguration(kind: "dev.openmusic.songless.control.sleep") {
            ControlWidgetButton(action: ControlCenterIntent(command: "sleep")) { Label("Sleep Timer", systemImage: "moon.zzz") }
        }
        .displayName("Sleep Timer")
        .description("Starts the sleep timer with the length chosen last.")
    }
}

struct YourMixControl: ControlWidget {
    var body: some ControlWidgetConfiguration {
        StaticControlConfiguration(kind: "dev.openmusic.songless.control.yourmix") {
            ControlWidgetButton(action: ControlCenterIntent(command: "yourmix")) { Label("Your Mix", systemImage: "sparkles") }
        }
        .displayName("Your Mix")
        .description("Plays Your Mix.")
    }
}
