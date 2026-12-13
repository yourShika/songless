import AVFoundation
import OpenMusicCore
import SwiftUI
import UIKit

/// "Keep Screen On While Playing": while music plays with Songless in front, the screen stays on for the chosen
/// minutes after the last touch, then dims, and a minute later the phone's own Auto-Lock takes over and turns it
/// off. Any touch brings the brightness back and starts the minutes again. `always` never dims or lets it lock
/// while music plays. With Now Playing open the listener is watching (lyrics, Canvas) without touching: then the
/// screen stays on as with `always`, whatever the minutes.
///
/// The idle timer alone isn't enough: iOS may turn the screen off in spite of it while Low Power Mode or Adaptive Power
/// saves energy (Apple says so in its developer forums), and it can forget it while the property still reads `true`. So
/// it's said again every few seconds (off, then on), and a tiny video keeps the display awake as any playing video does.
@MainActor
final class ScreenKeeper {
    static let shared = ScreenKeeper()
    /// Choices in Settings, in minutes; 0 leaves the screen to Auto-Lock, `always` keeps it on while playing.
    static let always = -1
    static let choices = [0, 5, 10, 15, 30, 60, always]
    /// A song change or a short buffer isn't the music stopping: the screen stays kept this long after it.
    static let pauseGrace: Duration = .seconds(30)
    static let dimmedBrightness: CGFloat = 0.06

    /// The remote display (`RemoteDisplay`) is open and its device plays: the screen stays on, whatever the minutes.
    var showsDisplay = false {
        didSet {
            if showsDisplay { restoreBrightness() }
            // Set again every few seconds while it's on (`RemoteDisplay`).
            if showsDisplay { hold() } else if !active { letGo() }
        }
    }

    private var minutes = 0
    private var watching = false
    private var active = false
    private var lastTouch = Date()
    private var savedBrightness: CGFloat?
    private var loop: Task<Void, Never>?
    private var installed = false
    private var release: Task<Void, Never>?
    private let video = AwakeVideo()

    /// Called whenever the setting, playback or the app's foreground state changes.
    func update(minutes: Int, playing: Bool, foreground: Bool, watching: Bool = false) {
        self.minutes = minutes
        self.watching = watching
        if watching { restoreBrightness() }
        let wanted = minutes != 0 && playing && foreground
        if active, !foreground {
            // Also how it looks when iOS turned the screen off in spite of everything: the log then says under what.
            diag("screen", "left the front \(Int(Date().timeIntervalSince(lastTouch))) s after the last touch, "
                 + "idle timer \(UIApplication.shared.isIdleTimerDisabled ? "off" : "on"), awake video \(video.isPlaying ? "on" : "off"), "
                 + "Low Power Mode \(ProcessInfo.processInfo.isLowPowerModeEnabled ? "on" : "off")")
        }
        if wanted {
            release?.cancel()
            release = nil
        } else if active && minutes != 0 && foreground {
            // Stopped playing while in front: wait a little, the next song is usually just loading.
            guard release == nil else { return }
            release = Task { [weak self] in
                try? await Task.sleep(for: Self.pauseGrace)
                guard !Task.isCancelled, let self else { return }
                self.release = nil
                self.set(active: false)
            }
            return
        } else {
            release?.cancel()
            release = nil
        }
        set(active: wanted)
    }

    private func set(active wanted: Bool) {
        guard wanted != active else { return }
        active = wanted
        diag("screen", wanted ? "keeping the screen on (\(minutes < 0 ? "always" : "\(minutes) min"))" : "back to Auto-Lock")
        if wanted {
            installTouchWatch()
            lastTouch = Date()
            hold()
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
            if !showsDisplay { letGo() }
        }
    }

    /// Off, then on: iOS takes it up anew only when the value changes.
    private func hold() {
        UIApplication.shared.isIdleTimerDisabled = false
        UIApplication.shared.isIdleTimerDisabled = true
        video.play()
    }

    private func letGo() {
        UIApplication.shared.isIdleTimerDisabled = false
        video.stop()
    }

    private func tick() {
        guard active else { return }
        guard minutes > 0, !watching, !showsDisplay else {
            // Always on: something else (a video player, the system) may have handed the screen back to Auto-Lock.
            return hold()
        }
        let idle = Date().timeIntervalSince(lastTouch)
        let limit = TimeInterval(minutes * 60)
        if idle >= limit + 60 {
            // Dimmed for a minute: let Auto-Lock turn the screen off.
            letGo()
        } else {
            hold()
            if idle >= limit, savedBrightness == nil, let screen = currentScreen {
                savedBrightness = screen.brightness
                withScreen { $0.brightness = Self.dimmedBrightness }
            }
        }
    }

    fileprivate func touched() {
        lastTouch = Date()
        guard active else { return }
        restoreBrightness()
        if !UIApplication.shared.isIdleTimerDisabled || !video.isPlaying { hold() }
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

/// A black, silent video of 64 pixels (Awake.mp4, five pictures a second) that loops under the app's content, a point in
/// size. A playing video keeps the display on by itself, also while iOS saves power. It has no sound track, so the music,
/// its audio session and the Lock Screen's player never notice it.
@MainActor
private final class AwakeVideo {
    private var player: AVQueuePlayer?
    private var looper: AVPlayerLooper?
    private var layer: AVPlayerLayer?

    var isPlaying: Bool { (player?.rate ?? 0) > 0 }

    func play() {
        if player == nil || looper?.status == .failed || player?.currentItem?.status == .failed { build() }
        guard let player else { return }
        if layer?.superlayer == nil, let layer, let window = Self.window { window.layer.insertSublayer(layer, at: 0) }
        if player.rate == 0 { player.play() }
    }

    func stop() {
        player?.pause()
        looper?.disableLooping()
        layer?.removeFromSuperlayer()
        (player, looper, layer) = (nil, nil, nil)
    }

    private func build() {
        stop()
        guard let url = Bundle.main.url(forResource: "Awake", withExtension: "mp4") else { return }
        let player = AVQueuePlayer()
        player.isMuted = true
        player.allowsExternalPlayback = false
        player.preventsDisplaySleepDuringVideoPlayback = true
        player.audiovisualBackgroundPlaybackPolicy = .pauses
        let layer = AVPlayerLayer(player: player)
        layer.frame = CGRect(x: 0, y: 0, width: 1, height: 1)
        looper = AVPlayerLooper(player: player, templateItem: AVPlayerItem(url: url))
        (self.player, self.layer) = (player, layer)
    }

    private static var window: UIWindow? {
        let scene = UIApplication.shared.connectedScenes.first { $0.activationState == .foregroundActive } as? UIWindowScene
        return scene?.keyWindow ?? scene?.windows.first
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
