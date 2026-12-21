import OpenMusicCore
import SwiftUI
import UIKit

// The Sound Picture: behind a song without a Canvas, lights in the cover's colors that wander and breathe with its beat.
// The beat is the one Flow measured already; nothing listens to the sound. Windows: Controls/SoundPictureView.cs.

/// Settings › Now Playing › Sound Picture. Off until the listener turns it on.
@MainActor
@Observable
final class SoundPictureSetting {
    static let shared = SoundPictureSetting()
    static let key = "nowPlaying.soundPicture"

    var isOn = UserDefaults.standard.bool(forKey: key) { didSet { UserDefaults.standard.set(isOn, forKey: Self.key) } }

    /// After a backup was restored.
    func reload() {
        let stored = UserDefaults.standard.bool(forKey: Self.key)
        if isOn != stored { isOn = stored }
    }
}

struct SoundPictureSettingsSection: View {
    var body: some View {
        @Bindable var setting = SoundPictureSetting.shared
        Section {
            Toggle("Sound Picture", isOn: $setting.isOn)
        } footer: {
            Text("Songs without a Canvas get a moving picture of their own, in the cover's colors. It follows the beat once Flow has measured the song, otherwise the colors just wander.")
        }
    }
}

/// The picture of the song playing here, full screen over the backdrop.
struct SoundPictureLayer: View {
    let track: Track
    let palette: ArtworkPalette
    let isPlaying: Bool
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.scenePhase) private var scenePhase
    @State private var picture = SoundPicture.calm

    var body: some View {
        ZStack {
            SoundPictureLights(picture: picture, colors: lights, runs: isPlaying && scenePhase == .active && !still, still: still,
                               time: { [player = model.player] in (player.currentTime, player.heardRate) })
            // As over a Canvas: the title and the controls stay readable.
            LinearGradient(stops: [
                .init(color: .black.opacity(0.1), location: 0),
                .init(color: .black.opacity(0), location: 0.3),
                .init(color: .black.opacity(0.45), location: 0.66),
                .init(color: .black.opacity(0.7), location: 1),
            ], startPoint: .top, endPoint: .bottom)
        }
        .ignoresSafeArea()
        .allowsHitTesting(false)
        .accessibilityHidden(true)
        .task(id: track.id) {
            picture = .calm
            // Measured for Flow while the song plays, or long ago: the picture has its beat as soon as it is there.
            while !Task.isCancelled {
                if let info = FlowAnalyzer.shared.cached(track) {
                    picture = SoundPicture.make(head: info.intro, tail: info.tail, duration: info.length ?? model.player.duration ?? track.duration ?? 0)
                    return
                }
                if FlowAnalyzer.shared.hasFailed(track) { return }
                try? await Task.sleep(for: .seconds(4))
            }
        }
    }

    private var still: Bool { reduceMotion || ProcessInfo.processInfo.isLowPowerModeEnabled }

    /// Four of the cover's colors, a little brighter than the backdrop they move over.
    private var lights: [Color] {
        [palette.accent == .white ? palette.colors[4].mix(with: .white, by: 0.25) : palette.accent,
         palette.colors[0].mix(with: .white, by: 0.15), palette.colors[5].mix(with: .white, by: 0.15), palette.colors[7].mix(with: .white, by: 0.1)]
    }
}

/// Four soft round lights as Core Animation layers, moved 30 times a second by one display link: SwiftUI draws nothing
/// while the music plays, and nothing runs while it is paused or out of sight.
private struct SoundPictureLights: UIViewRepresentable {
    let picture: SoundPicture
    let colors: [Color]
    let runs: Bool
    /// One quiet picture that doesn't move.
    let still: Bool
    let time: @MainActor () -> (seconds: TimeInterval, rate: Double)

    func makeUIView(context: Context) -> LightsView { LightsView() }

