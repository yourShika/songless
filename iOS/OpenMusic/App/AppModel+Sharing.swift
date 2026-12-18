import Foundation
import OpenMusicCore
import SonglessHubKit
import YouTubeMusicKit

/// What has a store of its own and is the same on every device all the same, tied to its collection of small records: each
/// song's tempo, start and end, the Canvases chosen by hand, the equalizer. Windows: AppServices.Sharing.cs.
@MainActor
final class SettingSharing {
    static let sameEqualizerKey = "eq.allDevices"

    var tempos: SongRecordSharing<SpeedRecord>?
    var trims: SongRecordSharing<TrimRecord>?
    var canvases: CanvasSharing?
    var equalizer: EqualizerSharing?
    var measurements: MeasurementSharing?
}

extension AppModel {
    /// After the player's files were read: `saveTempos` and `saveTrims` write them.
    func startSharing(saveTempos: @escaping @MainActor (SongRecords<SongTempo>) -> Void, saveTrims: @escaping @MainActor (SongRecords<SongTrim>) -> Void) {
        func dated<Value, Record>(_ records: SongRecords<Value>, _ convert: (Value) -> Record) -> [String: SharedCollection<Record>.Dated] {
            records.removed.mapValues { .init(nil, at: $0) }.merging(records.records.mapValues { .init(convert($0.data), at: $0.at) }) { _, record in record }
        }
        let player = player
        let tempos = { (records: SongRecords<SongTempo>) in dated(records) { SpeedRecord(rate: $0.rate, keepPitch: $0.keepPitch) } }
        let trims = { (records: SongRecords<SongTrim>) in
            dated(records) { TrimRecord(startMs: $0.startMs.map(Int64.init), endMs: $0.endMs.map(Int64.init)) }
        }
        let sharedTempos = SongRecordSharing(sharedRecords[.speed], here: tempos(player.tempos)) { changes in
            var all = player.tempos
            guard all.take(changes.compactMapValues { change in
                guard let record = change.value else { return (nil, change.at) }
                return record.rate.map { (SongTempo(rate: $0, keepPitch: record.keepPitch ?? true), change.at) }
            }) else { return }
            player.setSongRecords(tempos: all)
            saveTempos(all)
        }
        let sharedTrims = SongRecordSharing(sharedRecords[.trim], here: trims(player.trims)) { changes in
            var all = player.trims
            guard all.take(changes.compactMapValues { change in
                guard let record = change.value else { return (nil, change.at) }
                let trim = SongTrim(startMs: record.startMs.flatMap(Int.init(exactly:)), endMs: record.endMs.flatMap(Int.init(exactly:)))
                return trim.isEmpty ? nil : (trim, change.at)
            }) else { return }
            player.setSongRecords(trims: all)
            saveTrims(all)
        }
        player.onTemposChanged = { saveTempos($0); sharedTempos.push(tempos($0)) }
        player.onTrimsChanged = { saveTrims($0); sharedTrims.push(trims($0)) }
        sharing.tempos = sharedTempos
        sharing.trims = sharedTrims

        // Remember per Output Device: each output's own equalizer.
        Equalizer.shared.onChange = { OutputEqualizers.shared.changed() }
        OutputEqualizers.shared.start()
        // Sample data has no choices and no equalizer of its own to share.
        guard !options.mock else { return }
        sharing.canvases = CanvasSharing(sharedRecords[.canvas], here: { CanvasChoices.saved.compactMapValues { try? HubJSON.from($0) } },
                                         take: { [weak self] in self?.takeSharedCanvases($0) },
                                         isReadable: { (try? $0.decode(CanvasChoice.self))?.isPlausible == true })
        let equalizer = Equalizer.shared
        let shared = EqualizerSharing(sharedRecords[.setting], isOn: { UserDefaults.standard.bool(forKey: SettingSharing.sameEqualizerKey) },
                                      here: { EqualizerRecord(on: equalizer.isOn, preset: equalizer.preset?.rawValue, gains: equalizer.gains) },
                                      take: { record in
            if let gains = record.gains, equalizer.take(isOn: record.on == true, gains: gains, preset: record.preset) { diag("eq", "taken from another device") }
        })
        sharing.equalizer = shared
        equalizer.onChange = {
            shared.changed()
            OutputEqualizers.shared.changed()
        }
        startMeasurementSharing()
    }

    /// Canvases chosen on another device; nil: back to automatic. As a restored backup's, the chosen stretch is cut when the
    /// song plays.
    private func takeSharedCanvases(_ choices: [String: HubJSON?]) {
        let automatic = choices.filter { $0.value == nil }.map(\.key)
        for song in automatic { CanvasChoices.set(nil, for: song) }
        restoreCanvasChoices(choices.compactMapValues { $0.flatMap { try? $0.decode(CanvasChoice.self) } }, alsoChanged: Set(automatic))
        diag("canvas", "\(choices.count) choice(s) from another device")
    }
}
