import Foundation
import SonglessLogic

/// A hub refuses a message as a whole; what of it goes after that.
/// Windows and Android: windows/src/OpenMusic.Core/Library/LibraryPut.cs, the same rules.
public enum HubLibraryPut {
    /// What a hub said to one `library.put`.
    public enum Answer: Sendable {
        case taken
        /// One of the records isn't as it must be.
        case refused
        /// The library would get too large (`libraryFull`).
        case full
    }

    /// Sends `messages` in order. When the hub refuses one for one of its records, the others go on their own. Once the library
    /// is full, only what it still takes goes, of that message and the ones after it: else it could never have room again. The
    /// rest waits for the next time: it isn't uploaded for nothing, and no `mix` gets there without the parts refused before it.
    /// True: the library is full.
    /// - Parameters:
    ///   - isFull: it said so already.
    ///   - count: how many records of a message, from this one on, the line carries at once: asked before each part, all when nil.
    ///   - put: one message. It throws when that didn't get there; nothing more is sent then.
    ///   - taken: the hub took these; after each message.
    @MainActor
    public static func send(_ messages: [[HubLibraryRecord]], isFull: Bool = false,
                            count: (@MainActor ([HubLibraryRecord], Int) -> Int)? = nil, put: @MainActor ([HubLibraryRecord]) async throws -> Answer,
                            taken: ([HubLibraryRecord]) -> Void) async throws -> Bool {
        var isFull = isFull
        // A playlist's own removal comes after those of its parts, maybe in a later message.
        let gone = Set(messages.joined().filter { $0.collection == HubMixRecords.collection && $0.isDeleted }.map(\.id))

        @MainActor func sendOne(_ records: [HubLibraryRecord], fitsAlways: Bool) async throws {
            guard !records.isEmpty else { return }
            if !isFull || fitsAlways {
                let answer = try await put(records)
                switch answer {
                case .taken: taken(records)
                case .full: isFull = true
                case .refused where records.count > 1:
                    for record in records { try await sendOne([record], fitsAlways: fitsAlways) }
                case .refused: break
                }
                guard answer == .full, !fitsAlways else { return }
            }
            try await sendOne(records.filter { isRemoval($0, gone: gone) }, fitsAlways: true)
            try await sendOne(records.filter { $0.collection == "play" && $0.id == PlayRemovals.clearedID && !$0.isDeleted }, fitsAlways: true)
        }

        for message in messages {
            var next = 0
            while next < message.count {
                let some = max(1, min(count?(message, next) ?? .max, message.count - next))
                try await sendOne(Array(message[next..<(next + some)]), fitsAlways: false)
                next += some
            }
        }
        return isFull
    }

    /// A removal that can go by itself. That of a part whose playlist stays can't: the hub's version still needs the part until
    /// the new one is there.
    private static func isRemoval(_ record: HubLibraryRecord, gone: Set<String>) -> Bool {
        guard record.isDeleted else { return false }
        guard let (mix, _) = HubMixRecords.part(record) else { return true }
        return gone.contains(mix)
    }
}
