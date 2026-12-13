import Foundation
import OpenMusicCore

/// What Flow measured about the songs of a list. A song without sound of its own is measured as the copy that played or
/// was downloaded for it. Windows: SongBeats.cs.
nonisolated enum SongBeats {
    /// Which copy stands for a song: the downloaded one, else the last one that played.
    static func copies(plays: [PlayRecord], downloads: [DownloadedSong]) -> [String: String] {
        var copies: [String: String] = [:]
        for play in plays { if let original = play.track.extra["substituteFor"] { copies[original] = play.track.id } }
        for song in downloads { if let source = song.source { copies[song.id] = source.id } }
        return copies
    }

    static func info(_ id: String, copies: [String: String]) -> FlowInfo? {
        FlowAnalyzer.shared.cached(id: id) ?? copies[id].flatMap { FlowAnalyzer.shared.cached(id: $0) }
    }
}
