import Foundation

/// Where a song's lyrics come from: what is kept, then the service, and without the service what is kept all the same.
/// Port: windows/src/OpenMusic.Core/Library/LyricsLookup.cs, the same rules and the same tests.
public enum LyricsLookup {
    public struct Answer: Sendable, Equatable {
        /// Nil: the song has none.
        public var lyrics: Lyrics?
        /// Shown because the service couldn't be reached: ask again the next time.
        public var isStandIn: Bool

        public init(_ lyrics: Lyrics?, isStandIn: Bool = false) {
            self.lyrics = lyrics
            self.isStandIn = isStandIn
        }

        var hasLines: Bool { lyrics?.lines.isEmpty == false }
    }

    /// The lyrics Songless finds. `renews`: what is kept counts as heard again. `standsIn` false (a download saves them for
    /// good): an answer or none.
    public static func found(_ id: String, in library: LyricsLibrary, renews: Bool = true, standsIn: Bool = true, isolation: isolated (any Actor)? = #isolation,
                             ask: () async throws -> Lyrics?) async throws -> Answer {
        if let kept = await library.usable(id, choice: nil, renews: renews) { return Answer(kept) }
        do {
            return Answer(try await ask())
        } catch {
            guard standsIn, !isCancelled(error), let kept = await library.standIn(id, renews: renews) else { throw error }
            return Answer(kept, isStandIn: true)
        }
    }

    /// The version chosen by hand. Gone for good (`ask` says nil), the song shows what is found; not to be reached, it
    /// does so until the next time.
    public static func chosen(_ id: String, choice: String, in library: LyricsLibrary, renews: Bool = true, isolation: isolated (any Actor)? = #isolation,
                              ask: () async throws -> Lyrics?, found: () async throws -> Answer) async throws -> Answer {
        if let kept = await library.usable(id, choice: choice, renews: renews) { return Answer(kept) }
        do {
            if let lyrics = try await ask() { return Answer(lyrics) }
        } catch {
            guard !isCancelled(error), var other = try? await found(), other.hasLines else { throw error }
            other.isStandIn = true
            return other
        }
        return try await found()
    }

    private static func isCancelled(_ error: any Error) -> Bool { error is CancellationError || Task.isCancelled }
}
