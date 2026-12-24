import Foundation

/// A service's error that says in its own words that no copy was found either (`SoundCloudUnavailable`).
public protocol TellsNoCopy: FinalLoadFailure {
    var noCopyDescription: String { get }
}

/// Why a song in the queue is skipped, for its notice and its row. The words are the same on Windows and Android
/// (`AppServices.Playback.cs`).
public enum SkipReason {
    /// Choose Another Version helps: the song itself can't play. Not when it is the connection, YouTube's bot check or a missing
    /// sign-in.
    public static func offersVersion(_ error: any Error) -> Bool { error is PlaysElsewhereError || LoadFailures.isFinal(error) }

    /// `searched`: another service was asked for a copy, as the settings want it. What a service said word for word is only in
    /// the log, unless there is nothing better.
    public static func text(_ song: Track, _ error: any Error, searched: Bool) -> String {
        let said = error.localizedDescription
        guard offersVersion(error) else { return said }
        if error is PlaysElsewhereError, song.provider != .youtubeMusic { return said }
        if searched, let error = error as? any TellsNoCopy { return error.noCopyDescription }
        let refusal = song.provider == .youtubeMusic ? YouTubeRefusal(message: said) : nil
        if searched {
            return switch song.provider {
            case .soundcloud: String(localized: "SoundCloud can't play this song, no copy found elsewhere.", bundle: .app)
            case .spotify: String(localized: "Spotify can't play this song, no copy found elsewhere.", bundle: .app)
            case .youtubeMusic:
                refusal == .ageRestricted ? String(localized: "Age-restricted on YouTube, no copy found elsewhere.", bundle: .app)
                    : String(localized: "Not available on YouTube, no copy found elsewhere.", bundle: .app)
            // One of the listener's files: nobody was asked, and what is wrong with it is said already.
            case .local: said
            }
        }
        return switch refusal {
        case .ageRestricted?: String(localized: "Age-restricted on YouTube; Songless can't play those.", bundle: .app)
        case .unavailable?: String(localized: "Not available on YouTube.", bundle: .app)
        case .botCheck?, nil: said
        }
    }
}
