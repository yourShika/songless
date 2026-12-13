import OpenMusicCore
import SwiftUI

/// What the player keeps beside its queue: the earlier queues, each song's own tempo, start and end (Windows:
/// AppServices.Player.cs).
extension AppModel {
    /// At launch, before the queue is back: a song played right away has its tempo and start. Whatever changed while the
    /// files were read is kept and saved. Returns what went wrong reading them.
    func startPlayerExtras() async -> [FileProblem] {
        let folder = options.mock ? FileManager.default.temporaryDirectory : QueueStore.defaultURL.deletingLastPathComponent()
        let prefix = options.mock ? "openmusic-mock-" : ""
        let queues = EarlierQueueStore(url: folder.appendingPathComponent(prefix + "earlier-queues.json"))
        // Sample-data runs start without any, as their queue does.
        if options.mock { queues.save([]) }
        player.onQueueReplaced = { [weak self] kept in
            self?.show(Toast(text: String(localized: "Queue replaced", bundle: .app), symbol: "list.bullet",
                             undo: { [weak self] in self?.player.restoreEarlierQueue(kept.id) },
                             action: String(localized: "Previous Queue", bundle: .app)))
        }
        let tempoStore = SongRecordStore<SongTempo>(url: folder.appendingPathComponent(prefix + "speed.json"))
        let trimStore = SongRecordStore<SongTrim>(url: folder.appendingPathComponent(prefix + "trim.json"))
        if options.mock { tempoStore.save(SongRecords()); trimStore.save(SongRecords()) }
        let read = await queues.load()
        if player.setEarlierQueues(read.queues) { queues.save(player.earlierQueues) }
        player.onEarlierQueuesChanged = { [weak self] in
            queues.save($0)
            self?.suggestions.refreshPlaces()
        }
        let tempos = await tempoStore.load(), trims = await trimStore.load()
        let newer = player.addSavedSongRecords(tempos: tempos.records, trims: trims.records)
        if newer.tempos { tempoStore.save(player.tempos) }
        if newer.trims { trimStore.save(player.trims) }
        player.onTemposChanged = { tempoStore.save($0) }
        player.onTrimsChanged = { trimStore.save($0) }
        return [(FileProblem.Kind.earlierQueues, read.problem), (.tempos, tempos.problem), (.trims, trims.problem)]
            .compactMap { kind, problem in problem.map { FileProblem(kind: kind, problem: $0) } }
    }
}

/// Earlier Queues in the menu of Playing Next: what something new replaced, each one brought back with its place and
/// position. Nothing while there are none. Windows: SidePane.Queues.cs.
struct EarlierQueuesMenu: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let kept = model.player.earlierQueues
        if !kept.isEmpty {
            Menu("Earlier Queues", systemImage: "clock.arrow.circlepath") {
                ForEach(kept) { queue in
                    Button {
                        withAnimation { _ = model.player.restoreEarlierQueue(queue.id) }
                    } label: {
                        Text(verbatim: Self.title(queue))
                        Text("\(queue.currentIndex + 1) of \(queue.queue.count)")
                    }
                }
                Divider()
                Button("Clear Earlier Queues", systemImage: "trash", role: .destructive) { model.player.clearEarlierQueues() }
            }
        }
    }

    /// "Chill Mix · Blinding Lights": where it came from and the song it was left at.
    static func title(_ queue: EarlierQueue) -> String {
        let song = queue.current?.track.displayTitle ?? ""
        guard let source = queue.source, source.kind != .autoplay, !source.title.isEmpty else { return song }
        return "\(source.kind == .radio ? TitleNoise.display(source.title) : source.title) · \(song)"
    }
}
