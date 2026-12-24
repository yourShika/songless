import Foundation

/// The listener's Main Service (Settings › Playback; C#: `MainService` in windows/src/OpenMusic.Core/Library, both run
/// Fixtures/main-service.json): of a song several services have, its copy is the one shown. With `only` the pages that
/// suggest music (Home, New, search, Your Mix, Release Radar) show nothing else, and other services' songs play its copy when
/// it has one. Nothing of the listener's own (playlists, library, downloads, files, queue, history) is ever hidden by it.
public struct MainService: Hashable, Sendable {
    /// Nil: All Services, everything as each service has it.
    public var main: ProviderID?
    /// Only This Service. Means nothing without a main one.
    public var only: Bool

    public static let mainKey = "services.main", onlyKey = "services.onlyMain"
    /// What is saved for All Services; a service is saved as its raw value.
    public static let allServices = ""

    public init(main: ProviderID? = nil, only: Bool = false) {
        self.main = main
        self.only = only
    }

    /// What is saved, as something this version knows.
    public static func valid(_ saved: String?) -> String { ProviderID(service: saved ?? "")?.rawValue ?? allServices }

    /// The choice in effect: a service that can't be used now (signed out) leaves all of them, without forgetting the choice.
    public static func of(_ saved: String?, only: Bool, usable: (ProviderID) -> Bool) -> MainService {
        guard let main = ProviderID(service: saved ?? ""), usable(main) else { return MainService() }
        return MainService(main: main, only: only)
    }

    /// Whether suggestions from `service` are shown.
    public func shows(_ service: ProviderID) -> Bool { !only || main == nil || main == service }

    /// The services to ask for a page that suggests music, the main one first; with `only` it alone. All of them when the
    /// main one isn't among them (it can't do what the page is for).
    public func shown<T>(_ services: [T], id: (T) -> ProviderID) -> [T] {
        guard let main, services.contains(where: { id($0) == main }) else { return services }
        return services.filter { id($0) == main } + (only ? [] : services.filter { id($0) != main })
    }

    /// Which copy of a song is the row for all of them (`SameSongs.oneRow`): one that plays, then the main service's, then
    /// one its own service plays.
    public func worth(_ track: Track, playsElsewhere: Bool) -> Int {
        (track.isPlayable ? 4 : 0) + (track.provider == main ? 2 : 0) + (playsElsewhere ? 0 : 1)
    }

    /// The same for the rows as shown and played: without a connection a copy that is on this device goes before all, since no
    /// other one plays. Online the main service's stays, as the listener asked for. A file of the listener's own that is here
    /// (`isDownloaded`) goes before all of them, online too.
    public func rowWorth(_ track: Track, playsElsewhere: Bool, isDownloaded: Bool, isOffline: Bool) -> Int {
        (isDownloaded && track.provider == .local ? 32 : 0) + worth(track, playsElsewhere: playsElsewhere, isDownloaded: isDownloaded && isOffline)
    }

    /// The same for what is saved by itself (`SameSongs.leftOut`): before all a copy that is on this device, then one the
    /// listener took off it, so that no other one is saved for it.
    public func worth(_ track: Track, playsElsewhere: Bool, isDownloaded: Bool, isDeclined: Bool = false) -> Int {
        (isDownloaded ? 16 : isDeclined ? 8 : 0) + worth(track, playsElsewhere: playsElsewhere)
    }

    /// The service a song's copy is looked for on at once, without asking its own: nil, it plays from its own. Songs are
    /// matched into YouTube Music and SoundCloud only, so Spotify as the main service changes nothing here. A file of the
    /// listener's own always plays itself, without asking anybody.
    /// - Parameter listed: its service only shows songs here (Always YouTube Music), whatever the main one is.
    public func playsFrom(_ song: ProviderID, listed: Bool) -> ProviderID? {
        guard song != .local else { return nil }
        if only, let main, main == .youtubeMusic || main == .soundcloud { return song == main ? nil : main }
        return listed && song != .youtubeMusic ? .youtubeMusic : nil
    }

    /// Whether a song without such a copy plays from its own service after all: always, unless that one only shows songs
    /// here.
    public func playsItself(_ song: ProviderID, listed: Bool) -> Bool { !listed || playsFrom(song, listed: listed) == nil }
}
