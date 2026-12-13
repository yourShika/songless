import AVFoundation
import Foundation

/// The loudness of a saved file, for songs that came without it (`LoudnessMeter`). The whole song is decoded, which takes
/// about a second.
public enum LoudnessAnalyzer {
    /// dB above YouTube's reference, as `PlayableStream.loudnessDB`. Nil when the file can't be read or is silent.
    @concurrent public static func relativeDB(of url: URL) async -> Double? {
        let asset = AVURLAsset(url: url)
        guard let track = try? await asset.loadTracks(withMediaType: .audio).first, let reader = try? AVAssetReader(asset: asset) else { return nil }
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVLinearPCMBitDepthKey: 32,
            AVLinearPCMIsFloatKey: true,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
        ])
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { return nil }
        reader.add(output)
        guard reader.startReading() else { return nil }
        var meter: LoudnessMeter?
        var samples: [Float] = []
        while let buffer = output.copyNextSampleBuffer() {
            if Task.isCancelled { return nil }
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
        return reader.status == .failed ? nil : meter?.relativeDB
    }
}
