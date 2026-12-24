import AVFoundation
import Foundation

/// The loudness of a saved file, for songs that came without it (`LoudnessMeter`). The whole song is decoded, which takes
/// about a second.
public enum LoudnessAnalyzer {
    /// dB above YouTube's reference, as `PlayableStream.loudnessDB`. Nil when the file can't be read or is silent.
    @concurrent public static func relativeDB(of url: URL) async -> Double? {
        var meter: LoudnessMeter?
        return await read(AVURLAsset(url: url), nil, into: &meter) ? meter?.relativeDB : nil
    }

    /// The same for one of the listener's own files. A long one is measured by a few pieces spread over it.
    @concurrent static func relativeDB(of stream: PlayableStream) async -> Double? {
        let asset = stream.makeAsset()
        var meter: LoudnessMeter?
        guard stream.isMeasuredByPieces else { return await read(asset, nil, into: &meter) ? meter?.relativeDB : nil }
        guard let length = try? await stream.measuredLength(asset) else { return nil }
        for start in pieces(of: length) {
            let range = CMTimeRange(start: CMTime(seconds: start, preferredTimescale: 48_000), duration: CMTime(seconds: piece, preferredTimescale: 48_000))
            guard await read(asset, range, into: &meter) else { return nil }
        }
        return meter?.relativeDB
    }

    static let piece: TimeInterval = 20

    /// Where the pieces of a long file begin: in the middle of each eighth of it.
    static func pieces(of length: TimeInterval) -> [TimeInterval] {
        (0..<8).map { max(0, length * (Double($0) + 0.5) / 8 - piece / 2) }
    }

    /// Adds the audio of `asset`, or a range of it, to `meter`. False when it can't be read.
    private static func read(_ asset: AVURLAsset, _ range: CMTimeRange?, into meter: inout LoudnessMeter?) async -> Bool {
        guard let track = try? await asset.loadTracks(withMediaType: .audio).first, let reader = try? AVAssetReader(asset: asset) else { return false }
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVLinearPCMBitDepthKey: 32,
            AVLinearPCMIsFloatKey: true,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
        ])
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { return false }
        reader.add(output)
        if let range { reader.timeRange = range }
        guard reader.startReading() else { return false }
        var samples: [Float] = []
        while let buffer = output.copyNextSampleBuffer() {
            if Task.isCancelled { return false }
            guard let format = CMSampleBufferGetFormatDescription(buffer),
                  let asbd = CMAudioFormatDescriptionGetStreamBasicDescription(format)?.pointee, asbd.mSampleRate > 0,
                  let block = CMSampleBufferGetDataBuffer(buffer) else { continue }
            if meter == nil { meter = LoudnessMeter(rate: asbd.mSampleRate, channels: Int(asbd.mChannelsPerFrame)) }
            let count = CMBlockBufferGetDataLength(block) / MemoryLayout<Float>.size
            guard count > 0 else { continue }
            if samples.count < count { samples = [Float](repeating: 0, count: count) }
            let copied = samples.withUnsafeMutableBytes { raw in
                CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: count * MemoryLayout<Float>.size, destination: raw.baseAddress!)
            }
            guard copied == kCMBlockBufferNoErr else { continue }
            samples.withUnsafeBufferPointer { meter?.add(UnsafeBufferPointer(rebasing: $0[..<count])) }
        }
        return reader.status != .failed
    }
}
