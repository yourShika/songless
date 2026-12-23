import OpenMusicCore
import SwiftUI

// Flow's transition as the player shows it, for Flow Classic and Flow Experimental alike: the capsule on the progress bar,
// the line between the times, the line under the next song in Playing Next. All of it from `FlowMarker.shared.mark`.
// Windows and Android show the same words at the same moments (`FlowMark`).

/// The symbol Flow has everywhere in the app.
private let flowSymbol = "wand.and.stars"

/// The two songs whose transition is being edited from the player.
struct FlowPair: Identifiable {
    let a: Track
    let b: Track
    var id: String { a.id + ">" + b.id }
}

/// What the player's line says at this moment.
struct FlowNow {
    let mark: FlowMark
    let isRunning: Bool
    /// Until it begins, or until it is over (s, as heard).
    let seconds: TimeInterval
}

/// The transition editor opened from the player. Its own state, not the line's: the line goes when the transition is over,
/// and the editor stays.
@MainActor
@Observable
final class FlowEditing {
    static let shared = FlowEditing()
    var pair: FlowPair?
}

extension AppModel {
    /// What there is to say about Flow between the times right now; nil: nothing, which is most of the time.
    var flowNow: FlowNow? {
        guard let mark = FlowMarker.shared.mark, !AdjustState.shared.editsTrim(of: player.current) else { return nil }
        let now = mark.at(player.current?.id, position: player.currentTime, rate: player.heardRate)
        switch now.moment {
        case .none, .planned: return nil
        case .soon: return FlowNow(mark: mark, isRunning: false, seconds: now.seconds)
        case .running: return FlowNow(mark: mark, isRunning: true, seconds: now.seconds)
        }
    }

    /// A song of the transition: the one that plays, the one after it (with Repeat All the first again) or the one before.
    func flowSong(_ id: String) -> Track? {
        let near = [player.currentEntry, player.upNext.first, player.previousEntries.last, player.queue.first]
        return near.lazy.compactMap { $0?.track }.first { $0.id == id } ?? player.queue.first { $0.track.id == id }?.track
    }

    func editFlow(_ mark: FlowMark) {
        guard let a = flowSong(mark.trackID), let b = flowSong(mark.nextID) else { return }
        FlowEditing.shared.pair = FlowPair(a: a, b: b)
    }
}

// MARK: Progress bar

/// Where the transition lies on a bar `width` wide.
nonisolated struct FlowPiece: Equatable {
    /// Twice the capsule's height: a short transition or a cut is still a piece of the bar, not a second knob.
    static let minWidth: CGFloat = 16
    /// What is left free on both sides of it.
    static let gap: CGFloat = 1.5

    let mark: FlowMark
    let x: CGFloat
    let width: CGFloat

    init?(_ mark: FlowMark?, on trackID: String?, duration: TimeInterval, width bar: CGFloat) {
        guard let mark, let range = mark.range(for: trackID), duration > 0, bar > Self.minWidth else { return nil }
        let from = bar * min(1, max(0, range.lowerBound / duration)), to = bar * min(1, max(0, range.upperBound / duration))
        self.mark = mark
        width = max(Self.minWidth, to - from)
        x = max(0, min(from, bar - width))
    }

    /// The same transition at the same end of it: it is moved then, not taken away and shown anew.
    var id: String { mark.trackID + ">" + mark.nextID + (mark.begun ? "|in" : "|out") }
}

/// The bar's line (all of it, or what has played, from the same left edge) without the piece the transition's capsule takes,
/// and a little more: what is behind the player shows through, so the capsule reads as a part of its own and not as a blot
/// on the line. Cut out of the line itself: a clip around it was a mask to draw on every tick, and most of the time there is
/// no transition to make room for.
nonisolated struct FlowBarLine: Shape {
    let piece: FlowPiece?
    let line: CGFloat

    func path(in rect: CGRect) -> Path {
        let whole = Capsule().path(in: rect)
        guard let piece else { return whole }
        let height = line * 2 + 2 * FlowPiece.gap
        let hole = CGRect(x: rect.minX + piece.x - FlowPiece.gap, y: rect.midY - height / 2, width: piece.width + 2 * FlowPiece.gap, height: height)
        guard rect.intersects(hole) else { return whole }
        return whole.subtracting(Path(roundedRect: hole, cornerRadius: height / 2))
    }
}

