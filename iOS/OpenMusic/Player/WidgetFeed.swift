import OpenMusicCore
import SwiftUI
import UIKit
import WidgetKit

extension AppModel {
    /// The Home Screen widget: writes the song, whether it plays and its cover into the shared container whenever one of
    /// them changes, and has WidgetKit draw the widget anew. Looks every two seconds while music plays, and does nothing
    /// while nothing changes; paused, when the player changes.
    func followWidget() async {
        guard WidgetShelf.folder != nil else {
            diag("widget", "no shared container (\(WidgetShelf.group)), the widget stays empty")
            return
        }
        var shown: WidgetSnapshot?
        var seenWrites = widgetWrites
        var coverFor: String?
        // A song's cover that couldn't be loaded is tried again after a while (a few times), not every two seconds.
        var coverTried: (id: String, times: Int, again: Date)?
        // The app ends while a song plays (swiped away): the widget doesn't show it playing on.
        let ended = NotificationCenter.default.addObserver(forName: UIApplication.willTerminateNotification, object: nil, queue: .main) { _ in
            guard var last = WidgetShelf.read(), last.playing else { return }
            last.playing = false
            last.endsAt = nil
            if WidgetShelf.write(last) { WidgetCenter.shared.reloadTimelines(ofKind: WidgetShelf.kind) }
        }
        let wake = PlayerWake(player)
        defer {
            NotificationCenter.default.removeObserver(ended)
            wake.end()
        }
        while !Task.isCancelled {
            let track = player.current
            // The title first, the cover after it: on a slow connection the widget doesn't show the song before for as long
            // as the cover takes (audit 2026-12-20, BUG-33).
            publishWidget(coverFor: coverFor, shown: &shown, seenWrites: &seenWrites)
            if let track, coverFor != track.id {
                let tried = coverTried?.id == track.id ? coverTried : nil
                if tried.map({ $0.times < 4 && Date() >= $0.again }) ?? true {
                    let times = (tried?.times ?? 0) + 1
                    coverTried = (track.id, times, Date().addingTimeInterval(15 * Double(times)))
                    if await saveWidgetCover(track) {
                        coverFor = track.id
                        publishWidget(coverFor: coverFor, shown: &shown, seenWrites: &seenWrites)
                    }
                }
            }
            // Paused, nothing on the widget moves: it waits for the player to change (a cover that couldn't be loaded and
            // a new language come with the next look, at the latest after a minute; audit 2026-12-20, TECH-01).
            let playing = [.playing, .loading, .buffering].contains(player.state)
            await wake.wait(upTo: playing ? 2 : 60)
        }
    }

    /// The song, whether it plays and the cover's name, written for the widget when one of them changed.
    private func publishWidget(coverFor: String?, shown: inout WidgetSnapshot?, seenWrites: inout Int) {
        // A widget button wrote the shelf itself meanwhile (`showOnWidgetNow`).
        if widgetWrites != seenWrites {
            seenWrites = widgetWrites
            shown = WidgetShelf.read()
        }
        let snapshot = widgetSnapshot(coverFor: coverFor, endsNear: shown?.endsAt)
        if snapshot != shown, WidgetShelf.write(snapshot) {
            shown = snapshot
            WidgetCenter.shared.reloadTimelines(ofKind: WidgetShelf.kind)
        }
    }

    /// What the widget shows now: the cover only once it lies on the shelf for this song (`coverFor`). The time the song is
    /// about over (a slower tempo, buffering: some time to spare) stays `endsNear`, the one shown, while it moves by less
    /// than a few seconds, or the widget would be drawn anew every two seconds.
    private func widgetSnapshot(coverFor: String?, endsNear before: Date?) -> WidgetSnapshot {
        let track = player.current
        let playing = [.playing, .loading, .buffering].contains(player.state)
        var endsAt = playing ? player.duration.map { Date().addingTimeInterval(max(0, $0 - player.currentTime) * 1.25 + 30) } : nil
        if let endsAt0 = endsAt, let before, abs(endsAt0.timeIntervalSince(before)) < 20 { endsAt = before }
        let words = ["Play", "Pause", "Next", "Previous", "Your Mix", "Continue Listening"]
        return WidgetSnapshot(
            title: track?.displayTitle,
            artist: track?.artistLine,
            playing: playing,
            endsAt: endsAt,
            coverID: track?.id == coverFor ? coverFor : nil,
            words: Dictionary(uniqueKeysWithValues: words.map { ($0, String(localized: String.LocalizationValue($0), bundle: .app)) }))
    }

    /// A widget or Control Center button ran (`runFromButton`): what it changed goes on the shelf at once, not with the next
    /// look two seconds later. WidgetKit draws the widget anew as soon as the action returns.
    func showOnWidgetNow() {
        guard let before = WidgetShelf.read() else { return }
        let now = widgetSnapshot(coverFor: before.coverID, endsNear: before.endsAt)
        guard now != before, WidgetShelf.write(now) else { return }
        widgetWrites += 1
        WidgetCenter.shared.reloadTimelines(ofKind: WidgetShelf.kind)
    }

    /// The cover, small, where the widget finds it. False when there is none or it couldn't be loaded.
    private func saveWidgetCover(_ track: Track) async -> Bool {
        // From the app's own store first: a downloaded song's saved cover is there offline.
        guard let target = WidgetShelf.coverURL, let decoded = await Self.coverOnPhoneOrLoaded(track, pixels: 300) else { return false }
        let small = await Task.detached(priority: .utility) { () -> Data? in
            let image = UIImage(cgImage: decoded.cgImage)
            let side: CGFloat = 300
            let format = UIGraphicsImageRendererFormat()
            format.scale = 1
            // Square, its middle (a video's 16:9 cover isn't squeezed).
            let scale = side / max(1, min(image.size.width, image.size.height))
            let size = CGSize(width: image.size.width * scale, height: image.size.height * scale)
            return UIGraphicsImageRenderer(size: CGSize(width: side, height: side), format: format)
                .jpegData(withCompressionQuality: 0.85) { _ in
                    image.draw(in: CGRect(x: (side - size.width) / 2, y: (side - size.height) / 2, width: size.width, height: size.height))
                }
        }.value
        guard let small, player.current?.id == track.id else { return false }
        return (try? small.write(to: target, options: .atomic)) != nil
    }

    /// A song's cover as the app shows it: any size already on the phone (a downloaded song's saved one), else loaded.
    nonisolated static func coverOnPhoneOrLoaded(_ track: Track, pixels: Int, patience: ArtworkFiles.Patience = .once) async -> DecodedImage? {
        if let here = await ArtworkPipeline.shared.onPhone(track.artwork, pixels: pixels) { return here }
        guard let url = track.artwork?.shownURL(minPixels: pixels) else { return nil }
        return await ArtworkPipeline.shared.image(url, pixels: pixels, of: track.artwork, patience: patience)
    }
}
