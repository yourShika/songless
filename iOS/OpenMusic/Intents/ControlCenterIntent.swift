import AppIntents
import Foundation

/// The one action of the widget's buttons (`SonglessWidget.swift`) and the Control Center buttons
/// (`SonglessControls.swift`): a songless:// command such as toggle, next, like, sleep or yourmix. Built into the app and
/// the widget, which both need it in their index (scripts/app-intents.py, WIDGET_SOURCES). As an audio action iOS runs it
/// in the app, in the background and also with the iPhone locked, without opening Songless (`AppModel.runFromButton`).
struct ControlCenterIntent: AudioPlaybackIntent {
    static let title: LocalizedStringResource = "Songless Command"

    @Parameter(title: "Command") var command: String

    init() {}

    init(command: String) {
        self.command = command
    }

    @MainActor
    func perform() async throws -> some IntentResult {
        await ControlCenterCommands.run?(command)
        return .result()
    }
}

/// What the app does with a button's command; the widget, which only shows the buttons, leaves it empty.
enum ControlCenterCommands {
    @MainActor static var run: ((String) async -> Void)?
}