/// The transition on the progress bar: twice as tall as the line, from one song's color to the other's; what has played is
/// at full strength.
struct FlowCapsule: View {
    let piece: FlowPiece?
    let line: CGFloat
    /// How far the song has played on the bar (pt).
    let played: CGFloat
    /// The bar's color: the song that plays.
    let accent: Color
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// The other song's color, once its cover was looked at.
    @State private var sampled: (song: String, color: Color)?

    var body: some View {
        ZStack(alignment: .leading) {
            if let piece {
                let fill = LinearGradient(colors: colors(piece.mark), startPoint: .leading, endPoint: .trailing)
                ZStack(alignment: .leading) {
                    Capsule().fill(fill).opacity(0.55)
                    Capsule().fill(fill)
                        .mask(alignment: .leading) { Rectangle().frame(width: max(0, min(piece.width, played - piece.x))) }
                }
                .frame(width: piece.width, height: line * 2)
                .offset(x: piece.x)
                .id(piece.id)
                .transition(.opacity)
            }
        }
        .animation(reduceMotion ? nil : .easeInOut(duration: 0.2), value: piece?.id)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
        .task(id: piece?.id) { await sampleOther() }
    }

    /// From the song that leaves to the one that comes; white where a cover's color isn't known or isn't wanted.
    private func colors(_ mark: FlowMark) -> [Color] {
        guard model.songColoredProgress, let other = otherSong(mark),
              let color = ArtworkPalette.cached(other.artwork)?.accent ?? (sampled?.song == other.id ? sampled?.color : nil) else {
            // (Not much fainter at its end: what hasn't played is drawn at about half of it, and has to stand out from the line.)
            return [.white.opacity(0.9), .white.opacity(0.8)]
        }
        return mark.begun ? [color, accent] : [accent, color]
    }

    /// The one of the two that isn't playing now (or no longer is).
    private func otherSong(_ mark: FlowMark) -> Track? { model.flowSong(mark.begun ? mark.trackID : mark.nextID) }

    private func sampleOther() async {
        guard let mark = piece?.mark, model.songColoredProgress, let other = otherSong(mark), ArtworkPalette.cached(other.artwork) == nil,
              let palette = await ArtworkPalette.load(other.artwork), !Task.isCancelled else { return }
        ArtworkPalette.remember(palette, for: other.artwork)
        sampled = (other.id, palette.accent)
    }
}

// MARK: The line between the times

