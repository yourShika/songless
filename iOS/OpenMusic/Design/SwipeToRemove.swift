import SwiftUI
import UIKit

/// A row outside a List that slides left to show Remove, as `swipeActions` does inside one (playlist pages scroll as a
/// stack, so their large cover can move). Far enough left removes at once. Without `remove` the row is left alone.
/// VoiceOver uses Remove in the song's menu.
struct SwipeToRemove: ViewModifier {
    let remove: (() -> Void)?
    @State private var offset: CGFloat = 0
    @State private var open = false
    @State private var width: CGFloat = 390
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    /// How far the row rests open: the button's width.
    private static let rest: CGFloat = 84

    func body(content: Content) -> some View {
        if let remove {
            content
                .overlay {
                    // Open, a tap on the row closes it instead of playing.
                    if open { Color.clear.contentShape(.rect).onTapGesture { settle(open: false) } }
                }
                .offset(x: offset)
                .background(alignment: .trailing) {
                    if offset < 0 { button(remove) }
                }
                .contentShape(.rect)
                .clipped()
                .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
                .gesture(RowSwipe(isOpen: open) { x in
                    offset = min(0, (open ? -Self.rest : 0) + x)
                } ended: { x, speed in
                    let end = (open ? -Self.rest : 0) + x
                    if end < -width * 0.55 {
                        take(remove)
                    } else {
                        settle(open: end + speed * 0.15 < -Self.rest / 2)
                    }
                })
                .sensoryFeedback(.impact(weight: .light), trigger: offset < -width * 0.55)
        } else {
            content
        }
    }

    private func button(_ remove: @escaping () -> Void) -> some View {
        Button { take(remove) } label: {
            VStack(spacing: 3) {
                Image(systemName: "trash.fill").font(.body)
                Text("Remove").font(.caption.weight(.semibold)).lineLimit(1).minimumScaleFactor(0.7)
            }
            .foregroundStyle(.white)
            .frame(width: Self.rest)
            .frame(maxHeight: .infinity)
            .frame(width: max(0, -offset), alignment: .trailing)
            .background(.red)
            .clipped()
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityHidden(true)
    }

    private func settle(open now: Bool) {
        open = now
        withAnimation(reduceMotion ? .easeOut(duration: 0.15) : .snappy(duration: 0.25)) { offset = now ? -Self.rest : 0 }
    }

    /// The row leaves the list by itself; it rests closed in case it comes back (Undo, or the service refused).
    private func take(_ remove: () -> Void) {
        remove()
        open = false
        offset = 0
    }
}

/// A pan that only takes clearly sideways drags to the left (either way while the row is open). Everything else fails
/// at once and stays the page's scrolling, or the swipe back.
private struct RowSwipe: UIGestureRecognizerRepresentable {
    let isOpen: Bool
    let changed: (CGFloat) -> Void
    let ended: (_ x: CGFloat, _ speed: CGFloat) -> Void

    init(isOpen: Bool, changed: @escaping (CGFloat) -> Void, ended: @escaping (CGFloat, CGFloat) -> Void) {
        self.isOpen = isOpen
        self.changed = changed
        self.ended = ended
    }

    func makeCoordinator(converter: CoordinateSpaceConverter) -> Coordinator { Coordinator() }

    func makeUIGestureRecognizer(context: Context) -> UIPanGestureRecognizer {
        let pan = UIPanGestureRecognizer()
        pan.delegate = context.coordinator
        pan.maximumNumberOfTouches = 1
        return pan
    }

    func updateUIGestureRecognizer(_ pan: UIPanGestureRecognizer, context: Context) {
        context.coordinator.isOpen = isOpen
    }

    func handleUIGestureRecognizerAction(_ pan: UIPanGestureRecognizer, context: Context) {
        let x = pan.translation(in: nil).x
        switch pan.state {
        case .began, .changed: changed(x)
        case .ended: ended(x, pan.velocity(in: nil).x)
        case .cancelled, .failed: ended(0, 0)
        default: break
        }
    }

    final class Coordinator: NSObject, UIGestureRecognizerDelegate {
        var isOpen = false

        func gestureRecognizerShouldBegin(_ recognizer: UIGestureRecognizer) -> Bool {
            guard let pan = recognizer as? UIPanGestureRecognizer else { return false }
            var t = pan.translation(in: nil)
            if abs(t.x) + abs(t.y) < 1 { t = pan.velocity(in: nil) }
            return abs(t.x) > abs(t.y) * 1.5 && (t.x < 0 || isOpen)
        }

        /// The page's scrolling waits the moment it takes to read the direction.
        func gestureRecognizer(_ recognizer: UIGestureRecognizer, shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool {
            other is UIPanGestureRecognizer && other !== recognizer
        }
    }
}
