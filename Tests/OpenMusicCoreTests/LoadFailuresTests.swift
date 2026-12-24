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
}
