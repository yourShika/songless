#if os(iOS)
import UIKit
#endif
import Foundation
import OpenMusicCore
import SwiftUI
import WebKit

/// Where the sign-in lives: the web session's token (the `oauth_token` cookie soundcloud.com sets) and the account it
/// belongs to, in the Keychain like the other services' sign-ins.
enum SoundCloudCredentials {
    static let tokenKey = "soundcloud.token"
    static let accountKey = "soundcloud.account"

    static func loadToken() -> String? {
        Keychain.data(for: tokenKey).map { String(decoding: $0, as: UTF8.self) }.flatMap { $0.isEmpty ? nil : $0 }
    }

    /// Saves (or with nil deletes) the token; throws when the Keychain didn't take it.
    static func storeToken(_ token: String?) throws {
        try Keychain.store(token.map { Data($0.utf8) }, for: tokenKey)
    }
}

/// soundcloud.com's own sign-in page in a web view. The listener signs in there (email, Google, Apple); once the page
/// has set its `oauth_token` cookie, that token is the sign-in. OpenMusic never sees the password.
@MainActor
enum SoundCloudWebSession {
    /// Its own persistent store, apart from Safari and the YouTube sign-in, so signing out here clears only this.
    static let dataStoreID = UUID(uuidString: "3E0A6C1F-5B2D-4C7E-8F91-2A6D4B8C9E13")!
    static let signInURL = URL(string: "https://soundcloud.com/signin")!

    static var dataStore: WKWebsiteDataStore { WKWebsiteDataStore(forIdentifier: dataStoreID) }

    static func makeWebView() -> WKWebView {
        let config = WKWebViewConfiguration()
        config.websiteDataStore = dataStore
        let view = WKWebView(frame: CGRect(x: 0, y: 0, width: 390, height: 640), configuration: config)
        // soundcloud.com's desktop site: the flow that ends with the session cookie on soundcloud.com.
        view.customUserAgent = SoundCloudClient.userAgent
        return view
    }

    /// The session token, once soundcloud.com has set it.
    static func token(in store: WKWebsiteDataStore) async -> String? {
        let cookies = await store.httpCookieStore.allCookies()
        return cookies.first { $0.name == "oauth_token" && $0.domain.hasSuffix("soundcloud.com") && !$0.value.isEmpty }?.value
    }

    /// Signs the web view out too, so the next sign-in can use another account. Emptying the store rather than
    /// removing it: removing a store no web view has used yet crashes inside WebKit on iOS 27 (see YouTube's).
    static func clear() async {
        await dataStore.removeData(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(), modifiedSince: .distantPast)
    }
}

/// Watches the web view's cookies and hands over the token once. Every page load and every cookie change is a cue to
/// look: soundcloud.com finishes signing in with script, not always with a page load.
@MainActor
final class SoundCloudSignInWatcher: NSObject, WKNavigationDelegate, WKUIDelegate, WKHTTPCookieStoreObserver {
    let onToken: @MainActor (String) -> Void
    private weak var webView: WKWebView?
    private var delivered = false
    private var isInvalidated = false

    init(onToken: @escaping @MainActor (String) -> Void) {
        self.onToken = onToken
    }

    func makeWebView() -> WKWebView {
        let view = SoundCloudWebSession.makeWebView()
        view.navigationDelegate = self
        view.uiDelegate = self
        view.configuration.websiteDataStore.httpCookieStore.add(self)
        webView = view
        view.load(URLRequest(url: SoundCloudWebSession.signInURL))
        return view
    }

    func invalidate() {
        isInvalidated = true
        guard let webView else { return }
        webView.stopLoading()
        webView.configuration.websiteDataStore.httpCookieStore.remove(self)
        webView.navigationDelegate = nil
        webView.uiDelegate = nil
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) { check() }

