import Foundation

/// What the analyzers ask and tell the app about other devices' measurements (hub, collections `beats` and `silence`).
/// Songs go by the id of the audio that plays. Called from any thread.
public struct MeasurementHooks<Info: Sendable>: Sendable {
    /// Another device's measurement of a song that wasn't measured here.
    public var others: @Sendable (_ audioID: String) -> Info?
    /// The same for showing only (`FlowAnalyzer.shown`).
    public var othersToShow: @Sendable (_ audioID: String) -> Info?
    /// A song was measured here.
    public var onMeasured: @Sendable (_ audioID: String, Info) -> Void

    public init(others: @escaping @Sendable (String) -> Info?, othersToShow: @escaping @Sendable (String) -> Info?,
                onMeasured: @escaping @Sendable (String, Info) -> Void) {
        self.others = others
        self.othersToShow = othersToShow
        self.onMeasured = onMeasured
    }
}

extension DownloadStore {
    /// The id of the audio that plays for a song: a download's may come from another service, and Spotify has none here.
    public func audioID(of track: Track) -> String? {
        if let song = song(playing: track) { return song.audioID }
        return track.provider == .spotify ? nil : track.id
    }
}

extension DownloadedSong {
    /// The id of the song whose audio the file holds.
    public var audioID: String? {
        if let source { return source.id }
        return track.provider == .spotify ? nil : track.id
    }
}
