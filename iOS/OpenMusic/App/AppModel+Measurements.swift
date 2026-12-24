import Foundation
import OpenMusicCore
import SonglessHubKit
import SonglessLogic

/// Beats and silence that another device measured aren't fetched and measured again here, and the other way round
/// (collections `beats` and `silence`). Windows: AppServices.Sharing.cs.
extension AppModel {
    func startMeasurementSharing() {
        guard !options.mock else { return }
        let shared = MeasurementSharing(sharedRecords, device: Measured.iPhone) { id in
            FlowAnalyzer.shared.own(id).map { BeatsRecord($0, by: Measured.iPhone) }
        }
        sharing.measurements = shared
        FlowAnalyzer.shared.share(MeasurementHooks(others: { shared.beats(of: $0).map(FlowInfo.init) }, othersToShow: { shared.shownBeats(of: $0).map(FlowInfo.init) },
                                                   onMeasured: { id, info in
            guard !id.hasPrefix("spotify:") else { return }
            Task { @MainActor in shared.share(id, beats: BeatsRecord(info, by: Measured.iPhone), silence: nil) }
        }))
        SilenceAnalyzer.shared.share(MeasurementHooks(others: { shared.silence(of: $0).map(SilenceInfo.init) }, othersToShow: { _ in nil },
                                                      onMeasured: { id, info in
            Task { @MainActor in shared.share(id, beats: nil, silence: SilenceRecord(info, by: Measured.iPhone)) }
        }))
    }

    /// What was measured before the others knew of it goes out when the song plays.
    func shareMeasurements(of track: Track) {
        guard let shared = sharing.measurements, let id = DownloadStore.shared.audioID(of: track) else { return }
        shared.share(id, beats: FlowAnalyzer.shared.own(id).map { BeatsRecord($0, by: Measured.iPhone) },
                     silence: SilenceAnalyzer.shared.own(track).map { SilenceRecord($0, by: Measured.iPhone) })
    }
}

extension BeatsRecord {
    nonisolated init(_ info: FlowInfo, by device: String) {
        func record(_ grid: BeatGrid?) -> GridRecord? {
            grid.map { GridRecord(bpm: $0.bpm, firstBeat: $0.firstBeat, barPhase: $0.barPhase, confidence: $0.confidence, energy: $0.energy, bands: $0.bands,
                                   chroma: $0.chroma, barSure: $0.barSure) }
        }
        self.init(by: device, intro: record(info.introBefore ?? info.intro), tail: record(info.tailBefore ?? info.tail), lead: info.lead, length: info.length,
                  analyzer: info.analyzer, introNow: info.introBefore == nil ? nil : record(info.intro), tailNow: info.tailBefore == nil ? nil : record(info.tail))
        // Measured by the analyzer before: only for this device.
        if !info.isDetailed { v = Measured.beatsVersion - 1 }
    }
}

extension FlowInfo {
    nonisolated init(_ record: BeatsRecord) {
        func grid(_ record: GridRecord?) -> BeatGrid? {
            record?.values.map { BeatGrid(bpm: $0.bpm, firstBeat: $0.firstBeat, barPhase: $0.barPhase, confidence: $0.confidence, energy: $0.energy, bands: $0.bands,
                                           chroma: $0.chroma, barSure: $0.barSure) }
        }
        self.init(intro: grid(record.introNow ?? record.intro), tail: grid(record.tailNow ?? record.tail), lead: max(0, record.lead ?? 0),
                  length: record.length.flatMap { $0 > 0 ? $0 : nil }, analyzer: record.analyzer, introBefore: record.introNow == nil ? nil : grid(record.intro),
                  tailBefore: record.tailNow == nil ? nil : grid(record.tail))
    }
}

extension SilenceRecord {
    nonisolated init(_ info: SilenceInfo, by device: String) {
        self.init(by: device, leading: info.leading, trailing: info.trailing, soundEnd: info.soundEnd, length: info.length)
    }
}

extension SilenceInfo {
    nonisolated init(_ record: SilenceRecord) {
        self.init(leading: record.leading ?? 0, trailing: record.trailing, soundEnd: record.soundEnd, length: record.length)
    }
}
