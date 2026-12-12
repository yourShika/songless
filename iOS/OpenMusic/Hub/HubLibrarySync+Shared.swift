import Foundation
import OpenMusicCore
import SonglessHubKit

/// The collections of `SharedRecordStore` (folders, where playlists stand…) on the hub. Playlists, plays and transitions
/// keep their own code in `HubLibrarySync`. Windows: HubService.Shared.cs.
extension HubLibrarySync {
    /// On every welcome, before the catch-up: what the hub had in these collections before this iPhone took part in them.
    func catchUpShared(_ client: HubClient, seen: Int64) async throws {
        try await shared.catchUp(hub: hubID, seen: seen) { since in
            let page = try await client.librarySync(since: since)
            guard self.isSharing else { throw CancellationError() }
            return page
        }
    }

    /// Sends what the hub doesn't have. One it refuses is left out and the rest go on.
    func pushShared(_ client: HubClient) async throws {
        let sent = try await shared.send(hubNow: { client.hubNow() }) { records in
            if try await self.put(records, client) { return records }
            // It refuses a message as a whole: the others go on their own.
            var taken: [HubLibraryRecord] = []
            for record in records where records.count > 1 {
                if try await self.put([record], client) { taken.append(record) }
            }
            diag("hub", "library: the hub refused \(records.count - taken.count) record(s)")
            return taken
        }
        if sent > 0 { diag("hub", "library: sent \(sent) other change(s)") }
    }

    /// False: the hub refused them.
    private func put(_ records: [HubLibraryRecord], _ client: HubClient) async throws -> Bool {
        guard isSharing else { throw CancellationError() }
        do {
            try await client.libraryPut(records)
            return true
        } catch let error as HubError where error.code == HubErrorCode.badRequest {
            return false
        }
    }
}
