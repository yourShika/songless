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
            isCaughtUp = false
        }
        // A new connection meanwhile: its own catch-up goes on from here.
        guard !catchingUp else { return }
        sharedWaits = false
        guard isSharing, client.connectionState == .connected else { return }
        do { try await push(client) } catch { diag("hub", "library send: \(error.localizedDescription)") }
    }

    /// Sends what the hub doesn't have. One it refuses is left out and the rest go on.
    func pushShared(_ client: HubClient) async throws {
        var isFull = false
        let sent = try await shared.send(hubNow: { client.hubNow() }, putBytes: { client.putBytes }) { records in
            let (taken, full) = try await self.putTogether(records, client, isFull: isFull)
            isFull = full
            return taken
        }
        if sent > 0 { diag("hub", "library: sent \(sent) other change(s)") }
        // Not everything is there: that isn't synced.
        if isFull { throw HubError(HubErrorCode.libraryFull) }
    }

    /// Returns the ones the hub took, and whether its library is full.
    private func putTogether(_ records: [HubLibraryRecord], _ client: HubClient, isFull: Bool = false) async throws -> (taken: [HubLibraryRecord], isFull: Bool) {
        var taken: [HubLibraryRecord] = []
        let full = try await HubLibraryPut.send([records], isFull: isFull) {
            guard self.isSharing else { throw CancellationError() }
            return try await self.putOnce($0, client)
        } taken: {
            taken += $0
        }
        return (taken, full)
    }

    /// Measurements (beats, silence) follow everything else a few at a time, and only over the local network; away from home
    /// they wait on this iPhone.
    func sendBulkLater(_ client: HubClient) {
        guard !sendingBulk, !sharedWaits, shared.hasBulk, reachesAtHome(client) else { return }
        sendingBulk = true
        Task { [weak self, weak client] in
            var more = true
            while more {
                try? await Task.sleep(for: SharedRecordStore.bulkPause)
                guard let self, let client, self.isSharing, client.connectionState == .connected, self.reachesAtHome(client) else { break }
                // Whatever runs now comes first.
                if self.catchingUp { continue }
                do {
                    more = try await self.shared.sendBulk(hubNow: { client.hubNow() }, putBytes: { client.putBytes }) { try await self.putTogether($0, client).taken }
                } catch {
                    diag("hub", "library: sending measurements: \(error.localizedDescription)")
                    more = false
                }
            }
            self?.sendingBulk = false
        }
    }
}
