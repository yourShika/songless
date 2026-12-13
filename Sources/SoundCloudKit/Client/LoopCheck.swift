import Foundation
import OpenMusicCore

/// Looks at the waveforms of long songs for uploads that hold the same song several times (`LoopedUploads`): right away
/// for one that is about to play, in the background for those in lists.
actor LoopCheck {
    static let shared = LoopCheck()

    private var asked: Set<String> = []
    private var waiting: [SCTrack] = []
    private var isWorking = false

    static func id(_ t: SCTrack) -> String { "\(ProviderID.soundcloud.rawValue):\(t.id.value)" }

    private static func fileLength(_ t: SCTrack) -> TimeInterval? { (t.fullDuration ?? t.duration).map { TimeInterval($0) / 1000 } }

    /// The song's length as it is played: one pass of a looped one.
    static func length(_ t: SCTrack) -> TimeInterval? { LoopedUploads.shared.pass(of: id(t)) ?? fileLength(t) }

    private static func isOpen(_ t: SCTrack) -> Bool {
        t.waveformUrl != nil && LoopedUploads.mayLoop(length: fileLength(t), title: t.title) && !LoopedUploads.shared.knows(id(t))
    }

    /// A song of a list, whenever there is time.
    nonisolated static func later(_ t: SCTrack) {
        guard isOpen(t) else { return }
        Task(priority: .utility) { await shared.add(t) }
    }

    private func add(_ t: SCTrack) async {
        guard asked.insert(t.id.value).inserted else { return }
        waiting.append(t)
        guard !isWorking else { return }
        isWorking = true
        while !waiting.isEmpty { await Self.look(waiting.removeFirst()) }
        isWorking = false
    }

    /// The song that plays next. Without an answer within a few seconds it plays as it is.
    nonisolated static func now(_ t: SCTrack) async {
        guard isOpen(t) else { return }
        await look(t)
    }

    private nonisolated static func look(_ t: SCTrack) async {
        struct Waveform: Decodable { let samples: [Double] }
        guard let raw = t.waveformUrl, let url = URL(string: raw.replacingOccurrences(of: ".png", with: ".json")), let length = fileLength(t) else { return }
        var request = URLRequest(url: url)
        request.timeoutInterval = 4
        guard let (data, response) = try? await HTTP.session.data(for: request), (response as? HTTPURLResponse)?.statusCode == 200,
              let wave = try? JSONDecoder().decode(Waveform.self, from: data) else {
            diag("soundcloud", "no waveform for \(t.id.value)")
            return
        }
        let pass = LoopedUploads.pass(in: wave.samples, length: length)
        let id = id(t)
        await MainActor.run {
            LoopedUploads.shared.put(id, pass: pass, keep: !TracklistStore.shared.isPrivate())
            guard let pass else { return }
            diag("soundcloud", "\(t.id.value) holds its song \(Int((length / pass).rounded())) times, \(Int(pass)) s each")
            LoopedUploads.shared.onFound?(id, pass)
        }
    }
}
