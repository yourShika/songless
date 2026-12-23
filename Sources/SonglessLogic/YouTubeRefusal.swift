import Foundation

/// Why YouTube refused a song, when it's one the listener should hear about in plain words (and the app may play
/// another service's copy for: `SoundCloudStandIn`).
public enum YouTubeRefusal: String, Sendable, Hashable {
    /// "Sign in to confirm you're not a bot": YouTube distrusts this network (or visitor id) for a while.
    case botCheck
    /// "Sign in to confirm your age" and the age-verification statuses.
    case ageRestricted
    /// Removed, private, blocked in this country, or the channel is gone.
    case unavailable

    /// From a failure's message (the resolver's, or the player's copy of it). YouTube's own words stay in it, in
    /// English (requests ask for `hl=en`), so this reads the same whatever language the app shows.
    public init?(message: String) {
        let text = message.lowercased()
        if text.contains("not a bot") {
            self = .botCheck
        } else if ["confirm your age", "age-restricted", "inappropriate for some users", "age_check_required", "age_verification_required"]
                    .contains(where: text.contains) {
            self = .ageRestricted
        } else if ["video unavailable", "video is unavailable", "not available", "no longer available", "has been removed",
                   "video is private", "private video", "has been terminated"].contains(where: text.contains) {
            self = .unavailable
        } else {
            return nil
        }
    }
}
