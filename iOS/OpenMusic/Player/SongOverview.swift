import OpenMusicCore
import SwiftUI
import UIKit

/// A pan that only takes clearly sideways drags. Everything else fails at once and stays the page's scrolling, or pulls the
/// sheet down (as `SwipeToRemove`).
struct SidewaysPan: UIGestureRecognizerRepresentable {
    var isEnabled = true
    /// `start`: where the finger went down; `x`: how far it has come since.
    let changed: (_ start: CGPoint, _ x: CGFloat) -> Void
    /// False: taken away (a call, the page closed), which is no letting go.
    let ended: (Bool) -> Void

    init(isEnabled: Bool = true, changed: @escaping (CGPoint, CGFloat) -> Void, ended: @escaping (Bool) -> Void) {
        self.isEnabled = isEnabled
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
        if pan.isEnabled != isEnabled { pan.isEnabled = isEnabled }
    }

    func handleUIGestureRecognizerAction(_ pan: UIPanGestureRecognizer, context: Context) {
        switch pan.state {
        case .began, .changed:
            let moved = pan.translation(in: nil), at = context.converter.localLocation
            changed(CGPoint(x: at.x - moved.x, y: at.y - moved.y), moved.x)
        case .ended: ended(true)
        case .cancelled, .failed: ended(false)
        default: break
        }
    }

    final class Coordinator: NSObject, UIGestureRecognizerDelegate {
        func gestureRecognizerShouldBegin(_ recognizer: UIGestureRecognizer) -> Bool {
            guard let pan = recognizer as? UIPanGestureRecognizer else { return false }
            var t = pan.translation(in: nil)
            if abs(t.x) + abs(t.y) < 1 { t = pan.velocity(in: nil) }
            return abs(t.x) > abs(t.y)
        }

        /// The page's scrolling waits the moment it takes to read the direction.
        func gestureRecognizer(_ recognizer: UIGestureRecognizer, shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool {
            other is UIPanGestureRecognizer && other !== recognizer
        }
    }
}

/// A finger that takes hold as it goes down, for the points of a curve. Whatever else would follow it waits for it to fail and so
/// never starts: the sheet isn't pulled along when a point is dragged down.
struct PointDrag: UIGestureRecognizerRepresentable {
    let isEnabled: Bool
    /// Where the finger went down, and where it is.
    let changed: (_ start: CGPoint, _ at: CGPoint) -> Void
    /// `at` nil: taken away (a call, the page closed), which is no letting go.
    let ended: (_ start: CGPoint, _ at: CGPoint?) -> Void

    func makeCoordinator(converter: CoordinateSpaceConverter) -> Coordinator { Coordinator() }

    func makeUIGestureRecognizer(context: Context) -> UILongPressGestureRecognizer {
        let press = UILongPressGestureRecognizer()
        press.minimumPressDuration = 0
        press.isEnabled = isEnabled
        press.delegate = context.coordinator
        return press
    }

    func updateUIGestureRecognizer(_ press: UILongPressGestureRecognizer, context: Context) {
        if press.isEnabled != isEnabled { press.isEnabled = isEnabled }
    }

    func handleUIGestureRecognizerAction(_ press: UILongPressGestureRecognizer, context: Context) {
        let at = context.converter.localLocation
        switch press.state {
        case .began:
            context.coordinator.start = at
            changed(at, at)
        case .changed: changed(context.coordinator.start, at)
        case .ended: ended(context.coordinator.start, at)
        case .cancelled, .failed: ended(context.coordinator.start, nil)
        default: break
        }
    }

    final class Coordinator: NSObject, UIGestureRecognizerDelegate {
        var start = CGPoint.zero

        /// One finger: a second one would move the point between the two.
        func gestureRecognizer(_ recognizer: UIGestureRecognizer, shouldReceive touch: UITouch) -> Bool { recognizer.numberOfTouches == 0 }

        func gestureRecognizer(_ recognizer: UIGestureRecognizer, shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool {
            other is UIPanGestureRecognizer && other !== recognizer
        }
    }
}

/// A whole song as a strip in the transition editor: its waveform as far as it is known, what the listener left out of it
/// dimmed, the part the deck shows as a window in it and the transition as a filled piece. Tapped or dragged anywhere, the
/// transition goes there. For VoiceOver a slider, moved by the step chosen below it.
struct SongOverview: View {
    let title: String
    let wave: SongWaveform
    let colors: (full: Color, low: Color)
    let length: TimeInterval
    /// The part of the song that plays: the rest is dimmed.
    let own: ClosedRange<TimeInterval>
    /// What the deck shows of it, and where the transition is in it.
    let window: ClosedRange<TimeInterval>
    let piece: ClosedRange<TimeInterval>
    let place: TimeInterval
    let isEnabled: Bool
    let dragged: (TimeInterval) -> Void
    /// False: the drag was taken away.
    let released: (Bool) -> Void
    /// One step later (1) or earlier (-1).
    let step: (Int) -> Void
    /// Where the finger took hold of it: the place's distance to the finger (s).
    @State private var grab: TimeInterval?
    @State private var width: CGFloat = 1
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    /// The strip, what there is to touch, and the narrowest window.
    private static let strip: CGFloat = 32, touch: CGFloat = 44, leastWindow: CGFloat = 14

