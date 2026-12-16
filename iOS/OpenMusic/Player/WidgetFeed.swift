import OpenMusicCore
import SwiftUI
import UIKit
import WidgetKit

extension AppModel {
    /// The Home Screen widget: writes the song, whether it plays and its cover into the shared container whenever one of
    /// them changes, and has WidgetKit draw the widget anew. Looks every two seconds and does nothing while nothing changes.
    func followWidget() async {
        guard WidgetShelf.folder != nil else {
            diag("widget", "no shared container (\(WidgetShelf.group)), the widget stays empty")
            return
        }
        var shown: WidgetSnapshot?
        var coverFor: String?
        // A song's cover is fetched once: one that can't be loaded isn't downloaded again every two seconds.
        var coverTried: String?
        while !Task.isCancelled {
            let track = player.current
            if let track, coverTried != track.id {
                coverTried = track.id
                if await saveWidgetCover(track) { coverFor = track.id }
            }
            let words = ["Play", "Pause", "Next", "Previous", "Your Mix", "Continue Listening"]
            let snapshot = WidgetSnapshot(
                title: track?.displayTitle,
                artist: track?.artistLine,
                playing: [.playing, .loading, .buffering].contains(player.state),
                coverID: track?.id == coverFor ? coverFor : nil,
                words: Dictionary(uniqueKeysWithValues: words.map { ($0, String(localized: String.LocalizationValue($0), bundle: .app)) }))
            if snapshot != shown, WidgetShelf.write(snapshot) {
                shown = snapshot
                WidgetCenter.shared.reloadTimelines(ofKind: WidgetShelf.kind)
            }
            try? await Task.sleep(for: .seconds(2))
        }
    }

    /// The cover, small, where the widget finds it. False when there is none or it couldn't be loaded.
    private func saveWidgetCover(_ track: Track) async -> Bool {
        guard let url = track.artwork?.url(minPixels: 300), let target = WidgetShelf.coverURL,
              let data = try? await HTTP.session.data(from: url).0 else { return false }
        let small = await Task.detached(priority: .utility) { () -> Data? in
            guard let image = UIImage(data: data) else { return nil }
            let side: CGFloat = 300
            let format = UIGraphicsImageRendererFormat()
            format.scale = 1
            return UIGraphicsImageRenderer(size: CGSize(width: side, height: side), format: format)
                .jpegData(withCompressionQuality: 0.85) { _ in image.draw(in: CGRect(x: 0, y: 0, width: side, height: side)) }
        }.value
        guard let small, player.current?.id == track.id else { return false }
        return (try? small.write(to: target, options: .atomic)) != nil
    }
}