/// Between the times under the progress bar: "Flow in 0:12" shortly before the transition, "Flow · <way>" while both songs
/// play (the player already shows the next one's title), nothing otherwise. It lies over free room, so nothing makes way for
/// it. A tap opens the editor.
private struct FlowLine: View {
    /// How far it is from the times to the buttons below them: the touch area reaches down to those.
    let gap: CGFloat
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let now = model.flowNow
        HStack(alignment: .top, spacing: 8) {
            // As wide as the wider one of the two times, on both sides: in the middle, and clear of them.
            time
            ZStack(alignment: .top) {
                if let now {
                    Button { model.editFlow(now.mark) } label: { label(now) }
                        .buttonStyle(PressScale())
                        .accessibilityLabel(now.isRunning ? spoken(now.mark) : countdown(now))
                        .accessibilityHint(Text("Edit Transition"))
                        .accessibilityAddTraits(.updatesFrequently)
                        .id(now.isRunning)
                        .transition(.opacity)
                }
            }
            .frame(maxWidth: .infinity)
            time
        }
        .animation(reduceMotion ? nil : .easeInOut(duration: 0.2), value: now.map { $0.isRunning ? 2 : 1 } ?? 0)
    }

    private var time: some View {
        let length = Scrubber.format(model.player.duration ?? model.player.current?.duration ?? 0)
        // (Digits of one width: the song's length is as wide as any place in it gets.)
        return Text(verbatim: length).font(.caption.weight(.medium).monospacedDigit()).lineLimit(1).fixedSize().hidden()
            .accessibilityHidden(true)
    }

    private func label(_ now: FlowNow) -> some View {
        ViewThatFits(in: .horizontal) {
            row(now.isRunning ? Text("\(Text("Flow")) · \(Text(now.mark.title))") : countdown(now))
            // The largest text on a small phone: the time alone, it is what counts.
            if !now.isRunning { row(Text(verbatim: left(now))) }
        }
        .font(.caption.weight(.semibold).monospacedDigit())
        .foregroundStyle(.white.opacity(0.9))
        .padding(.bottom, gap)
        .frame(minWidth: 44)
        .contentShape(.rect)
    }

    private func row(_ text: Text) -> some View {
        HStack(spacing: 4) {
            Image(systemName: flowSymbol).imageScale(.small)
            // (Where nothing fits, the last one is drawn smaller before it is cut off.)
            text.lineLimit(1).minimumScaleFactor(0.6)
        }
    }

    private func left(_ now: FlowNow) -> String { Scrubber.format(now.seconds.rounded(.up)) }

    private func countdown(_ now: FlowNow) -> Text { Text("Flow in \(left(now))") }

    /// VoiceOver reads it on its own, away from the song's title: with the song.
    private func spoken(_ mark: FlowMark) -> Text {
        let into = Text("Flow into \(model.flowSong(mark.nextID)?.displayTitle ?? "")")
        return Text("\(into) · \(Text(mark.title))")
    }
}

// MARK: Playing Next

/// Under the next song's artist, as soon as it is known: "Transition at 3:58 · Harmonic Blend · 11 s". A tap opens the editor.
struct FlowQueueLine: View {
    let next: Track
    @Environment(AppModel.self) private var model

    var body: some View {
        if let mark = FlowMarker.shared.mark, !mark.begun, mark.nextID == next.id, mark.trackID == model.player.current?.id {
            HStack(spacing: 3) {
                Image(systemName: flowSymbol).imageScale(.small).accessibilityHidden(true)
                line(mark)
                    .monospacedDigit()
                    .lineLimit(1)
            }
            .font(.caption2.weight(.medium))
            .foregroundStyle(.white.opacity(0.6))
            // Taller to touch than to see: a tap just beside it would play the song.
            .padding(.vertical, 8)
            .contentShape(.rect)
            .padding(.vertical, -8)
            // (Not a button: VoiceOver reads the row as one, and a tap on it plays the song. The row's menu has the editor too.)
            .onTapGesture { model.editFlow(mark) }
        }
    }

    /// (A cut has no length.)
    private func line(_ mark: FlowMark) -> Text {
        let way = Text("\(Text("Transition at \(Scrubber.format(mark.start))")) · \(Text(mark.title))")
        return mark.shownSeconds.map { Text("\(way) · \(Text("\($0) s"))") } ?? way
    }
}

/// In the menu of the next song in the queue: its transition's editor.
struct FlowEditorButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let mark = FlowMarker.shared.mark, !mark.begun, mark.nextID == model.player.upNext.first?.track.id {
            Button("Edit Transition", systemImage: flowSymbol) { model.editFlow(mark) }
        }
    }
}

extension View {
    /// Over the times of the progress bar in Now Playing: what Flow does next. `gap`: the space below them, up to the buttons.
    func flowLine(gap: CGFloat) -> some View {
        overlay(alignment: .bottom) { FlowLine(gap: gap).offset(y: gap) }
    }

    /// The transition editor over Now Playing.
    func flowEditorSheet() -> some View { modifier(FlowEditorHost()) }
}

private struct FlowEditorHost: ViewModifier {
    @State private var editing = FlowEditing.shared

    func body(content: Content) -> some View {
        content
            .sheet(item: $editing.pair) { TransitionEditor(a: $0.a, b: $0.b).sheetToasts() }
            .onDisappear { editing.pair = nil }
    }
}
