import OpenMusicCore
import SwiftUI

/// Dragging a progress bar (this iPhone's and another device's). A touch changes nothing: the position follows once the
/// finger moves sideways, by as much as it moves (`ScrubDrag`), and the song seeks when it lifts.
private struct Scrubbing: ViewModifier {
    @Binding var drag: ScrubDrag?
    /// Where the song is now, 0 to 1.
    let position: Double
    let width: CGFloat
    /// False while the song's length isn't known.
    let enabled: Bool
    let seek: (Double) -> Void
    @GestureState private var touching = false

    func body(content: Content) -> some View {
        content
            .gesture(
                DragGesture(minimumDistance: 0)
                    .updating($touching) { _, on, _ in on = true }
                    .onChanged { value in
                        guard enabled else { return }
                        drag = moved(value)
                    }
                    .onEnded { value in
                        let last = moved(value)
                        drag = nil
                        if enabled, last.isScrubbing { seek(last.fraction) }
                    }
            )
            // A drag the system takes away (an alert, a call) ends without `onEnded`: the bar goes back to the song.
            .onChange(of: touching) { _, on in if !on { drag = nil } }
    }

    private func moved(_ value: DragGesture.Value) -> ScrubDrag {
        var next = drag ?? ScrubDrag(from: position)
        next.move(dx: value.translation.width, dy: value.translation.height, width: width)
        return next
    }
}

extension View {
    func scrubbing(_ drag: Binding<ScrubDrag?>, from position: Double, width: CGFloat, enabled: Bool, seek: @escaping (Double) -> Void) -> some View {
        modifier(Scrubbing(drag: drag, position: position, width: width, enabled: enabled, seek: seek))
    }

    /// A progress bar's touch area is 44 pt high; the layout still gives it 22.
    func scrubBarHeight() -> some View { frame(height: 44).padding(.vertical, -11) }
}
