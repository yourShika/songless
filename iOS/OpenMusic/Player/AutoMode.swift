import AVFoundation
import OpenMusicCore
import SwiftUI

/// Auto Mode: a full-screen player with a large cover and very large buttons, for the car. It opens from the song's
/// menu, Settings, Siri or songless://auto, and when the listener wants it by itself once a chosen car or speaker
/// connects (`AutoModeTrigger`). Everything that happens by itself is off until switched on.
@MainActor
@Observable
final class AutoMode {
    /// A car or speaker to open for.
    struct Output: Codable, Hashable, Identifiable {
        /// The same however it is connected (`AutoModeTrigger.key`).
        var id: String
        var name: String
    }

    /// On screen.
    var isPresented = false
    /// Waits for what is still in front (`AppModel.showAutoMode`).
    @ObservationIgnored fileprivate var opening: Task<Void, Never>?

    // MARK: Settings

    var opens = false { didSet { defaults.set(opens, forKey: "autoMode.opens") } }
    var resumes = false { didSet { defaults.set(resumes, forKey: "autoMode.resumes") } }
    var closes = true { didSet { defaults.set(closes, forKey: "autoMode.closes") } }
    var keepsScreenOn = true { didSet { defaults.set(keepsScreenOn, forKey: "autoMode.keepsScreenOn") } }
    var showsLike = true { didSet { defaults.set(showsLike, forKey: "autoMode.like") } }
    var plainBackground = false { didSet { defaults.set(plainBackground, forKey: "autoMode.plainBackground") } }
    var button = AutoModeButton.downloads { didSet { defaults.set(button.rawValue, forKey: "autoMode.button") } }
    /// The outputs to open for. Only on this iPhone, not in a backup: they are this phone's pairings.
    private(set) var chosen: [Output] = [] { didSet { save(chosen, "autoMode.outputs") } }
    /// Outputs seen so far, to choose from while they aren't connected. Newest first.
    private(set) var known: [Output] = [] { didSet { save(known, "autoMode.known") } }
    /// What plays now, when it is something to choose (not the phone's own speaker or a cable).
    private(set) var current: Output?

    static let carPlay = Output(id: "carplay", name: "CarPlay")

    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored private var trigger = AutoModeTrigger()
    @ObservationIgnored private var observer: NSObjectProtocol?
    @ObservationIgnored private var later: Task<Void, Never>?
    @ObservationIgnored private var inFront = false
    @ObservationIgnored private weak var model: AppModel?

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        read()
    }

    /// Reads the settings again (a restored backup wrote them).
    func read() {
        func flag(_ key: String, _ standard: Bool) -> Bool { defaults.object(forKey: key) as? Bool ?? standard }
        opens = flag("autoMode.opens", false)
        resumes = flag("autoMode.resumes", false)
        closes = flag("autoMode.closes", true)
        keepsScreenOn = flag("autoMode.keepsScreenOn", true)
        showsLike = flag("autoMode.like", true)
        plainBackground = flag("autoMode.plainBackground", false)
        button = AutoModeButton(rawValue: defaults.string(forKey: "autoMode.button") ?? "") ?? .downloads
        chosen = saved("autoMode.outputs")
        known = saved("autoMode.known")
    }

    private func save(_ outputs: [Output], _ key: String) { defaults.set(try? JSONEncoder().encode(outputs), forKey: key) }

    private func saved(_ key: String) -> [Output] {
        defaults.data(forKey: key).flatMap { try? JSONDecoder().decode([Output].self, from: $0) } ?? []
    }

    // MARK: Outputs

    /// What can be chosen: CarPlay, then everything seen so far.
    var choices: [Output] {
        var all = [Self.carPlay]
        for output in [current].compactMap(\.self) + known + chosen where !all.contains(where: { $0.id == output.id }) { all.append(output) }
        return all
    }

    func isChosen(_ output: Output) -> Bool { chosen.contains { $0.id == output.id } }

    func choose(_ output: Output, _ on: Bool) {
        chosen.removeAll { $0.id == output.id }
        if on { chosen.append(output) }
        routeChanged()
    }

    /// Follows the audio output from now on. Called once the app has its window.
    func start(_ model: AppModel) {
        guard observer == nil else { return }
        self.model = model
        observer = NotificationCenter.default.addObserver(forName: AVAudioSession.routeChangeNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.routeChanged() }
        }
        routeChanged()
    }

    func setInFront(_ on: Bool) {
        inFront = on
        if observer != nil { routeChanged() }
    }

    private func routeChanged() {
        current = AVAudioSession.sharedInstance().currentRoute.outputs.lazy.compactMap(Self.output).first
        if let current, current != Self.carPlay, known.first != current {
            known = Array(([current] + known.filter { $0.id != current.id }).prefix(12))
        }
        guard let model else { return }
        let connected = current.map(isChosen) ?? false
        act(trigger.update(connected: connected, inFront: inFront, busy: model.isBusyForAutoMode, rules: rules), model)
        // A car that is really gone, and not just taking a call, is only known after a while.
        later?.cancel()
        guard !connected, isPresented else { return }
        later = Task { [weak self] in
            try? await Task.sleep(for: .seconds(AutoModeTrigger.flicker + 1))
            if !Task.isCancelled { self?.routeChanged() }
        }
    }

    private var rules: AutoModeTrigger.Rules { .init(opens: opens, resumes: resumes, closes: closes) }

    private func act(_ actions: [AutoModeTrigger.Action], _ model: AppModel) {
        for action in actions {
            switch action {
            case .open: model.showAutoMode()
            case .resume: if model.player.current != nil, !model.player.isPlaying { model.player.resumeHere() }
            case .close:
                opening?.cancel()
                isPresented = false
            }
        }
    }

    func changedByHand() { trigger.changedByHand() }

    func openedByLink(_ model: AppModel) { act(trigger.openedByLink(rules: rules), model) }

    /// Settings or a sign-in closed: what waited for it comes now, once the sheet has really gone.
    func noLongerBusy() {
        guard observer != nil else { return }
        Task {
            try? await Task.sleep(for: .milliseconds(700))
            routeChanged()
        }
    }

    private static func output(_ port: AVAudioSessionPortDescription) -> Output? {
        switch port.portType {
        case .carAudio: carPlay
        case .bluetoothA2DP, .bluetoothLE, .bluetoothHFP: Output(id: AutoModeTrigger.key(uid: port.uid, isCarPlay: false), name: port.portName)
        default: nil
        }
    }
}

