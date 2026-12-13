import Foundation
import OpenMusicCore
import SonglessHubKit

/// "Get Downloads From Your Devices": on until it's turned off, and nothing happens before this iPhone is paired with a hub.
nonisolated enum SongsFromDevices {
    static let key = "downloads.fromDevices"
    static var isOn: Bool { UserDefaults.standard.object(forKey: key) as? Bool ?? true }
}

/// Downloaded songs from device to device over the hub (hub/PROTOCOL.md 7b; HubService.Songs.cs on Windows): this iPhone takes
/// what the PC has downloaded and gives its own, while Songless is open. Only at home and only encrypted.
extension HubSession {
    /// What this iPhone plays from a file: no Opus, no WebM.
    private static let songFormats = ["m4a", "mp3", "aac", "wav"]

    struct DeviceSong {
        var file: FetchedSong
        /// The song whose audio it is, when that isn't the song asked for.
        var source: Track?
        /// The device's kind (`HubDeviceKind`).
        var device: String
    }

    /// Over the local network and with TLS.
    private func isAtHome(_ client: HubClient) -> Bool {
        client.address.scheme == "https" && client.address.host().map(HubAddress.isLocal(host:)) == true && model?.downloads.isExpensive == false
    }

    /// The devices that can give songs now, the PC first. Not in the background without music: iOS suspends Songless there, and
    /// the file with it (`DownloadCenter.devicesOutOfReach`).
    private var songGivers: [HubDeviceView] {
        guard SongsFromDevices.isOn, keepsRunning, let client, client.connectionState == .connected, client.hasSongFiles, isAtHome(client) else { return [] }
        let givers = client.otherDevices.filter { $0.online && $0.commands?.contains(SongFiles.gives) == true }
        return givers.filter { $0.kind == HubDeviceKind.pc } + givers.filter { $0.kind != HubDeviceKind.pc }
    }

    var hasSongGivers: Bool { !songGivers.isEmpty }

    /// Fetches the song's file from another device into `file`; nil when none has it. `progress` (the device's kind, how much
    /// of the file) says false when the song isn't wanted any more.
    func fetchSong(_ track: Track, to file: URL, progress: @escaping @MainActor (String, Double) -> Bool) async -> DeviceSong? {
        for device in songGivers {
            guard let client else { return nil }
            let kind = device.kind
            do {
                let got = try await SongFileFetcher.fetch(from: device.id, song: track.id, formats: Self.songFormats, to: file,
                                                          progress: { fraction in _ = await progress(kind, fraction) }, ask: { ask in
                    // Before each part, also while it waits for the connection.
                    if ask.offset > 0, await !progress(kind, -1) { throw CancellationError() }
                    return try await client.askSong(ask)
                })
                let source = got.source.flatMap(Track.init(hub:))
                // Spotify's own audio is never in a file: without the copy's name it can't be played later.
                guard source != nil || track.provider != .spotify else { continue }
                return DeviceSong(file: got, source: source, device: kind)
            } catch let error as SongFileError {
                if error.reason != SongFileReason.notThere { diag("hub", "a song didn't come from another device (\(error.reason)): \(error.message)") }
            } catch is CancellationError {
                return nil
            } catch {
                diag("hub", "a song didn't come from another device: \(error.localizedDescription)")
            }
        }
        return nil
    }

    /// Gives this iPhone's downloads to the other devices.
    func giveSongs(_ client: HubClient) {
        let giver = SongFileGiver(find: { id in
            guard let song = DownloadStore.shared.giving(id) else { return nil }
            let audio = song.source ?? song.track
            return GivenSong(file: DownloadStore.shared.fileURL(song.file), format: (song.file as NSString).pathExtension,
                             source: audio.id == id ? nil : await HubTrack(audio), durationMs: song.duration.map { Int64($0 * 1000) },
                             loudnessDb: song.loudnessDB)
        }, isOn: { [weak self, weak client] in
            await MainActor.run {
                guard let self, let client else { return false }
                return SongsFromDevices.isOn && self.isAtHome(client)
            }
        })
        client.songHandler = { asked in
            if asked.offset == 0 { diag("hub", "another device asks for a downloaded song") }
            return await giver.answer(asked)
        }
    }

    /// "From your PC"; nil when it came from its service.
    static func fromDevice(_ kind: String?) -> String? {
        switch kind {
        case nil: nil
        case HubDeviceKind.pc?, HubDeviceKind.mac?: String(localized: "From your PC", bundle: .app)
        case HubDeviceKind.iPhone?: String(localized: "From your iPhone", bundle: .app)
        default: String(localized: "From your other device", bundle: .app)
        }
    }
}

extension DownloadStore {
    /// A downloaded song by its own id, or one whose file holds the audio asked for.
    nonisolated func giving(_ id: String) -> DownloadedSong? {
        guard let song = song(id) ?? all.first(where: { $0.source?.id == id }),
              FileManager.default.fileExists(atPath: fileURL(song.file).path) else { return nil }
        return song
    }
}
