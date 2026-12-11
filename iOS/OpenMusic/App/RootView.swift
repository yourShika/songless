import OpenMusicCore
import SwiftUI

@main
struct OpenMusicMobileApp: App {
    @State private var model = AppModel()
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
                    await model.launch()
                    #if DEBUG
                    if let screen = model.options.screen { await SnapshotDriver(model: model).run(screen) }
                    if model.options.selfTest == "live" { await SelfTest(model: model).run() }
                    if model.options.selfTest == "perf", model.options.mock { await PerfSelfTest(model: model).run() }
                    #endif
                }
                .overlay { LaunchCurtain(ready: model.homeShown) }
                .onOpenURL { model.handle(url: $0) }
                .onContinueUserActivity(AppModel.playPlaylistActivity) { model.continueActivity($0) }
                // Sync heartbeats only while in the foreground or playing; coming back reconnects at once.
                .onChange(of: scenePhase) { _, phase in
                    model.sync?.setForeground(phase == .active)
                    model.hub?.setForeground(phase == .active)
                    if phase == .active {
                        model.backfillSpotifyHistory()
                        model.downloads.syncKept()
                    }
                }
                // A short note when the connection goes or comes back; a flicker under 1.5 s says nothing.
                .onChange(of: model.downloads.isOffline) { _, offline in
                    Task {
                        try? await Task.sleep(for: .milliseconds(1500))
                        guard model.downloads.isOffline == offline else { return }
                        model.show(offline
                                   ? AppModel.Toast(text: String(localized: "You're offline. Downloaded songs still play.", bundle: .app), symbol: "wifi.slash")
                                   : AppModel.Toast(text: String(localized: "Back online", bundle: .app), symbol: "wifi"),
                                   seconds: 2.5)
                    }
                }
                // Keep Screen On While Playing.
                .onChange(of: "\(model.keepScreenOnMinutes)|\(model.player.isPlaying)|\(scenePhase == .active)|\(model.isNowPlayingPresented)", initial: true) {
                    ScreenKeeper.shared.update(minutes: model.keepScreenOnMinutes, playing: model.player.isPlaying,
                                               foreground: scenePhase == .active, watching: model.isNowPlayingPresented)
                }
        }
    }
}

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Namespace private var transition
    @State private var isShortScreen = false

    var body: some View {
        @Bindable var model = model
        TabView(selection: $model.tab) {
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
        .fullScreenCover(isPresented: $model.isNowPlayingPresented) {
            NowPlayingView()
                .mixSheets(inNowPlaying: true)
                // Now Playing covers the root, and its toasts (a YouTube stand-in, a skipped song) belong on top.
                .overlay(alignment: .top) { ToastView() }
                .navigationTransition(.zoom(sourceID: "nowplaying", in: transition))
                .environment(\.locale, model.locale)
        }
        .sheet(isPresented: $model.isSettingsPresented) {
            SettingsView()
                .environment(\.locale, model.locale)
        }
        .sheet(item: $model.convertRequest) { request in
            ConvertSheet(request: request)
                .environment(\.locale, model.locale)
        }
        .sheet(item: $model.signInProvider) { id in
            if let provider = model.provider(id) {
                provider.makeSignInView { model.signInFinished() }
                    .presentationDetents(id == .spotify ? [.medium] : [.large])
            }
        }
        // The first-run flow: Welcome, Your music, Sync, Approve this device. Home loads underneath.
        .fullScreenCover(isPresented: Binding(get: { model.firstRun != nil }, set: { if !$0, model.firstRun != nil { model.finishFirstRun() } })) {
            if let flow = model.firstRun { FirstRunView(flow: flow).environment(\.locale, model.locale) }
        }
        // Another device asks for this iPhone's sign-in key.
        .modifier(KeyRequestAlert())
        // Saved files that couldn't be read at launch: which, under what name the damaged one was kept, what was used
        // instead (AppModel.fileProblems). Once.
        .alert("Couldn't Read Saved Data", isPresented: Binding(get: { !model.fileProblems.isEmpty },
                                                                 set: { if !$0 { model.fileProblems = [] } })) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(model.fileProblems.map(\.text).joined(separator: "\n\n"))
        }
        .mixSheets()
        .overlay(alignment: .top) { ToastView() }
        .onGeometryChange(for: Bool.self) { geo in
            geo.size.height + geo.safeAreaInsets.top + geo.safeAreaInsets.bottom < 740
        } action: { isShortScreen = $0 }
        .environment(\.isShortScreen, isShortScreen)
        // Settings › Language: every view below, and the sheets presented from here, look their text up in it.
        .environment(\.locale, model.locale)
    }
}

private struct ToastView: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        ZStack {
            if let toast = model.toast {
                HStack(spacing: 14) {
                    Label(toast.text, systemImage: toast.symbol)
                        .lineLimit(2)
                    if let undo = toast.undo {
                        Button("Undo") {
                            undo()
                            model.toast = nil
                        }
                        .foregroundStyle(.tint)
                    }
                }
                    .font(.subheadline.weight(.semibold))
                    .padding(.horizontal, 16)
                    .padding(.vertical, 10)
                    .glassEffect(.regular, in: .capsule)
                    .padding(.horizontal, 24)
                    .transition(.move(edge: .top).combined(with: .opacity))
                    .id(toast.id)
                    .accessibilityAddTraits(.updatesFrequently)
            }
        }
        .animation(.spring(response: 0.35, dampingFraction: 0.8), value: model.toast)
        .sensoryFeedback(.success, trigger: model.toast) { _, new in new != nil && new?.symbol != "exclamationmark.triangle.fill" && new?.symbol != "wifi.slash" }
        .sensoryFeedback(.error, trigger: model.toast) { _, new in new?.symbol == "exclamationmark.triangle.fill" }
    }
}

private struct MiniPlayerBanner: ViewModifier {
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content
            // A firmer edge under the tab bar and mini player, so artwork and text scrolling beneath them don't read
            // through their labels.
            .scrollEdgeEffectStyle(.hard, for: .bottom)
            .safeAreaInset(edge: .bottom, spacing: 0) {
                if let banner = model.extensions.miniPlayerBanner {
                    banner
                        .padding(.horizontal, 16)
                        .padding(.bottom, 8)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                } else if model.hub?.remote != nil {
                    // Another device on the hub plays: where, and Play Here.
                    HubRemoteBanner()
                        .padding(.horizontal, 16)
                        .padding(.bottom, 8)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                }
            }
    }
}

extension View {
    /// The slot above the mini player that extensions fill (`AppExtensions.miniPlayerBanner`).
    func miniPlayerBanner() -> some View { modifier(MiniPlayerBanner()) }
}
