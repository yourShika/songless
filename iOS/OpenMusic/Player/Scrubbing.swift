import OpenMusicCore
import SwiftUI
import UIKit

/// Dragging a progress bar (this iPhone's and another device's). A touch changes nothing: the position follows once the
/// finger moves sideways, by as much as it moves (`ScrubDrag`), and the song seeks when it lifts. A pan like the cover's
/// (`CoverSwipe`): a swipe up or down that starts on the bar stays the page's (scrolling to the lyrics card) and the
/// full-screen cover's (closing).
struct ScrubPan: UIGestureRecognizerRepresentable {
    @Binding var drag: ScrubDrag?
    /// Where the song is now, 0 to 1.
    let position: Double
    let width: CGFloat
    /// False while the song's length isn't known.
    let enabled: Bool
    /// In Now Playing: a flick down that only began sideways closes it, as anywhere else, and seeks nowhere.
    var closing: SwipeDownToClose?
    let seek: (Double) -> Void

    func makeCoordinator(converter: CoordinateSpaceConverter) -> Coordinator { Coordinator() }

    func makeUIGestureRecognizer(context: Context) -> UIPanGestureRecognizer {
        let pan = UIPanGestureRecognizer()
        pan.delegate = context.coordinator
        pan.maximumNumberOfTouches = 1
        context.coordinator.enabled = enabled
        return pan
    }

    func updateUIGestureRecognizer(_ pan: UIPanGestureRecognizer, context: Context) {
        context.coordinator.enabled = enabled
    }

    func handleUIGestureRecognizerAction(_ pan: UIPanGestureRecognizer, context: Context) {
        let dx = pan.translation(in: nil).x
        switch pan.state {
        case .began:
            closing?.isTaken = true
            context.coordinator.drag = ScrubDrag(from: position, at: dx)
            drag = context.coordinator.drag
        case .changed:
            closing?.isTaken = true
            context.coordinator.drag?.move(dx: dx, width: width)
            drag = context.coordinator.drag
        case .ended:
            context.coordinator.drag?.move(dx: dx, width: width)
            let last = context.coordinator.drag
            context.coordinator.drag = nil
            drag = nil
            let t = pan.translation(in: nil)
            if let closing, closing.isPageNearTop, PlayerSwipe.flicksDown(dx: t.x, dy: t.y, speed: pan.velocity(in: nil).y) {
                closing.finish(from: pan.view)
                return
            }
            if enabled, let last { seek(last.fraction) }
        case .cancelled, .failed:
            // Taken away by the system (an alert, a call): the bar goes back to the song.
            context.coordinator.drag = nil
            drag = nil
        default:
            break
        }
    }

    final class Coordinator: NSObject, UIGestureRecognizerDelegate {
        var enabled = false
        var drag: ScrubDrag?

        func gestureRecognizerShouldBegin(_ recognizer: UIGestureRecognizer) -> Bool {
            guard enabled, let pan = recognizer as? UIPanGestureRecognizer else { return false }
            var t = pan.translation(in: nil)
            if abs(t.x) + abs(t.y) < 1 { t = pan.velocity(in: nil) }
            return ScrubDrag.isSideways(dx: t.x, dy: t.y)
        }

        /// The page's scrolling and the cover's drag-down wait the moment it takes to read the direction.
        func gestureRecognizer(_ recognizer: UIGestureRecognizer, shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool {
            other is UIPanGestureRecognizer && other !== recognizer
        }
    }
}

extension View {
    /// Makes the bar (`ScrubBar.height` high, drawn by this view) draggable. Its touch area is 44 pt high and reaches down
    /// over the times under the bar, never up into what is above it (the last row of Playing Next). The layout still
    /// gives it the bar's height.
    func scrubbing(_ drag: Binding<ScrubDrag?>, from position: Double, width: CGFloat, enabled: Bool, closing: SwipeDownToClose?,
                   seek: @escaping (Double) -> Void) -> some View {
        frame(height: ScrubBar.height)
            .frame(height: 44, alignment: .top)
            .contentShape(.rect)
            .gesture(ScrubPan(drag: drag, position: position, width: width, enabled: enabled, closing: closing, seek: seek))
    }

    /// Around the bar's GeometryReader: room for the touch area, the bar's height in the layout. Put
    /// `allowsHitTesting(false)` on the times under it.
    func scrubBarHeight() -> some View { frame(height: 44).padding(.bottom, ScrubBar.height - 44) }
}

enum ScrubBar {
    static let height: CGFloat = 22
}
