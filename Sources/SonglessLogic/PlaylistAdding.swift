import Foundation

/// Adding songs to one of the listener's playlists on a service, a batch at a time, so that nothing goes in twice (audit
/// 2026-12-20, BUG-11). After a write that may have landed anyway (a timeout, a lost answer, a 5xx), the playlist is read
/// again: when it ends with the batch, the batch is in and the rest goes on. When it can't be told, or the batch isn't
/// there, the add stops with `Stopped` saying how many are in, and the next add of the same songs to the same playlist
/// starts where this one stopped. Windows: `PlaylistAdds` in OpenMusic.Core.
@MainActor
public final class PlaylistAdding {
    public static let shared = PlaylistAdding()
    /// Songs per request (Spotify takes at most 100).
    public static let batchSize = 100

    /// It broke off after `added` of `total` songs were in.
    public struct Stopped: Error {
        public let added: Int
        public let total: Int
        public let reason: any Error
    }

    private struct Unfinished {
        var songs: [String]
        var done: Int
        var sending: Int
    }

    private var unfinished: [String: Unfinished] = [:]

    public init() {}

    /// - Parameters:
    ///   - songs: the songs' ids, in order.
    ///   - playlist: what the playlist is known by (service and id).
    ///   - send: adds the songs of the range at the playlist's end.
    ///   - read: the ids of every entry of the playlist as the service has it now.
    ///   - mayHaveLanded: whether the service may have taken a request that threw this.
    public func add(_ songs: [String], to playlist: String, send: ([String], Range<Int>) async throws -> Void,
                    read: () async throws -> [String], mayHaveLanded: (any Error) -> Bool) async throws {
        var done = 0
        if let before = unfinished.removeValue(forKey: playlist), before.songs == songs {
            done = before.done
            if before.sending > 0, await endsWith(Array(songs[done..<(done + before.sending)]), read: read) == true { done += before.sending }
        }
        while done < songs.count {
            let range = done..<min(songs.count, done + Self.batchSize)
            do {
                try await send(songs, range)
                done = range.upperBound
            } catch {
                if error is CancellationError { throw error }
                var sending = 0
                if mayHaveLanded(error) {
                    switch await endsWith(Array(songs[range]), read: read) {
                    case true?:
                        done = range.upperBound
                        continue
                    case nil: sending = range.count
                    case false?: break
                    }
                }
                if done > 0 || sending > 0 { unfinished[playlist] = Unfinished(songs: songs, done: done, sending: sending) }
                if done == 0 { throw error }
                throw Stopped(added: done, total: songs.count, reason: error)
            }
        }
    }

    /// Whether the playlist ends with `batch`; nil when it can't be read.
    private func endsWith(_ batch: [String], read: () async throws -> [String]) async -> Bool? {
        guard let all = try? await read() else { return nil }
        return all.count >= batch.count && Array(all.suffix(batch.count)) == batch
    }
}
