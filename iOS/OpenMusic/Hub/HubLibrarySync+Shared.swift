import Foundation
import OpenMusicCore
import SonglessHubKit

/// The collections of `SharedRecordStore` (folders, where playlists stand…) on the hub. Playlists, plays and transitions
/// keep their own code in `HubLibrarySync`. Windows: HubService.Shared.cs.
extension HubLibrarySync {
    /// After the catch-up, once after an update that knows new collections: what the hub had in them before this iPhone
    /// took part. That is the whole library, page by page; playlists, plays and transitions come and go meanwhile. Broken
    /// off, the next connection goes on where this one stopped.
    func readShared(_ client: HubClient) async {
        do {
            try await shared.catchUp(hub: hubID) { since in
                let page = try await client.librarySync(since: since)
                guard self.isSharing else { throw CancellationError() }
                return page
            }
        } catch {
            diag("hub", "library: reading the other collections: \(error.localizedDescription)")
        }
        // A new connection meanwhile: its own catch-up goes on from here.
        guard !catchingUp else { return }
        sharedWaits = false
        guard isSharing, client.connectionState == .connected else { return }
        do { try await push(client) } catch { diag("hub", "library send: \(error.localizedDescription)") }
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
