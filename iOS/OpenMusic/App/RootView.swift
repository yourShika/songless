import OpenMusicCore
import SwiftUI

@main
struct OpenMusicMobileApp: App {
    @State private var model = AppModel.shared
    /// Takes iOS's wake-up for downloads that finished in the background.
    @UIApplicationDelegateAdaptor(SonglessAppDelegate.self) private var appDelegate
    @Environment(\.scenePhase) private var scenePhase

    var body: some Scene {
        WindowGroup {
            RootView()
                .environment(model)
                .task {
                    #if DEBUG
                    // A link that arrives during launch (a cold start from a link) waits for the handlers.
                    if let url = model.options.openURL { model.handle(url: url) }
                    #endif
                    await model.launchOnce()
                    #if DEBUG
                    if let screen = model.options.screen { await SnapshotDriver(model: model).run(screen) }
                    if model.options.selfTest == "live" { await SelfTest(model: model).run() }
                    if model.options.selfTest == "perf", model.options.mock { await PerfSelfTest(model: model).run() }
                    #endif
                }
                .background { AccentFollower(model: model) }
                .background { ScreenFollower(model: model) }
                .overlay { LaunchCurtain(ready: model.homeShown) }
                .onOpenURL { model.handle(url: $0) }
                .onContinueUserActivity(AppModel.playPlaylistActivity) { model.continueActivity($0) }
                .onContinueUserActivity(AppModel.playLinkActivity) { model.continueActivity($0) }
                // The hub connection only while in the foreground or playing; coming back reconnects at once.
                .onChange(of: scenePhase) { _, phase in
                    model.hub?.setForeground(phase == .active, inBackground: phase == .background)
                    model.autoBackup.sceneChanged(phase, model: model)
                    model.own.sceneChanged(isInFront: phase == .active)
                    if phase == .active {
                        // Light or dark of its own: the window is there by now (also a window made anew).
                        AppAppearance.apply(model.appearance)
                        model.backfillSpotifyHistory()
                        model.downloads.cameBack()
                        model.downloads.syncKept()
                        model.tellLaunchNotes()
                    }
                }
                // A short note when the connection goes or comes back; a flicker under 1.5 s says nothing.
                // The network's own coming and going: with Saved Only on, the app stays offline either way.
                .onChange(of: model.downloads.networkOnline) { _, online in
                    let offline = !online
                    Task {
                        try? await Task.sleep(for: .milliseconds(1500))
                        guard model.downloads.networkOnline == online, !model.downloads.savedOnly else { return }
                        model.show(offline
                                   ? AppModel.Toast(text: String(localized: "You're offline. Downloaded songs still play.", bundle: .app), symbol: "wifi.slash")
                                   : AppModel.Toast(text: String(localized: "Back online", bundle: .app), symbol: "wifi"),
                                   seconds: 2.5)
                    }
                }
        }
    }
}

/// Keep Screen On While Playing (`ScreenKeeper`). A view of its own, so what another device plays redraws only this.
private struct ScreenFollower: View {
    let model: AppModel
    @Environment(\.scenePhase) private var scenePhase

    /// Music counts as playing here too when Now Playing shows another device's song (the PC's, over the hub).
    private var playing: Bool {
        model.player.isPlaying || (model.isNowPlayingPresented && model.hub?.remote?.state.isPlaying == true)
    }

    /// The lyrics are shown in Now Playing, with Also While Lyrics Are Shown on: the screen stays on, playing or not.
    private var readsLyrics: Bool {
        model.keepScreenOnWithLyrics && model.isNowPlayingPresented && model.nowPlayingMode == .lyrics
    }

