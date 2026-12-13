import Testing
@testable import SonglessLogic

/// The same cases as Windows' StreamTextTests.
@Suite struct StreamTextTests {
    @Test(arguments: [
        ("audio/webm; codecs=\"opus\"", nil, "Opus"),
        ("audio/mp4; codecs=\"mp4a.40.2\"", nil, "AAC"),
        ("audio/mp4; codecs=\"mp4a.40.5\"", nil, "HE-AAC"),
        ("audio/mpeg", nil, "MP3"),
        ("audio/mp4", nil, "AAC"),
        ("AUDIO/WAV", nil, "PCM"),
        (nil, "mp4a", "AAC"),
        (nil, "aac ", "AAC"),
        (nil, ".mp3", "MP3"),
        ("application/vnd.apple.mpegurl", "aac ", "AAC"), // a playlist of pieces: only the decoder knows
        ("application/vnd.apple.mpegurl", nil, nil),
        (nil, nil, nil),
    ] as [(String?, String?, String?)])
    func codecs(mime: String?, four: String?, name: String?) {
        #expect(StreamText.codec(mimeType: mime, fourLetters: four) == name)
    }

    @Test func bitrates() {
        #expect(StreamText.kbps(bitrate: 129_478) == 129)
        #expect(StreamText.kbps(bitrate: nil, bytes: 3_200_000, seconds: 200) == 128)
        #expect(StreamText.kbps(bitrate: 160_000, bytes: 1, seconds: 1) == 160) // what the service says comes first
        #expect(StreamText.kbps(bitrate: nil) == nil)
        #expect(StreamText.kbps(bitrate: 0, bytes: 0, seconds: 0) == nil)
        #expect(StreamText.kbps(bitrate: nil, bytes: 5000, seconds: nil) == nil)
    }

    @Test func adjustments() {
        #expect(StreamText.adjustmentDB(loudnessDB: 3.24) == -3.2)
        #expect(StreamText.adjustmentDB(loudnessDB: -2.5) == 2.5)
        #expect(StreamText.adjustmentDB(loudnessDB: -20) == 6)
        #expect(StreamText.adjustmentDB(loudnessDB: 30) == -12)
        #expect(StreamText.adjustmentDB(loudnessDB: 0.01) == 0)
        #expect(StreamText.adjustmentDB(loudnessDB: nil) == nil)
        #expect(StreamText.adjustmentDB(loudnessDB: .nan) == nil)
    }

    /// A quiet song at full volume stays as it is; a lower volume leaves room.
    @Test func noLouderThanFull() {
        #expect(StreamText.roomDB(volume: 1) == 0)
        #expect(StreamText.adjustmentDB(loudnessDB: -4, roomDB: StreamText.roomDB(volume: 1)) == 0)
        #expect(StreamText.adjustmentDB(loudnessDB: -4, roomDB: StreamText.roomDB(volume: 0.8)) == 1.9)
        #expect(StreamText.adjustmentDB(loudnessDB: -4, roomDB: StreamText.roomDB(volume: 0.5)) == 4)
        #expect(StreamText.adjustmentDB(loudnessDB: -4, roomDB: StreamText.roomDB(volume: 0)) == 4)
        #expect(StreamText.adjustmentDB(loudnessDB: 4, roomDB: StreamText.roomDB(volume: 1)) == -4)
        #expect(StreamText.adjustmentDB(loudnessDB: nil, roomDB: 0) == nil)
    }
}