    func updateUIView(_ view: LightsView, context: Context) {
        view.time = time
        view.picture = picture
        view.still = still
        view.setColors(colors.map { UIColor($0) })
        view.runs = runs
        view.draw()
    }

    static func dismantleUIView(_ view: LightsView, coordinator: ()) { view.stop() }
}

private final class LightsView: UIView {
    var time: (@MainActor () -> (seconds: TimeInterval, rate: Double))?
    var picture = SoundPicture.calm
    var still = false
    var runs = false { didSet { update() } }

    private let lights = (0..<4).map { _ in CAGradientLayer() }
    private var link: CADisplayLink?
    /// The player's time moves in half-second steps; between them the clock carries it on.
    private var anchor: (seconds: TimeInterval, at: CFTimeInterval) = (0, 0)
    private var colors: [UIColor] = []

    override init(frame: CGRect) {
        super.init(frame: frame)
        isUserInteractionEnabled = false
        clipsToBounds = true
        for light in lights {
            light.type = .radial
            light.startPoint = CGPoint(x: 0.5, y: 0.5)
            light.endPoint = CGPoint(x: 1, y: 1)
            light.locations = [0, 0.35, 1]
            layer.addSublayer(light)
        }
    }

    required init?(coder: NSCoder) { nil }

    func setColors(_ new: [UIColor]) {
        guard new != colors else { return }
        let first = colors.isEmpty
        colors = new
        CATransaction.begin()
        // The next song's colors flow in.
        CATransaction.setAnimationDuration(first ? 0 : 0.9)
        for (light, color) in zip(lights, new) {
            light.colors = [color.withAlphaComponent(0.85).cgColor, color.withAlphaComponent(0.4).cgColor, color.withAlphaComponent(0).cgColor]
        }
        CATransaction.commit()
    }

    override func didMoveToWindow() {
        super.didMoveToWindow()
        update()
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        draw()
    }

    private func update() {
        guard runs, window != nil else { return stop() }
        guard link == nil else { return }
        let link = CADisplayLink(target: LinkTarget(self), selector: #selector(LinkTarget.tick))
        link.preferredFrameRateRange = CAFrameRateRange(minimum: 20, maximum: 30, preferred: 30)
        link.add(to: .main, forMode: .common)
        self.link = link
    }

    func stop() {
        link?.invalidate()
        link = nil
    }

    private var now: TimeInterval {
        guard let (seconds, rate) = time?() else { return 0 }
        let clock = CACurrentMediaTime()
        if seconds != anchor.seconds || !runs { anchor = (seconds, clock) }
        return anchor.seconds + (runs ? min(1, clock - anchor.at) * rate : 0)
    }

    func draw() {
        guard bounds.width > 0 else { return }
        let frame = still ? SoundPicture.calm.frame(at: 8) : picture.frame(at: now)
        let side = max(bounds.width, bounds.height)
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        for (i, light) in lights.enumerated() {
            // Each on its own slow round, in turn the ones that answer the beat.
            let turn = (frame.drift + Double(i) * 0.25) * 2 * .pi
            let x = 0.5 + 0.36 * cos(turn + Double(i)), y = 0.34 + 0.26 * sin(turn * (i % 2 == 0 ? 1 : 2) + Double(i) * 1.7)
            let beat = i % 2 == 0 ? frame.pulse : frame.pulse * 0.45
            let size = side * (0.62 + 0.1 * Double(i % 3) + 0.1 * frame.level + 0.09 * beat)
            light.bounds = CGRect(x: 0, y: 0, width: size, height: size)
            light.position = CGPoint(x: bounds.width * x, y: bounds.height * y)
            light.opacity = Float(min(1, 0.34 + 0.22 * frame.level + 0.3 * beat))
        }
        CATransaction.commit()
    }

    /// The display link keeps its target; this one lets the view go.
    private final class LinkTarget: NSObject {
        weak var view: LightsView?
        init(_ view: LightsView) { self.view = view }
        @MainActor @objc func tick() { view?.draw() }
    }
}