    var body: some View {
        let playing = playing
        let lyrics = readsLyrics
        Color.clear
            .onChange(of: "\(model.screenOnMinutes)|\(playing)|\(scenePhase == .active)|\(model.isNowPlayingPresented)|\(lyrics)", initial: true) {
                ScreenKeeper.shared.update(minutes: lyrics ? ScreenKeeper.always : model.screenOnMinutes, playing: playing || lyrics,
                                           foreground: scenePhase == .active, watching: model.isNowPlayingPresented)
            }
    }
}

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Namespace private var transition
    @State private var isShortScreen = false

    var body: some View {
        @Bindable var model = model
        // A tab tapped while it is open: Search goes back to its start (`searchTabTapped`).
        TabView(selection: Binding(get: { model.tab }, set: { tab in
            if tab == model.tab, tab == .search { model.searchTabTapped += 1 }
            model.tab = tab
        })) {
            Tab("Home", systemImage: "house.fill", value: AppTab.home) {
                HomeTab().offlineBanner().miniPlayerBanner()
            }
            Tab("Library", systemImage: "square.stack.fill", value: AppTab.library) {
                LibraryTab().offlineBanner().miniPlayerBanner()
            }
            Tab("History", systemImage: "clock.arrow.circlepath", value: AppTab.history) {
                HistoryTab().offlineBanner().miniPlayerBanner()
            }
            Tab(value: AppTab.search, role: .search) {
                SearchTab().offlineBanner().miniPlayerBanner()
            }
        }
        .tabBarMinimizeBehavior(.onScrollDown)
        .tint(Color.songless)
        .tabViewBottomAccessory {
            MiniPlayer(namespace: transition)
        }
        // A search field that still has the keyboard gives it up before the player covers it.
        .onChange(of: model.isNowPlayingPresented) { _, shown in if shown { closeKeyboard() } }
        .fullScreenCover(isPresented: $model.isNowPlayingPresented, onDismiss: { model.coverDismissed() }) {
            NowPlayingView()
                .mixSheets(inNowPlaying: true)
                .streamInfoSheet(inNowPlaying: true)
                .nowPlayingCardSheet(inNowPlaying: true)
                .ownSheets(inNowPlaying: true)
                // Now Playing covers the root, and its toasts (a YouTube stand-in, a skipped song) belong on top.
                .overlay(alignment: .top) { ToastView(cover: .nowPlaying) }
                .navigationTransition(.zoom(sourceID: "nowplaying", in: transition))
                .environment(\.locale, model.locale)
        }
        .sheet(isPresented: $model.isSettingsPresented) {
            SettingsView()
                .sheetToasts(givesWay: true)
                .environment(\.locale, model.locale)
        }
        // Once after an update: what it changed.
        .sheet(item: $model.whatsNew, onDismiss: { model.coverDismissed() }) { notes in
            WhatsNewSheet(notes: notes)
                .sheetToasts(givesWay: true)
                .environment(\.locale, model.locale)
        }
        .sheet(item: $model.convertRequest) { request in
            ConvertSheet(request: request)
                .sheetToasts()
                .environment(\.locale, model.locale)
        }
        .modifier(TransferSheets())
        .sheet(item: $model.signInProvider) { id in
            if let provider = model.provider(id) {
                provider.makeSignInView { model.signInFinished() }
                    .sheetToasts()
                    .presentationDetents(id == .spotify ? [.medium] : [.large])
            }
        }
        // The first-run flow: Welcome, Your Music, Your other devices. Home loads underneath.
        .fullScreenCover(isPresented: Binding(get: { model.firstRun != nil }, set: { if !$0, model.firstRun != nil { model.finishFirstRun() } }),
                         onDismiss: { model.coverDismissed() }) {
            if let flow = model.firstRun { FirstRunView(flow: flow).sheetToasts().environment(\.locale, model.locale) }
        }
        // Saved files that couldn't be read at launch: which, under what name the damaged one was kept, what was used
        // instead (AppModel.fileProblems). Once.
        .alert("Couldn't Read Saved Data", isPresented: Binding(get: { !model.fileProblems.isEmpty },
                                                                 set: { if !$0 { model.fileProblems = [] } })) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(model.fileProblems.map(\.text).joined(separator: "\n\n"))
        }
        .mixSheets()
        .streamInfoSheet()
        .nowPlayingCardSheet()
        .ownSheets()
        .autoModeHost()
        .systemSearchHost()
        .overlay(alignment: .top) { ToastView() }
        .onGeometryChange(for: Bool.self) { geo in
            geo.size.height + geo.safeAreaInsets.top + geo.safeAreaInsets.bottom < 740
        } action: { isShortScreen = $0 }
        .environment(\.isShortScreen, isShortScreen)
        // Settings › Language: every view below, and the sheets presented from here, look their text up in it.
        .environment(\.locale, model.locale)
    }
}

struct ToastView: View {
    /// The sheet this one is on (`sheetToasts`); nil on the main page and in Now Playing.
    var sheet: UUID?
    /// What this one is on, without a sheet.
    var cover = Cover.main
    @Environment(AppModel.self) private var model
    /// Choose Another Version, asked for while this one is in front.
    @State private var versionsOf: Track?

    enum Cover { case main, nowPlaying, autoMode }

