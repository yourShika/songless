import AppIntents
import Foundation

/// The Control Center buttons' one action (`SonglessControls.swift` in the widget): a songless:// command such as like,
/// sleep or yourmix. Built into the app and the widget; iOS opens Songless and runs it there (`ControlCenterCommands`).
struct ControlCenterIntent: AppIntent {
    static let title: LocalizedStringResource = "Songless Command"
    static let openAppWhenRun = true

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

/// What the app does with a Control Center command; the widget, which only shows the buttons, leaves it empty.
enum ControlCenterCommands {
    @MainActor static var run: ((String) async -> Void)?
}
