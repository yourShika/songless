import Foundation
import OpenMusicCore
import Observation

/// The steps after Welcome, as the first-run flow's navigation stack shows them.
enum FirstRunStep: String, Hashable, CaseIterable {
    /// Your Music: YouTube Music, Spotify and SoundCloud, each optional.
    case music
    /// Your other devices: the Songless Hub, optional.
    case devices
}

/// Whether the first-run flow shows (docs/onboarding.md). It shows once; finishing or skipping it is final, and a
/// version bump doesn't bring it back.
///
/// The decision is local and made at launch, before any network: a fresh install shows it, an install that already
/// answered the old welcome sheets (`didShowAccountWelcome`, `didOnboard`) or restored a service sign-in doesn't.
enum FirstRun {
    /// UserDefaults: the flow was finished or skipped. The same key earlier builds used, so it never comes back.
    static let finishedKey = "firstRunFinished"
    /// The keys earlier builds set once their welcome sheets were answered. Either one means this isn't a first run.
    static let legacyKeys = ["didShowAccountWelcome", "didOnboard"]

    /// Whether the flow, or the welcome before it, was answered on this iPhone: Songless was used here before.
    static func wasAnswered(defaults: UserDefaults = .standard) -> Bool {
        defaults.bool(forKey: finishedKey) || legacyKeys.contains { defaults.bool(forKey: $0) }
    }

    /// Whether to show the flow at this launch. `anyServiceSignedIn`: a service sign-in was restored (an install that
    /// has been used, or a reinstall whose Keychain survived).
    static func shouldShow(defaults: UserDefaults = .standard, anyServiceSignedIn: Bool) -> Bool {
        if defaults.bool(forKey: finishedKey) { return false }
        if legacyKeys.contains(where: { defaults.bool(forKey: $0) }) { return false }
        return !anyServiceSignedIn
    }

    /// The launch's decision, remembered: an install that already has a service sign-in is marked finished, so
    /// signing out of that service later doesn't bring the flow back.
    static func showAtLaunch(defaults: UserDefaults = .standard, anyServiceSignedIn: Bool) -> Bool {
        let show = shouldShow(defaults: defaults, anyServiceSignedIn: anyServiceSignedIn)
        if !show, anyServiceSignedIn, !defaults.bool(forKey: finishedKey) { markFinished(defaults: defaults) }
        return show
    }

    /// Finished or skipped: never shown again by itself.
    static func markFinished(defaults: UserDefaults = .standard) {
        defaults.set(true, forKey: finishedKey)
        // The old welcome sheets read these; an older build run after this one must not show them either.
        for key in legacyKeys { defaults.set(true, forKey: key) }
    }
}

/// The first-run flow's state on the iPhone (`FirstRunView` draws it, a navigation stack of `path`): Welcome, Your
/// Music, Your other devices (the Songless Hub), then Home. Every step has a way past it; finishing or skipping marks
/// the flow done (`AppModel.finishFirstRun`). Nothing here needs an account of Songless's own: sign-ins go to the
/// services themselves, and the hub is the listener's own. The Windows app has the same steps (docs/onboarding.md).
@MainActor
@Observable
final class FirstRunFlow {
    @ObservationIgnored weak var model: AppModel?

    /// The steps after Welcome, as the navigation stack shows them (swipe back and the Back button pop it).
    var path: [FirstRunStep] = []
    var step: FirstRunStep? { path.last }
    /// The service whose own sign-in sheet is up (YouTube's Google sign-in, Spotify's Connect, SoundCloud's).
    var signingIn: ProviderID?
    /// "Use without an account" on YouTube Music: signed-out YouTube Music browses and plays.
    var youTubeWithoutAccount = false

    init(model: AppModel, path: [FirstRunStep] = []) {
        self.model = model
        self.path = path
    }

    /// Still the flow on screen.
    private var isCurrent: Bool { model?.firstRun === self }

    // MARK: Moving

    func getStarted() { path = [.music] }

    // MARK: Your music

    func status(_ id: ProviderID) -> AuthStatus {
        model?.provider(id)?.authStatus ?? .signedOut
    }

    /// Whether this build has the service (every one does; sample-data runs may not).
    func has(_ id: ProviderID) -> Bool { model?.provider(id) != nil }

    var isYouTubeReady: Bool { youTubeWithoutAccount || status(.youtubeMusic).isSignedIn }
    var isSpotifyReady: Bool { status(.spotify).isSignedIn }
    var isSoundCloudReady: Bool { status(.soundcloud).isSignedIn }
    /// At least one service is ready (docs/onboarding.md); signed-out YouTube Music counts once chosen.
    var canContinueFromMusic: Bool { isYouTubeReady || isSpotifyReady || isSoundCloudReady }

    /// The service's own sign-in (YouTube's Google sign-in, Spotify's Connect, SoundCloud's), as a sheet over the flow.
    func signIn(_ id: ProviderID) {
        signingIn = id
    }

    func signInFinished() {
        signingIn = nil
        model?.signInFinished()
    }

    func useYouTubeWithoutAccount() { youTubeWithoutAccount = true }

    func continueFromMusic() {
        guard canContinueFromMusic else { return }
        path.append(.devices)
    }

    // MARK: Your other devices

    var isHubPaired: Bool { model?.hub?.isPaired == true }

    /// Set Up the Hub: Home, with Settings › Devices & Hub open to pair (the flow is done either way).
    func setUpHub() {
        guard let model else { return }
        // Settings waits until the flow has gone.
        model.openSettings([.hub])
        finish()
    }

    /// A pairing link arrived (`HubSession.pendingLink`): its step, whatever the flow was showing.
    func showDevices() {
        signingIn = nil
        if step != .devices { path = [.music, .devices] }
    }

    // MARK: Done

    /// Not Now, or the last step: Home.
    func finish() {
        guard let model, isCurrent else { return }
        model.finishFirstRun()
    }
}
