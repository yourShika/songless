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

    /// Sends `records` as one message. When the hub refuses it for one of them, the others go on their own. When the library
    /// is full, what it still takes goes: else it could never have room again. True: the library is full.
    /// - Parameters:
    ///   - put: one message. It throws when that didn't get there; nothing more is sent then.
    ///   - taken: the hub took these; after each message.
    @MainActor
    public static func send(_ records: [HubLibraryRecord], put: @MainActor ([HubLibraryRecord]) async throws -> Answer,
                            taken: ([HubLibraryRecord]) -> Void) async throws -> Bool {
        let answer = try await put(records)
        if answer == .taken {
            taken(records)
            return false
        }
        var full = answer == .full
        for part in full ? fitsAlways(records) : records.map({ [$0] }) where !part.isEmpty && part.count < records.count {
            if try await send(part, put: put, taken: taken) { full = true }
        }
        return full
    }

    /// Removals, and a clear of the statistics.
    private static func fitsAlways(_ records: [HubLibraryRecord]) -> [[HubLibraryRecord]] {
        [records.filter(\.isDeleted), records.filter { $0.collection == "play" && $0.id == PlayRemovals.clearedID && !$0.isDeleted }]
    }
}
