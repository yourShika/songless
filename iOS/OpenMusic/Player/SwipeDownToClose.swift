import OpenMusicCore
import SwiftUI
import UIKit
import UIKit.UIGestureRecognizerSubclass

/// Closing Now Playing with a swipe down. The system does it: the zoom's own drag, with the player following the finger.
/// It leaves some swipes out, though: one that finds the page a few points off its top or still settling only scrolls
/// it, and one the cover or the progress bar took for sideways at its first points never reaches it. Those are watched
/// here, without taking part in any gesture, and close the player when the finger lifts.
@MainActor
final class SwipeDownToClose {
    var close: () -> Void = {}
    /// How far the page is scrolled down; 0 where nothing scrolls under the finger.
    var pageOffset: CGFloat = 0
    /// The cover or the progress bar has this drag, and says itself what comes of it.
    var isTaken = false

    var isPageNearTop: Bool { PlayerSwipe.isNearTop(pageOffset) }

    /// Closes, unless the system is closing (or going back from it) itself: two at once is asking for trouble. Looks a
    /// turn later, as the system's drag may begin with the same last points.
    func finish(from view: UIView?) {
        let screen = Self.screen(of: view)
        Task { @MainActor [self] in
            if let screen, screen.isBeingPresented || screen.isBeingDismissed || screen.transitionCoordinator != nil
                || screen.presentedViewController != nil { return }
            close()
        }
    }

    /// The presented view controller a view is in.
    static func screen(of view: UIView?) -> UIViewController? {
        var responder: UIResponder? = view
        while let next = responder, !(next is UIViewController) { responder = next.next }
        var screen = responder as? UIViewController
        while let parent = screen?.parent { screen = parent }
        return screen
    }
}

extension EnvironmentValues {
    /// Set inside Now Playing, where a swipe down closes.
    @Entry var swipeDownToClose: SwipeDownToClose? = nil
}

extension View {
    /// A swipe down that starts here closes Now Playing, also where the system lets it pass. For the parts that don't
    /// scroll by themselves: lyrics and Playing Next stay with the system, which closes from their top.
    func closesOnSwipeDown() -> some View { modifier(ClosesOnSwipeDown()) }
}

private struct ClosesOnSwipeDown: ViewModifier {
    @Environment(\.swipeDownToClose) private var closing

    func body(content: Content) -> some View {
        if let closing {
            content
                // The gaps count too. Behind the content, not as its shape: that would cut off what reaches past the edge
                // (the handles for a song's start and end).
                .background { Color.clear.contentShape(.rect) }
                .gesture(DownSwipe(closing: closing))
        } else {
            content
        }
    }
}

private struct DownSwipe: UIGestureRecognizerRepresentable {
    let closing: SwipeDownToClose

    func makeCoordinator(converter: CoordinateSpaceConverter) -> Coordinator { Coordinator() }

    func makeUIGestureRecognizer(context: Context) -> DownSwipeRecognizer {
        let recognizer = DownSwipeRecognizer(closing: closing)
        recognizer.delegate = context.coordinator
        return recognizer
    }

    func handleUIGestureRecognizerAction(_ recognizer: DownSwipeRecognizer, context: Context) {
        if recognizer.state == .ended { closing.finish(from: recognizer.view) }
    }

    final class Coordinator: NSObject, UIGestureRecognizerDelegate {
        func gestureRecognizer(_ recognizer: UIGestureRecognizer, shouldRecognizeSimultaneouslyWith other: UIGestureRecognizer) -> Bool { true }
    }
}

/// Only looks on: it is undecided until the finger lifts, so it never holds up or ends another gesture (the system's
/// drag above all), and none ends it.
private final class DownSwipeRecognizer: UIGestureRecognizer {
    private let closing: SwipeDownToClose
    private var swipe: PlayerSwipe?
    private weak var screen: UIViewController?

    init(closing: SwipeDownToClose) {
        self.closing = closing
        super.init(target: nil, action: nil)
    }

    override func canPrevent(_ other: UIGestureRecognizer) -> Bool { false }
    override func canBePrevented(by other: UIGestureRecognizer) -> Bool { false }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent) {
        // A second finger, wherever the first one is (it may be dragging the progress bar), begins nothing.
        guard swipe == nil, event.allTouches?.count == 1 else {
            state = .failed
            return
        }
        closing.isTaken = false
        // On the page at its top, and not on a system control (the volume slider, a menu button).
        guard let touch = touches.first, closing.isPageNearTop, !isOnControl(touch) else {
            state = .failed
            return
        }
        let point = touch.location(in: nil)
        swipe = PlayerSwipe(x: point.x, y: point.y, time: touch.timestamp)
        screen = SwipeDownToClose.screen(of: view)
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent) {
        guard let touch = touches.first else { return }
        // Somebody else's: the cover's, the progress bar's, or the system is closing the player already. Whatever it
        // decides at the end holds.
        guard !closing.isTaken, screen?.isBeingDismissed != true, screen?.transitionCoordinator?.isInteractive != true else {
            state = .failed
            return
        }
        let point = touch.location(in: nil)
        swipe?.move(x: point.x, y: point.y, time: touch.timestamp)
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent) {
        guard let touch = touches.first, !closing.isTaken, let swipe, swipe.closes(at: touch.timestamp) else {
            state = .failed
            return
        }
        state = .ended
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent) { state = .failed }

    override func reset() {
        super.reset()
        swipe = nil
        screen = nil
    }

    private func isOnControl(_ touch: UITouch) -> Bool {
        var hit = touch.view
        while let current = hit, current !== view {
            if current is UIControl { return true }
            hit = current.superview
        }
        return false
    }
}
