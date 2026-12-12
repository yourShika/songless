import AVFoundation
import Foundation

/// What the engine and AVPlayer know about the stream that plays, for Stream Info. No address is in it.
public struct StreamFacts: Sendable, Equatable {
    public var mimeType: String?
    /// The decoder's four letters ("aac "), once AVPlayer read the stream.
    public var fourLetters: String?
    /// Bits per second: the service's number, else the playlist's (HLS), else the file's.
    public var bitrate: Int?
    public var sampleRate: Double?
    public var channels: Int?
    public var loudnessDB: Double?
    public var duration: TimeInterval?
    /// Plays from a file on the phone.
    public var isFile = false
    /// Skip Silence's measurement of the song, once there is one.
    public var silence: SilenceInfo?
}

public extension AVPlaybackEngine {
    /// Nil while nothing is loaded. Reads what AVPlayer already has: no request of its own.
    func streamFacts() async -> StreamFacts? {
        guard let stream = activeStream else { return nil }
        var facts = StreamFacts(mimeType: stream.mimeType, bitrate: stream.bitrate, loudnessDB: stream.loudnessDB,
                                duration: stream.duration, isFile: stream.url.isFileURL, silence: activeSilence)
        guard let item = activePlayer.currentItem else { return facts }
        if facts.bitrate == nil, let indicated = item.accessLog()?.events.last?.indicatedBitrate, indicated > 0 {
            facts.bitrate = Int(indicated)
        }
        // Loaded with the item once it is ready; before that it would wait for the network.
        guard item.status == .readyToPlay,
              let track = item.tracks.lazy.compactMap(\.assetTrack).first(where: { $0.mediaType == .audio }) else { return facts }
        if let format = try? await track.load(.formatDescriptions).first {
            facts.fourLetters = Self.letters(format.mediaSubType.rawValue)
            if let basic = format.audioStreamBasicDescription {
                facts.sampleRate = basic.mSampleRate > 0 ? basic.mSampleRate : nil
                facts.channels = basic.mChannelsPerFrame > 0 ? Int(basic.mChannelsPerFrame) : nil
            }
        }
        if facts.bitrate == nil, let rate = try? await track.load(.estimatedDataRate), rate > 0 { facts.bitrate = Int(rate) }
        return facts
    }

    /// A four-character code as its letters.
    private static func letters(_ code: FourCharCode) -> String? {
        String(bytes: [24, 16, 8, 0].map { UInt8(truncatingIfNeeded: code >> UInt32($0)) }, encoding: .ascii)
    }
}
