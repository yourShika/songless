import Foundation

/// A Canvas another of the listener's devices has cut.
public struct CanvasPiece: Sendable {
    /// The video it is from.
    public var videoID: String
    public var video: Data
    /// Where the chosen stretch begins in `video`, when there is more than that in it.
    public var start: TimeInterval?
    public var length: TimeInterval?
    /// Already cut to the slice the listener chose (an iPhone does that).
    public var isCropped: Bool

    public init(videoID: String, video: Data, start: TimeInterval? = nil, length: TimeInterval? = nil, isCropped: Bool = false) {
        self.videoID = videoID
        self.video = video
        self.start = start
        self.length = length
        self.isCropped = isCropped
    }
}

/// A Canvas as it is saved on this device, for another one.
public struct SavedCanvas: Sendable {
    public var file: URL
    public var videoID: String
    /// The name of the stretch, when the listener chose it.
    public var choice: String?
    public var isCropped: Bool

    public init(file: URL, videoID: String, choice: String? = nil, isCropped: Bool = false) {
        self.file = file
        self.videoID = videoID
        self.choice = choice
        self.isCropped = isCropped
    }
}
