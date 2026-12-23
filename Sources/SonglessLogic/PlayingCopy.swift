import Foundation

/// Whose audio plays for a song that is still as listed, so that Flow measures and previews what will be heard.
public enum PlayingCopy: Hashable, Sendable {
    case itself
    /// The downloaded copy.
    case saved(Track)
    /// The copy this service has, still to be looked up.
    case on(ProviderID)

    /// - Parameters:
    ///   - elsewhere: the service that plays the song instead of its own (`MainService.playsFrom`).
    ///   - exact: for a transition, exactly the copy the player will take. A tempo in a list is no reason to look for one:
    ///     only Spotify's songs, which have no audio here, are measured from a copy there.
    public static func of(_ song: Track, download: DownloadedSong?, elsewhere: ProviderID?, exact: Bool) -> PlayingCopy {
        // Already the copy that plays.
        if song.extra["substituteFor"] != nil { return .itself }
        if exact || song.provider == .spotify, let download, download.source != nil { return .saved(download.playableTrack) }
        // Its own audio is saved.
        if download != nil { return .itself }
        if exact, let elsewhere { return .on(elsewhere) }
        return song.provider == .spotify ? .on(.youtubeMusic) : .itself
    }

    /// Whether the next song, prepared from `prepared`, plays from its download that came since: the file may hold another
    /// recording, so it is measured and the transition planned again. Not after the prepared one had to be asked for again
    /// (`failed`: it may have been the file that didn't play).
    public static func takesDownload(_ saved: URL?, over prepared: URL, failed: Bool, repeats: Bool) -> Bool {
        saved != nil && saved != prepared && !failed && !repeats
    }
}