    var body: some View {
        let view = span
        ZStack(alignment: .leading) {
            Drawing(wave: wave, colors: colors, length: length)
                .equatable()
                .frame(height: Self.strip)
                .background(Color.white.opacity(0.05))
                .overlay(alignment: .leading) { dim(0, x(own.lowerBound)) }
                .overlay(alignment: .leading) { dim(x(own.upperBound), width) }
                .overlay(alignment: .leading) {
                    let from = x(piece.lowerBound)
                    Rectangle().fill(Color.white.opacity(0.6)).frame(width: max(2, x(piece.upperBound) - from)).offset(x: from)
                }
                .clipShape(.rect(cornerRadius: 4))
            RoundedRectangle(cornerRadius: 5).fill(Color.white.opacity(grab == nil ? 0.1 : 0.18))
                .strokeBorder(Color.white.opacity(0.85), lineWidth: 1.5)
                .frame(width: view.to - view.from, height: Self.strip + 6)
                .offset(x: view.from)
            if grab != nil { time(view) }
        }
        .animation(reduceMotion || grab != nil ? nil : .snappy, value: place)
        .frame(height: Self.touch)
        .frame(maxWidth: .infinity, alignment: .leading)
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = max(1, $0) }
        .contentShape(.rect)
        .onTapGesture { at in
            dragged(seconds(at.x))
            released(true)
        }
        .gesture(SidewaysPan(isEnabled: isEnabled) { start, moved in
            if grab == nil {
                // Taken at the window, it moves with the finger; elsewhere the place comes to the finger.
                grab = start.x >= view.from - 8 && start.x <= view.to + 8 ? place - seconds(start.x) : 0
            }
            dragged(max(0, min(length, Double((start.x + moved) / width) * length + (grab ?? 0))))
        } ended: { letGo in
            guard grab != nil else { return }
            grab = nil
            released(letGo)
        })
        .disabled(!isEnabled)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text(title))
        .accessibilityValue(Text(verbatim: TransitionEditor.exact(place)))
        .accessibilityHint(Text("Tap the whole song to go to any place in it."))
        .accessibilityAdjustableAction { direction in
            switch direction {
            case .increment: step(1)
            case .decrement: step(-1)
            @unknown default: break
            }
        }
    }

    private func x(_ seconds: TimeInterval) -> CGFloat { width * CGFloat(max(0, min(1, seconds / max(1, length)))) }
    private func seconds(_ x: CGFloat) -> TimeInterval { Double(max(0, min(1, x / width))) * length }

    /// The window's edges in the strip, never too narrow to be seen and taken.
    private var span: (from: CGFloat, to: CGFloat) {
        let from = x(window.lowerBound), to = x(window.upperBound)
        guard to - from < Self.leastWindow else { return (from, to) }
        let left = max(0, min(width - Self.leastWindow, (from + to - Self.leastWindow) / 2))
        return (left, left + Self.leastWindow)
    }

    private func dim(_ from: CGFloat, _ to: CGFloat) -> some View {
        Rectangle().fill(Color(white: 0.07).opacity(0.7)).frame(width: max(0, to - from)).offset(x: from)
    }

    /// Beside the window, on the side with more room: the finger is on it.
    private func time(_ view: (from: CGFloat, to: CGFloat)) -> some View {
        let isRight = view.from + view.to < width
        return Text(verbatim: TransitionEditor.time(place))
            .font(.caption.weight(.semibold)).monospacedDigit().foregroundStyle(.white)
            // (the strip stays as high as it is; the time stands large in the rows)
            .dynamicTypeSize(...DynamicTypeSize.accessibility1)
            .fixedSize()
            .padding(.horizontal, 7).padding(.vertical, 3)
            .background(Color(white: 0.2), in: .rect(cornerRadius: 5))
            .frame(maxWidth: .infinity, alignment: isRight ? .leading : .trailing)
            .padding(isRight ? .leading : .trailing, isRight ? view.to + 8 : width - view.from + 8)
    }

    /// The waveform, drawn anew only when more of it is known, not while the window moves over it.
    private struct Drawing: View, Equatable {
        let wave: SongWaveform
        let colors: (full: Color, low: Color)
        let length: TimeInterval

        nonisolated static func == (a: Self, b: Self) -> Bool {
            a.length == b.length && a.wave.loudest == b.wave.loudest && a.wave.pieces.map(\.start) == b.wave.pieces.map(\.start)
                && a.wave.pieces.map(\.end) == b.wave.pieces.map(\.end)
        }

        var body: some View {
            Canvas { context, size in
                let step: CGFloat = 2, half = size.height / 2 - 1, middle = size.height / 2
                // Only where it is known; else a quiet line.
                var full = Path(), low = Path(), quiet = Path()
                for px in stride(from: 0, to: size.width, by: step) {
                    let from = Double(px / size.width) * length, to = Double((px + step) / size.width) * length
                    guard let peak = wave.peak(\.full, from: from, to: to) else {
                        quiet.addRect(CGRect(x: px, y: middle - 0.5, width: step, height: 1))
                        continue
                    }
                    let loud = max(0.5, CGFloat(peak) * half), bass = CGFloat(wave.peak(\.low, from: from, to: to) ?? 0) * 0.8 * half
                    full.addRect(CGRect(x: px, y: middle - loud, width: step, height: 2 * loud))
                    low.addRect(CGRect(x: px, y: middle - bass, width: step, height: 2 * bass))
                }
                context.fill(quiet, with: .color(.white.opacity(0.28)))
                context.fill(full, with: .color(colors.full))
                context.fill(low, with: .color(colors.low))
            }
        }
    }
}