extension AppModel {
    /// Opens Auto Mode because the listener asked for it.
    func openAutoMode() {
        autoMode.changedByHand()
        showAutoMode()
    }

    /// songless://auto and the Shortcuts action: usually an automation for the car.
    func openAutoModeFromLink() {
        autoMode.openedByLink(self)
        showAutoMode()
    }

    /// What is in front goes first, or is waited for (`clearTheWay`).
    fileprivate func showAutoMode() {
        guard !autoMode.isPresented else { return }
        autoMode.opening?.cancel()
        guard isCovered || isCoverInUse else { return autoMode.isPresented = true }
        autoMode.opening = Task {
            await clearTheWay()
            if !Task.isCancelled { autoMode.isPresented = true }
        }
    }

    /// Something is open that Auto Mode must not push away by itself.
    fileprivate var isBusyForAutoMode: Bool {
        isCoverInUse || isSettingsPresented || transfer.sheet != nil
    }

    /// Keep Screen On, for `ScreenKeeper`: always in Auto Mode, when wanted.
    var screenOnMinutes: Int { autoMode.isPresented && autoMode.keepsScreenOn ? ScreenKeeper.always : keepScreenOnMinutes }
}

/// Presents Auto Mode over the whole app (`RootView`).
private struct AutoModeHost: ViewModifier {
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase

    func body(content: Content) -> some View {
        @Bindable var auto = model.autoMode
        content
            .fullScreenCover(isPresented: $auto.isPresented, onDismiss: { model.coverDismissed() }) {
                AutoModeView()
                    .ignoresSafeArea(.keyboard, edges: .bottom) // as in Now Playing
                    .overlay(alignment: .top) { ToastView(cover: .autoMode) }
                    .environment(\.locale, model.locale)
            }
            .task {
                guard !model.options.isSnapshot else { return }
                // Going on playing needs the saved queue and the sign-ins.
                await model.readyToPlay()
                model.autoMode.start(model)
            }
            .onChange(of: model.isBusyForAutoMode) { _, busy in if !busy { model.autoMode.noLongerBusy() } }
            .onChange(of: scenePhase, initial: true) { _, phase in model.autoMode.setInFront(phase == .active) }
    }
}

extension View {
    func autoModeHost() -> some View { modifier(AutoModeHost()) }
}
