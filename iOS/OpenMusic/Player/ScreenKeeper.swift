import OpenMusicCore
import SwiftUI
import UIKit

/// "Keep Screen On While Playing": while music plays with OpenMusic in front, the screen stays on for the chosen
/// minutes after the last touch, then dims, and a minute later the phone's own Auto-Lock takes over and turns it
/// off. Any touch brings the brightness back and starts the minutes again.
@MainActor
final class ScreenKeeper {
    static let shared = ScreenKeeper()
    /// Choices in Settings, in minutes; 0 leaves the screen to Auto-Lock.
    static let choices = [0, 5, 10, 15, 30, 60]
    static let dimmedBrightness: CGFloat = 0.06

    private var minutes = 0
    private var active = false
    private var lastTouch = Date()
    private var savedBrightness: CGFloat?
    private var loop: Task<Void, Never>?
    private var installed = false

    /// Called whenever the setting, playback or the app's foreground state changes.
    func update(minutes: Int, playing: Bool, foreground: Bool) {
        self.minutes = minutes
        let wanted = minutes > 0 && playing && foreground
        guard wanted != active else { return }
        active = wanted
        if wanted {
            installTouchWatch()
            lastTouch = Date()
            UIApplication.shared.isIdleTimerDisabled = true
            loop = Task { [weak self] in
                while !Task.isCancelled {
                    try? await Task.sleep(for: .seconds(5))
                    self?.tick()
                }
            }
        } else {
            loop?.cancel()
            loop = nil
            restoreBrightness()
            UIApplication.shared.isIdleTimerDisabled = false
        }
    }

    private func tick() {
        guard active else { return }
        let idle = Date().timeIntervalSince(lastTouch)
        let limit = TimeInterval(minutes * 60)
        if idle >= limit + 60 {
            // Dimmed for a minute: let Auto-Lock turn the screen off.
            UIApplication.shared.isIdleTimerDisabled = false
        } else if idle >= limit, savedBrightness == nil, let screen = currentScreen {
            savedBrightness = screen.brightness
            withScreen { $0.brightness = Self.dimmedBrightness }
        }
    }

    fileprivate func touched() {
        lastTouch = Date()
        guard active else { return }
        restoreBrightness()
        UIApplication.shared.isIdleTimerDisabled = true
    }

    private func restoreBrightness() {
        guard let saved = savedBrightness else { return }
        savedBrightness = nil
        withScreen { $0.brightness = saved }
    }

    private var currentScreen: UIScreen? {
        (UIApplication.shared.connectedScenes.first { $0.activationState == .foregroundActive } as? UIWindowScene)?.screen
    }

    private func withScreen(_ body: (UIScreen) -> Void) {
        if let screen = currentScreen { body(screen) }
    }

    /// A recognizer on every window that notes each touch and lets it through untouched.
    private func installTouchWatch() {
        guard !installed else { return }
        let windows = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }.flatMap(\.windows)
        guard !windows.isEmpty else { return }
        installed = true
        for window in windows {
            window.addGestureRecognizer(TouchWatch { [weak self] in self?.touched() })
        }
    }
}

/// Sees every touch that starts in its window, never claims it.
private final class TouchWatch: UIGestureRecognizer, UIGestureRecognizerDelegate {
    private let onTouch: () -> Void

    init(onTouch: @escaping () -> Void) {
        self.onTouch = onTouch
        super.init(target: nil, action: nil)
        cancelsTouchesInView = false
        delaysTouchesBegan = false
        delaysTouchesEnded = false
        delegate = self
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent) {
        onTouch()
        state = .failed
    }

    func gestureRecognizer(_ g: UIGestureRecognizer, shouldRecognizeSimultaneouslyWith other: UIGestureRecognizer) -> Bool { true }
}
