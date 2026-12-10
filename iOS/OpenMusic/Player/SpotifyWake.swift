import OpenMusicCore
import SpotifyKit
import UIKit

/// Wakes the Spotify app with a track, the way Spotify's own iOS SDK does (`authorizeAndPlayURI`): open
/// `spotify-action://authorize` with `play_uri`; Spotify comes forward, starts the track and hands back to
/// `openmusic://spotify-callback`, which brings OpenMusic forward again. Spotify then plays in the background and
/// shows up as this iPhone's Spotify Connect device.
///
/// Needs a Spotify app (Client ID) whose Redirect URIs include `openmusic://spotify-callback`: the listener's own,
/// from Settings › Spotify. The built-in client can't, it only redirects to 127.0.0.1.
@MainActor
final class SpotifyWaker {
    /// Must match a Redirect URI in the listener's Spotify app; openmusic:// is the one set up there.
    static let redirect = "openmusic://spotify-callback"

    private let clientID: () -> String?
    private var waiting: CheckedContinuation<Bool, Never>?
    private var leftApp = false
    private var observers: [NSObjectProtocol] = []

    init(clientID: @escaping () -> String?) {
        self.clientID = clientID
        let center = NotificationCenter.default
        observers.append(center.addObserver(forName: UIApplication.willResignActiveNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { if self?.waiting != nil { self?.leftApp = true } }
        })
        observers.append(center.addObserver(forName: UIApplication.didBecomeActiveNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self, self.leftApp, self.waiting != nil else { return }
                // Back without the callback (the listener switched back by hand): give the link a moment, then go on.
                Task { @MainActor in
                    try? await Task.sleep(for: .milliseconds(1500))
                    self.finish(true, "back in Songless without Spotify's answer")
                }
            }
        })
    }

    /// True when Spotify was woken and came back (or the listener came back) in time. Spotify fresh out of the
    /// background sometimes answers with its own network error (accounts_http_transport_error); one more try then.
    func wake(playing uri: String) async -> Bool {
        if await wakeOnce(playing: uri) { return true }
        guard spotifyRefused else { return false }
        try? await Task.sleep(for: .milliseconds(1200))
        diag("spotify", "waking again")
        return await wakeOnce(playing: uri)
    }

    /// The last wake ended with an error from Spotify itself (not a timeout or a missing Client ID).
    private var spotifyRefused = false

    private func wakeOnce(playing uri: String) async -> Bool {
        spotifyRefused = false
        guard let clientID = clientID(), !clientID.isEmpty else {
            diag("spotify", "can't wake Spotify: no own Client ID with \(Self.redirect) set in Settings › Spotify")
            return false
        }
        if waiting != nil { finish(false, "replaced by a newer wake") }
        var parts = URLComponents()
        parts.scheme = "spotify-action"
        parts.host = "authorize"
        parts.queryItems = [
            URLQueryItem(name: "response_type", value: "token"),
            URLQueryItem(name: "client_id", value: clientID),
            URLQueryItem(name: "redirect_uri", value: Self.redirect),
            URLQueryItem(name: "scope", value: "app-remote-control"),
            URLQueryItem(name: "play_uri", value: uri),
            URLQueryItem(name: "utm_source", value: "spotify-sdk"),
            URLQueryItem(name: "utm_medium", value: "openmusic"),
        ]
        guard let url = parts.url else { return false }
        leftApp = false
        let opened = await UIApplication.shared.open(url)
        guard opened else {
            diag("spotify", "can't wake Spotify: the Spotify app didn't open (installed?)")
            return false
        }
        diag("spotify", "opened Spotify to wake it")
        return await withCheckedContinuation { continuation in
            waiting = continuation
            Task { @MainActor [weak self] in
                // The first time Spotify asks to allow OpenMusic; that can take a while.
                try? await Task.sleep(for: .seconds(40))
                self?.finish(false, "timed out waiting for Spotify")
            }
        }
    }

    /// `openmusic://spotify-callback…` from the Spotify app. True when it was ours.
    func handle(_ url: URL) -> Bool {
        guard ["songless", "openmusic"].contains(url.scheme ?? ""), url.host == "spotify-callback", waiting != nil else { return false }
        // The answer is in the fragment (#access_token=…) or the query (?error=…). The token isn't needed or kept.
        let fields = (url.fragment ?? url.query ?? "").split(separator: "&").reduce(into: [String: String]()) { dict, pair in
            let kv = pair.split(separator: "=", maxSplits: 1)
            if kv.count == 2 { dict[String(kv[0])] = String(kv[1]).removingPercentEncoding }
        }
        if let error = fields["error"] {
            spotifyRefused = true
            finish(false, "Spotify said: \(error)\(fields["error_description"].map { " – \($0)" } ?? "")")
        } else {
            finish(true, "Spotify is awake")
        }
        return true
    }

    private func finish(_ ok: Bool, _ note: String) {
        guard let waiting else { return }
        self.waiting = nil
        leftApp = false
        diag("spotify", "wake: \(note)")
        waiting.resume(returning: ok)
    }
}
