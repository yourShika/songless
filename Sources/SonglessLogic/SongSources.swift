import Foundation

/// Settings › Playback › When a Song Can't Play: for each service, whether another one plays its songs. The choices are kept
/// under the keys the switches before them had, so an update changes nothing. Windows: `SettingsPage.Sources.cs`.
public struct SongSources: Equatable, Sendable {
    public enum Choice: String, CaseIterable, Hashable, Sendable {
        /// From the service itself, and a copy when it can't play the song.
        case copyIfNeeded
        /// From the service itself, or not at all.
        case only
        /// Always the copy; the service only shows songs here.
        case always
    }

    /// Spotify's songs that can't play come from YouTube Music.
    public var spotifyFallback: Bool
    /// The same for SoundCloud's. Nil: never chosen by itself, it follows `spotifyFallback` (one switch for both before).
    public var soundCloudFallback: Bool?
    /// YouTube Music's songs that can't play come from SoundCloud.
    public var youtubeFallback: Bool
    /// The services whose songs always play from YouTube Music.
    public var shownOnly: Set<ProviderID>

    public init(spotifyFallback: Bool = true, soundCloudFallback: Bool? = nil, youtubeFallback: Bool = true, shownOnly: Set<ProviderID> = []) {
        self.spotifyFallback = spotifyFallback
        self.soundCloudFallback = soundCloudFallback
        self.youtubeFallback = youtubeFallback
        self.shownOnly = shownOnly
    }

    static let spotifyKey = "playback.youtubeStandIn", soundCloudKey = "playback.soundCloudFallback"
    static let youtubeKey = "playback.soundCloudStandIn", shownOnlyKey = "playback.shownOnly"

    public init(saved defaults: UserDefaults) {
        self.init(spotifyFallback: defaults.object(forKey: Self.spotifyKey) as? Bool ?? true,
                  soundCloudFallback: defaults.object(forKey: Self.soundCloudKey) as? Bool,
                  youtubeFallback: defaults.object(forKey: Self.youtubeKey) as? Bool ?? true,
                  shownOnly: Set((defaults.stringArray(forKey: Self.shownOnlyKey) ?? []).compactMap(ProviderID.init(service:))))
    }

    public func save(to defaults: UserDefaults) {
        defaults.set(spotifyFallback, forKey: Self.spotifyKey)
        if let soundCloudFallback { defaults.set(soundCloudFallback, forKey: Self.soundCloudKey) } else { defaults.removeObject(forKey: Self.soundCloudKey) }
        defaults.set(youtubeFallback, forKey: Self.youtubeKey)
        defaults.set(shownOnly.map(\.rawValue).sorted(), forKey: Self.shownOnlyKey)
    }

    public static func choices(for service: ProviderID) -> [Choice] {
        switch service {
        case .spotify, .soundcloud: Choice.allCases
        case .youtubeMusic: [.copyIfNeeded, .only]
        // The listener's files are no service: nothing to choose, and nobody is asked for them.
        case .local: [.only]
        }
    }

    public subscript(service: ProviderID) -> Choice {
        get {
            if service != .youtubeMusic, shownOnly.contains(service) { return .always }
            return hasFallback(service) ? .copyIfNeeded : .only
        }
        set {
            guard Self.choices(for: service).contains(newValue) else { return }
            // SoundCloud's followed Spotify's until it was chosen by itself: it stays as it is now.
            if service == .spotify { soundCloudFallback = hasFallback(.soundcloud) }
            guard service == .youtubeMusic || newValue != .always else {
                // What was chosen besides is there again when it isn't "always" any more.
                shownOnly.insert(service)
                return
            }
            shownOnly.remove(service)
            let isOn = newValue == .copyIfNeeded
            switch service {
            case .spotify: spotifyFallback = isOn
            case .soundcloud: soundCloudFallback = isOn
            case .youtubeMusic: youtubeFallback = isOn
            case .local: break
            }
        }
    }

    /// Whether another service may play this one's songs when it can't.
    public func mayStandIn(for service: ProviderID) -> Bool { self[service] != .only }

    /// Whether a song of `service` that can't play may come from another one, whether or not they all do now.
    public func hasFallback(_ service: ProviderID) -> Bool {
        switch service {
        case .spotify: spotifyFallback
        case .soundcloud: soundCloudFallback ?? spotifyFallback
        case .youtubeMusic: youtubeFallback
        case .local: false
        }
    }
}
