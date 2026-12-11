import Foundation
import OpenMusicCore
import Testing
@testable import YouTubeMusicKit

/// Cache policy of `YouTubeStreamResolver`, with the InnerTube lookup replaced by a counter.
@Suite struct StreamResolverCache {
    let track = Track(providerID: "FGBhQbmPwH8", provider: .youtubeMusic, title: "Test")

    func makeResolver(validFor seconds: TimeInterval = 6 * 3600) -> YouTubeStreamResolver {
        YouTubeStreamResolver(client: InnerTubeClient()) { videoId in
            let url = URL(string: "https://example.invalid/\(videoId)/\(UUID().uuidString)")!
            let stream = PlayableStream(url: url, expiresAt: Date().addingTimeInterval(seconds))
            return .init(stream: stream, client: "TEST", itag: 234)
        }
    }

    @Test func reusesAnUnexpiredStream() async throws {
        let resolver = makeResolver()
        let a = try await resolver.resolveStream(for: track)
        let b = try await resolver.resolveStream(for: track)
        #expect(a == b)
        #expect(await resolver.fetchCount == 1)
    }

    @Test func forceRefreshSkipsTheCacheAndReplacesIt() async throws {
        let resolver = makeResolver()
        // Through the protocol, the way `AVPlaybackEngine` calls it during recovery.
        let generic: any StreamResolver = resolver
        let cached = try await generic.resolveStream(for: track)
        let fresh = try await generic.resolveStream(for: track, forceRefresh: true)
        #expect(fresh != cached)
        #expect(await resolver.fetchCount == 2)
        #expect(try await generic.resolveStream(for: track) == fresh)
        #expect(await resolver.fetchCount == 2)
    }

    @Test func refetchesWhenLittleValidityIsLeft() async throws {
        let resolver = makeResolver(validFor: 300)
        let a = try await resolver.resolveStream(for: track)
        let b = try await resolver.resolveStream(for: track)
        #expect(a != b)
        #expect(await resolver.fetchCount == 2)
    }
}

/// How a refused song is reported: an age gate leads with a plain sentence, a bot check stays as YouTube said it (the
/// player and downloads look for "not a bot"), and the clients' own words are always kept.
@Suite struct StreamRefusalMessages {
    @Test func classifiesRefusals() {
        #expect(YouTubeRefusal(status: "LOGIN_REQUIRED", reason: "Sign in to confirm you\u{2019}re not a bot") == .botCheck)
        #expect(YouTubeRefusal(status: "LOGIN_REQUIRED", reason: "Sign in to confirm your age") == .ageRestricted)
        #expect(YouTubeRefusal(status: "AGE_VERIFICATION_REQUIRED", reason: nil) == .ageRestricted)
        #expect(YouTubeRefusal(status: "UNPLAYABLE", reason: "Video unavailable") == nil)
        #expect(YouTubeRefusal(status: "ERROR", reason: nil) == nil)
    }

    @Test func ageGateLeadsWithAPlainSentence() {
        let failures = ["VISIONOS: Sign in to confirm your age", "ANDROID_VR: Sign in to confirm your age", "IOS: no playable audio"]
        let message = YouTubeStreamResolver.failureMessage(failures, refusals: [.ageRestricted])
        let raw = failures.joined(separator: "; ")
        #expect(message != raw)
        #expect(message.hasSuffix(" (\(raw))"))
        #expect(message.contains("confirm your age"))
    }

    @Test func botCheckAndOtherFailuresStayAsTheyAre() {
        let failures = ["VISIONOS: Sign in to confirm you\u{2019}re not a bot", "ANDROID_VR: Sign in to confirm your age"]
        #expect(YouTubeStreamResolver.failureMessage(failures, refusals: [.botCheck, .ageRestricted]) == failures.joined(separator: "; "))
        #expect(YouTubeStreamResolver.failureMessage(["VISIONOS: Video unavailable"], refusals: []) == "VISIONOS: Video unavailable")
    }
}
