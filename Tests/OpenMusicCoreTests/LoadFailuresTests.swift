import Foundation
import Testing
@testable import OpenMusicCore

@Suite struct LoadFailuresTests {
    private struct Protected: LocalizedError, FinalLoadFailure { var errorDescription: String? { "encrypted" } }
    private struct Odd: Error {}

    @Test func whatIsFinal() {
        let final: [any Error] = [ProviderError.notFound, ProviderError.unplayable("Video unavailable"), ProviderError.notSupported("x"), Protected()]
        for error in final {
            #expect(LoadFailures.isFinal(error), "\(error)")
        }
        // The words of a connection failure, once there was one, wrapped in a service's own error.
        let offline = URLError(.notConnectedToInternet)
        ConnectionErrors.note(offline)
        let passing: [any Error] = [
            ProviderError.network("lost"), ProviderError.server(404, "x"), ProviderError.server(503, "x"), ProviderError.rateLimited,
            ProviderError.notSignedIn, ProviderError.decoding("x"), URLError(.timedOut), URLError(.notConnectedToInternet), Odd(), CancellationError(),
            ProviderError.unplayable("VISIONOS: Sign in to confirm you\u{2019}re not a bot"),
            ProviderError.unplayable("VISIONOS: \(offline.localizedDescription)"),
        ]
        for error in passing {
            #expect(!LoadFailures.isFinal(error), "\(error)")
        }
    }

    // MARK: What the listener reads

    private struct Gone: LocalizedError, TellsNoCopy {
        var errorDescription: String? { "gone" }
        var noCopyDescription: String { "gone, no copy" }
    }

    @Test func whyASongIsSkipped() {
        func text(_ service: ProviderID, _ error: any Error, searched: Bool) -> String {
            SkipReason.text(Track(providerID: "1", provider: service, title: "Song", artists: []), error, searched: searched)
        }
        let aged = ProviderError.unplayable("Age-restricted on YouTube; Songless can't play those. (LOGIN_REQUIRED: Sign in to confirm your age)")
        let removed = ProviderError.unplayable("Not available on YouTube. (ERROR: Video unavailable)")
        #expect(text(.youtubeMusic, aged, searched: true) == "Age-restricted on YouTube, no copy found elsewhere.")
        #expect(text(.youtubeMusic, aged, searched: false) == "Age-restricted on YouTube; Songless can't play those.")
        #expect(text(.youtubeMusic, removed, searched: true) == "Not available on YouTube, no copy found elsewhere.")
        // YouTube's own words aren't for the listener.
        #expect(text(.youtubeMusic, removed, searched: false) == "Not available on YouTube.")
        #expect(text(.soundcloud, Gone(), searched: true) == "gone, no copy" && text(.soundcloud, Gone(), searched: false) == "gone")
        #expect(text(.soundcloud, ProviderError.unplayable("only a preview"), searched: true) == "SoundCloud can't play this song, no copy found elsewhere.")
        #expect(text(.soundcloud, ProviderError.unplayable("only a preview"), searched: false) == ProviderError.unplayable("only a preview").localizedDescription)
        #expect(text(.spotify, ProviderError.notFound, searched: true) == "Spotify can't play this song, no copy found elsewhere.")
        // It was to play from YouTube Music, which has none: that is the reason, not its own service.
        #expect(text(.spotify, PlaysElsewhereError(message: "no copy there"), searched: true) == "no copy there")
        // What may pass is told as it is, and no other version is offered for it.
        for error in [ProviderError.notSignedIn, .rateLimited, .network("lost"), .unplayable("Sign in to confirm you\u{2019}re not a bot")] {
            #expect(text(.spotify, error, searched: true) == error.localizedDescription && !SkipReason.offersVersion(error))
        }
        #expect(SkipReason.offersVersion(aged) && SkipReason.offersVersion(PlaysElsewhereError(message: "x")))
    }
}
