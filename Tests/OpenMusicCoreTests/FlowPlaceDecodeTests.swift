import AVFoundation
import Foundation
import Testing
@testable import OpenMusicCore

/// A piece out of the middle of a song has to lie where the player plays it: the beats around a chosen place are laid on each
/// other by it.
struct FlowPlaceDecodeTests {
    /// Clicks 0.37 s apart, so that one a beat off is noticed, in a file of the given kind.
    private static let gap = 0.37, length = 40.0

    private static func clicks(_ kind: AudioFormatID, _ ending: String) throws -> URL {
        let rate = 44100.0, url = FileManager.default.temporaryDirectory.appendingPathComponent("clicks-\(UUID().uuidString).\(ending)")
        let file = try AVAudioFile(forWriting: url, settings: [AVFormatIDKey: kind, AVSampleRateKey: rate, AVNumberOfChannelsKey: 1])
        let frames = AVAudioFrameCount(rate * length)
        let buffer = try #require(AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: frames))
        buffer.frameLength = frames
        let samples = try #require(buffer.floatChannelData)[0]
        for i in 0..<Int(frames) {
            let since = (Double(i) / rate).truncatingRemainder(dividingBy: gap)
            samples[i] = since < 0.01 ? Float(0.8 * sin(2 * .pi * 1500 * since) * (1 - since / 0.01)) : 0
        }
        try file.write(from: buffer)
        return url
    }

    /// Where the clicks begin (s of the song).
    private static func found(_ samples: [Float], from: TimeInterval) -> [TimeInterval] {
        var found: [TimeInterval] = []
        for (i, x) in samples.enumerated() where abs(x) > 0.25 {
            let at = from + Double(i) / FlowAnalyzer.rate
            if found.last.map({ at - $0 > 0.1 }) ?? true { found.append(at) }
        }
        return found
    }

    @Test(arguments: [(kAudioFormatMPEG4AAC, "m4a"), (kAudioFormatAppleLossless, "m4a")])
    func aPieceOfAFileLiesWhereItIsPlayed(_ kind: AudioFormatID, _ ending: String) async throws {
        let url = try Self.clicks(kind, ending)
        defer { try? FileManager.default.removeItem(at: url) }
        for from in [0.0, 12.345, 29.9] {
            let samples = try await FlowAnalyzer.decode(url, from: from, to: from + 10)
            #expect(abs(samples.count - Int(10 * FlowAnalyzer.rate)) <= 1)
            let clicks = Self.found(samples, from: from)
            #expect(clicks.count >= 25)
            for at in clicks.dropFirst() {
                let off = at - (at / Self.gap).rounded() * Self.gap
                #expect(abs(off) < 0.005, "from \(from): \(at)")
            }
        }
    }

    /// The end of the song: what there is.
    @Test func aPieceThatRunsOverTheEnd() async throws {
        let url = try Self.clicks(kAudioFormatAppleLossless, "m4a")
        defer { try? FileManager.default.removeItem(at: url) }
        let samples = try await FlowAnalyzer.decode(url, from: Self.length - 4, to: Self.length + 6)
        #expect(abs(Double(samples.count) / FlowAnalyzer.rate - 4) < 0.05)
    }
}
