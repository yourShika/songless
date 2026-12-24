import OpenMusicCore
import SoundCloudKit
import YouTubeMusicKit

// MARK: SoundCloud stand-ins for YouTube Music

extension AppModel {
    var soundCloud: SoundCloudProvider? {
        providers.first { $0.id == .soundcloud } as? SoundCloudProvider
    }

    /// The SoundCloud copy of a YouTube Music song YouTube refused (age-restricted, removed or blocked here, or the bot
    /// check on this network), with a toast saying why. Nil when Play from SoundCloud Instead is off, the failure is another
    /// kind (a network error), or SoundCloud has no copy that plays in full.
    func soundCloudCopy(of track: Track, error: any Error) async -> Track? {
        guard soundCloudStandIn, track.provider == .youtubeMusic, let soundCloud,
              let refusal = YouTubeRefusal(message: error.localizedDescription),
              let stand = await soundCloud.standIn(for: track) else { return nil }
        let text = switch refusal {
        case .ageRestricted: String(localized: "From SoundCloud. Age-restricted on YouTube.", bundle: .app)
        case .botCheck: String(localized: "From SoundCloud. YouTube is blocking this network right now.", bundle: .app)
        case .unavailable: String(localized: "From SoundCloud. Not available on YouTube.", bundle: .app)
        }
        show(Toast(text: text, symbol: "arrow.triangle.swap"), seconds: 4)
        return stand
    }

    /// For a download: the SoundCloud copy and its plan, when YouTube refused the song for good (age-restricted,
    /// removed). Never on the bot check: downloads pause then rather than move to SoundCloud in bulk.
    func soundCloudDownload(of track: Track, error: any Error) async throws -> (DownloadPlan, Track)? {
        guard soundCloudStandIn, track.provider == .youtubeMusic, let soundCloud,
              let refusal = YouTubeRefusal(message: error.localizedDescription), refusal != .botCheck else { return nil }
        let refused = error, found: Track?
        do { found = try await soundCloud.findStandIn(for: track) } catch { throw CopyNotAsked(refusal: refused) }
        guard let stand = found else { return nil }
        let source = DownloadCenter.original(of: stand).1 ?? stand
        return (try await soundCloud.streamResolver.downloadPlan(for: source), source)
    }
}

extension DownloadedSong {
    /// "Downloaded from YouTube Music" or "… SoundCloud": where a stand-in's saved audio came from.
    static func sourceLabel(_ source: Track) -> String {
        source.provider == .soundcloud ? String(localized: "Downloaded from SoundCloud", bundle: .app)
                                       : String(localized: "Downloaded from YouTube Music", bundle: .app)
    }
}
