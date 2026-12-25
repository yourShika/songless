import AVFoundation
import Foundation
import OpenMusicCore

/// A Canvas from another of the listener's devices, before YouTube is asked (CanvasElsewhere.cs in the C# apps).
extension YouTubeMusicProvider {
    /// Asks the other devices for a song's Canvas: the song (`canvasKey`) and the name of the chosen stretch (nil: the one
    /// Songless finds). Set by the app.
    nonisolated(unsafe) public static var canvasElsewhere: (@Sendable (_ song: String, _ choice: String?) async -> CanvasPiece?)?

    /// Whether a song's Canvas (`canvasKey`) may still be looked for: asked before every request to YouTube or the other
    /// devices, also after the wait. False ends the lookup without a clip, and that is no miss. Nil: always. Set by the app.
    public static var canvasMayAsk: (@MainActor @Sendable (_ song: String) -> Bool)?

    static func mayAskCanvas(_ song: String) -> Bool { canvasMayAsk?(song) ?? true }

    /// The song's Canvas as it is saved here, for another device; nil when there is none, or it has to be looked for.
    public nonisolated static func savedCanvas(_ song: String) -> SavedCanvas? {
        switch CanvasChoices.choice(for: song) {
        case .off?:
            return nil
        case .video(let id, let start, let length, let pan)?:
            let file = chosenFile(id: id, start: start, length: length, pan: pan)
            guard FileManager.default.fileExists(atPath: file.path) else { return nil }
            return SavedCanvas(file: file, videoID: id, choice: file.deletingPathExtension().lastPathComponent, isCropped: CanvasCutter.crops(pan))
        case nil:
            // Not one whose picture is still to be looked at.
            guard let id = CanvasIndex.videoID(for: song), CanvasIndex.isTextChecked(id) else { return nil }
            let file = canvasFolder.appendingPathComponent("\(id).mp4")
            return FileManager.default.fileExists(atPath: file.path) ? SavedCanvas(file: file, videoID: id) : nil
        }
    }

    /// The clip Songless found for a song isn't its any more (one of the listener's files got another match): the next play
    /// looks again. A chosen one stays.
    public nonisolated static func forgetCanvas(_ song: String) {
        CanvasIndex.forget(song: song)
        CanvasMisses.forget(song)
    }

    /// The clip from another device, saved as if it had been cut here.
    nonisolated static func canvasFromElsewhere(_ key: String, chosen: CanvasChoice?) async -> CanvasClip? {
        guard let ask = canvasElsewhere, await mayAskCanvas(key) else { return nil }
        var target: URL?, pan = 0.0, wanted: String?
        if case .video(let id, let start, let length, let slice)? = chosen {
            target = chosenFile(id: id, start: start, length: length, pan: slice)
            pan = slice
            wanted = id
        }
        guard let piece = await ask(key, target?.deletingPathExtension().lastPathComponent), wanted == nil || piece.videoID == wanted else { return nil }
        // Turned down here before.
        if target == nil, CanvasStills.contains(piece.videoID) { return nil }
        let folder = canvasFolder
        let file = target ?? folder.appendingPathComponent("\(piece.videoID).mp4")
        let partial = folder.appendingPathComponent("elsewhere-\(UUID().uuidString).part.mp4")
        let staged = folder.appendingPathComponent("elsewhere-\(UUID().uuidString).mp4")
        defer {
            try? FileManager.default.removeItem(at: partial)
            try? FileManager.default.removeItem(at: staged)
        }
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            try piece.video.write(to: partial)
            var ready = partial
            // The others show the slice, an iPhone cuts it out; and Android keeps more than the stretch.
            if target != nil, !piece.isCropped, piece.start != nil || CanvasCutter.crops(pan) {
                let asset = AVURLAsset(url: partial)
                let whole = try await asset.load(.duration).seconds
                let start = piece.start ?? 0
                try await CanvasCutter.export(asset, start: start, length: min(piece.length ?? whole, whole - start), pan: pan, to: staged)
                ready = staged
            }
            try? FileManager.default.removeItem(at: file)
            try FileManager.default.moveItem(at: ready, to: file)
        } catch {
            diag("canvas", "a clip from another device couldn't be saved (\(error.localizedDescription))")
            return nil
        }
        if target == nil {
            CanvasIndex.remember(piece.videoID, for: key)
            // It was looked at there.
            CanvasIndex.markTextChecked(piece.videoID)
        }
        CanvasCutter.trim(folder)
        diag("canvas", "the clip of \(piece.videoID) came from another device")
        return .file(file)
    }
}

extension CanvasCutter {
    /// Whether a chosen place is far enough off the middle that the clip is cut to its slice.
    static func crops(_ pan: Double) -> Bool { abs(pan) > 0.02 }
}