    /// "Continue with Google / Apple" open a new window: load it here instead, in the same session.
    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration,
                 for navigationAction: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if navigationAction.targetFrame == nil { webView.load(navigationAction.request) }
        return nil
    }

    nonisolated func cookiesDidChange(in cookieStore: WKHTTPCookieStore) {
        Task { @MainActor [weak self] in self?.check() }
    }

    private func check() {
        guard !delivered, !isInvalidated, let store = webView?.configuration.websiteDataStore else { return }
        Task { @MainActor in
            guard let token = await SoundCloudWebSession.token(in: store), !self.delivered, !self.isInvalidated else { return }
            self.delivered = true
            self.onToken(token)
        }
    }
}

#if os(iOS)
/// The sign-in sheet: soundcloud.com's page, then a moment of "Signing you in…" while the token is checked.
struct SoundCloudSignInView: View {
    let provider: SoundCloudProvider
    let onFinish: @MainActor () -> Void

    @State private var isWorking = false
    @State private var status: String?
    @State private var task: Task<Void, Never>?
    /// Bumped to start the web view over (a new view and watcher) after a token that didn't work.
    @State private var reloadToken = 0

    var body: some View {
        NavigationStack {
            SoundCloudWebViewRepresentable(onToken: captured)
                .id(reloadToken)
                .ignoresSafeArea(edges: .bottom)
                .overlay {
                    if isWorking {
                        VStack(spacing: 12) {
                            ProgressView()
                            Text("Signing you in…").font(.callout).foregroundStyle(.secondary)
                        }
                        .padding(24)
                        .glassEffect(in: .rect(cornerRadius: 20))
                    }
                }
                .safeAreaInset(edge: .bottom) {
                    if let status {
                        Text(status)
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .multilineTextAlignment(.center)
                            .padding(12)
                            .frame(maxWidth: .infinity)
                            .background(.bar)
                    }
                }
                .navigationTitle("SoundCloud")
                .navigationBarTitleDisplayMode(.inline)
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) {
                        Button("Cancel", role: .cancel) {
                            task?.cancel()
                            onFinish()
                        }
                    }
                }
        }
        .interactiveDismissDisabled(isWorking)
        .onDisappear { task?.cancel() }
    }

    private func captured(_ token: String) {
        guard !isWorking else { return }
        isWorking = true
        status = nil
        task = Task {
            do {
                try await provider.signIn(token: token)
                guard !Task.isCancelled else { return }
                UINotificationFeedbackGenerator().notificationOccurred(.success)
                onFinish()
            } catch {
                guard !Task.isCancelled else { return }
                isWorking = false
                status = error.localizedDescription
                // The token didn't work (an expired session left in the web view): start over signed out.
                await SoundCloudWebSession.clear()
                reloadToken += 1
            }
        }
    }
}

private struct SoundCloudWebViewRepresentable: UIViewRepresentable {
    let onToken: @MainActor (String) -> Void

    func makeCoordinator() -> SoundCloudSignInWatcher { SoundCloudSignInWatcher(onToken: onToken) }

    func makeUIView(context: Context) -> WKWebView {
        let view = context.coordinator.makeWebView()
        view.allowsBackForwardNavigationGestures = true
        return view
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {}

    static func dismantleUIView(_ uiView: WKWebView, coordinator: SoundCloudSignInWatcher) {
        coordinator.invalidate()
    }
}
#else
/// The Mac app doesn't offer SoundCloud; this keeps the package building there.
struct SoundCloudSignInView: View {
    let provider: SoundCloudProvider
    let onFinish: @MainActor () -> Void

    var body: some View {
        VStack(spacing: 12) {
            Text("Sign in to SoundCloud on iPhone.")
            Button("Close") { onFinish() }
        }
        .padding(24)
    }
}
#endif

/// SoundCloud's section in Settings › Services › SoundCloud, under the account row.
struct SoundCloudSettingsView: View {
    var body: some View {
        Section {
            EmptyView()
        } header: {
            ProviderSettingsHeader()
        } footer: {
            Text("SoundCloud works without an account: search, playlists, artists and playback. Sign in to see your likes, playlists and the songs and artists you follow, and to like songs. Songs SoundCloud only previews without Go+ play from YouTube Music instead when Play from YouTube Music Instead is on (Settings › Playback); otherwise they're skipped.")
        }
    }
}