    private var inFront: Bool { ToastHosts.shared.isInFront(sheet) }

    /// Whether a sheet can come up from here: the main page's can't over Now Playing or Auto Mode.
    private var presents: Bool {
        guard inFront else { return false }
        return sheet != nil || cover == (model.autoMode.isPresented ? .autoMode : model.isNowPlayingPresented ? .nowPlaying : .main)
    }

    var body: some View {
        ZStack {
            if let toast = model.toast, inFront {
                // A long notice with a long button (Choose Another Version): the button under it, or both would be narrow columns.
                let stacks = toast.undo != nil && toast.text.count + (toast.action?.count ?? 0) > 60
                let layout = stacks ? AnyLayout(VStackLayout(alignment: .leading, spacing: 0)) : AnyLayout(HStackLayout(spacing: 14))
                layout {
                    // Four lines, as on Android: the advice at the end of a long notice (YouTube blocking this network) is
                    // read too, in German and Polish as well (audit 2026-12-20, UX-06).
                    Label(toast.text, systemImage: toast.symbol)
                        .lineLimit(4)
                    if let undo = toast.undo {
                        Button {
                            undo()
                            // What it did may say something itself.
                            if model.toast?.id == toast.id { model.toast = nil }
                        } label: {
                            Group { if let action = toast.action { Text(verbatim: action) } else { Text("Undo") } }
                                .frame(minHeight: stacks ? 44 : nil)
                                .contentShape(.rect)
                        }
                        .foregroundStyle(.tint)
                    }
                }
                    .font(.subheadline.weight(.semibold))
                    .padding(.horizontal, 16)
                    .padding(.top, 10)
                    .padding(.bottom, stacks ? 0 : 10)
                    // A fixed corner, not a capsule: a capsule around four lines would be half circles at the ends.
                    .glassEffect(.regular, in: .rect(cornerRadius: 22))
                    .padding(.horizontal, 24)
                    .transition(.move(edge: .top).combined(with: .opacity))
                    .id(toast.id)
                    .accessibilityAddTraits(.updatesFrequently)
            }
        }
        .animation(.spring(response: 0.35, dampingFraction: 0.8), value: model.toast)
        .onChange(of: model.versionRequest) { _, song in
            guard let song, presents else { return }
            model.versionRequest = nil
            versionsOf = song
        }
        .sheet(item: $versionsOf) { StandInVersionSheet(playing: $0).versionSheet(model) }
        .sensoryFeedback(.success, trigger: model.toast) { _, new in inFront && new != nil && new?.symbol != "exclamationmark.triangle.fill" && new?.symbol != "wifi.slash" && new?.symbol != "hourglass" }
        .sensoryFeedback(.error, trigger: model.toast) { _, new in inFront && new?.symbol == "exclamationmark.triangle.fill" }
    }
}

private struct MiniPlayerBanner: ViewModifier {
    @Environment(AppModel.self) private var model
    @State private var keyboardShows = false

    func body(content: Content) -> some View {
        content
            // A firmer edge under the tab bar and mini player, so artwork and text scrolling beneath them don't read
            // through their labels.
            .scrollEdgeEffectStyle(.hard, for: .bottom)
            // Not while a keyboard is up (also one in a sheet over the page, as in Add Songs): the edge then reaches up
            // to the keyboard, and has been seen to stay that tall once it is gone, a blurred band across the list.
            // Shown again after the keyboard, it is made anew for the tab bar.
            .scrollEdgeEffectHidden(keyboardShows, for: .bottom)
            .onReceive(NotificationCenter.default.publisher(for: UIResponder.keyboardWillShowNotification)) { _ in keyboardShows = true }
            .onReceive(NotificationCenter.default.publisher(for: UIResponder.keyboardDidHideNotification)) { _ in keyboardShows = false }
            .safeAreaInset(edge: .bottom, spacing: 0) {
                if model.hub?.remote != nil {
                    // Another device on the hub plays: where, and Play Here.
                    HubRemoteBanner()
                        .padding(.horizontal, 16)
                        .padding(.bottom, 8)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                } else if let offer = model.hub?.offer {
                    HubOfferBanner(offer: offer)
                        .padding(.horizontal, 16)
                        .padding(.bottom, 8)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                }
            }
    }
}

extension View {
    /// The slot above the mini player: the hub's banner while another device plays (`HubRemoteBanner`).
    func miniPlayerBanner() -> some View { modifier(MiniPlayerBanner()) }
}
