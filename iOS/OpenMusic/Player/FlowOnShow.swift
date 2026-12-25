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
        let near = [player.currentEntry, player.nextEntry, player.entryBefore, player.queue.first]
        return near.lazy.compactMap { $0?.track }.first { $0.id == id } ?? player.queue.first { $0.track.id == id }?.track
    }

    /// The transition planned into the song that comes next.
    func flowMark(into next: Track?) -> FlowMark? {
        guard let next, let mark = FlowMarker.shared.mark, !mark.begun, mark.nextID == next.id, mark.trackID == player.current?.id else { return nil }
        return mark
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
    /// The song on the bar.
    let song: String
    let x: CGFloat
    let width: CGFloat

    init?(_ mark: FlowMark?, on trackID: String?, duration: TimeInterval, width bar: CGFloat) {
        guard let mark, let trackID, let range = mark.range(for: trackID), duration > 0, bar > Self.minWidth else { return nil }
        let from = bar * min(1, max(0, range.lowerBound / duration)), to = bar * min(1, max(0, range.upperBound / duration))
        self.mark = mark
        song = trackID
        width = max(Self.minWidth, to - from)
        x = max(0, min(from, bar - width))
    }

    /// The two songs, and which end of the transition is on the bar.
    var id: String { mark.trackID + ">" + mark.nextID + (mark.begun ? "|in" : "|out") }

    var target: FlowMarkStage.Target { .init(song: song, begun: mark.begun, place: .init(x, x + width)) }
}

/// The bar's line, what has played of it, and the transition's capsule in a piece of its own (`FlowMarkStage` says how it
/// moves). The player redraws this several times a second while a song plays: only a capsule that belongs somewhere else
/// starts a movement, and only `FlowBarDrawing` is drawn for each frame of one.
struct FlowBar: View {
    let piece: FlowPiece?
    /// The song on the bar.
    let song: String?
    let width: CGFloat
    /// How far the song has played on the bar (pt).
    let played: CGFloat
    /// The bar's color: the song that plays.
    let accent: Color
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.scenePhase) private var scenePhase
    /// The other song's color, once its cover was looked at; nil: it has none.
    @State private var sampled: (song: String, color: Color?)?
    @State private var stage: FlowMarkStage
    /// Counts the movements: on its way to the next number, a frame is drawn for each step.
    @State private var moves = 0.0
    @State private var paint = FlowPaint()

    init(piece: FlowPiece?, song: String?, width: CGFloat, played: CGFloat, accent: Color) {
        self.piece = piece
        self.song = song
        self.width = width
        self.played = played
        self.accent = accent
        _stage = State(initialValue: FlowMarkStage(piece?.target))
    }

    var body: some View {
        // A capsule on its way out keeps the colors it had.
        if let piece { paint.colors[FlowPaint.key(piece.song, piece.mark.begun)] = colors(piece) }
        return FlowBarDrawing(at: moves, arrived: moves, stage: stage, paint: paint, width: width, played: played, accent: accent, colors: paint.colors)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
            .onChange(of: Wanted(target: piece?.target, song: song, width: width)) { old, new in move(from: old, to: new) }
            .task(id: piece?.id) { await sampleOther() }
    }

    nonisolated private struct Wanted: Equatable {
        let target: FlowMarkStage.Target?
        let song: String?
        let width: CGFloat
    }

    private func move(from old: Wanted, to new: Wanted) {
        // The phone was turned, the player is being laid out, or nobody is looking.
        guard old.width == new.width, scenePhase != .background else { return stage.settle(new.target) }
        let now = paint.clock.time
        var next = stage
        next.show(new.target, song: new.song, at: now, calm: reduceMotion)
        let shown = Set(next.pictures(at: now).map { FlowPaint.key($0.song, $0.begun) })
        paint.colors = paint.colors.filter { shown.contains($0.key) }
        guard next.ends > now else { return stage = next }
        // (A little longer than it takes: `FlowMarkClock` makes up for frames that came late.)
        withAnimation(.linear(duration: next.ends - now + 0.25)) {
            stage = next
            moves += 1
        }
    }

    /// From the song that leaves to the one that comes; white where a cover's color isn't known or isn't wanted.
    private func colors(_ piece: FlowPiece) -> [Color] {
        let mark = piece.mark
        guard model.songColoredProgress, let other = otherSong(mark) else { return FlowPaint.plain }
        let looked = sampled?.song == other.id
        if let color = ArtworkPalette.cached(other.artwork)?.accent ?? (looked ? sampled?.color : nil) {
            return mark.begun ? [color, accent] : [accent, color]
        }
        // Another next song: the capsule that is there keeps its colors until that one's cover was looked at, not white in between.
        if !looked, let had = paint.colors[FlowPaint.key(piece.song, mark.begun)],
           stage.pictures(at: paint.clock.time).contains(where: { $0.song == piece.song && $0.begun == mark.begun }) { return had }
        return FlowPaint.plain
    }

    /// The one of the two that isn't playing now (or no longer is).
    private func otherSong(_ mark: FlowMark) -> Track? { model.flowSong(mark.begun ? mark.trackID : mark.nextID) }

    private func sampleOther() async {
        guard let mark = piece?.mark, model.songColoredProgress, let other = otherSong(mark), ArtworkPalette.cached(other.artwork) == nil else { return }
        let palette = await ArtworkPalette.load(other.artwork)
        guard !Task.isCancelled else { return }
        if let palette { ArtworkPalette.remember(palette, for: other.artwork) }
        sampled = (other.id, palette?.accent)
    }
}

/// The colors each capsule had last, and the time it is drawn by. Not observed: both change while the bar is drawn.
private final class FlowPaint {
    var clock = FlowMarkClock()
    var colors: [String: [Color]] = [:]
    /// (Not much fainter at its end: what hasn't played is drawn at about half of it, and has to stand out from the line.)
    static let plain: [Color] = [.white.opacity(0.9), .white.opacity(0.8)]
    static func key(_ song: String, _ begun: Bool) -> String { (begun ? "in|" : "out|") + song }
}

/// The bar at one moment. While `at` is on its way to `arrived` SwiftUI draws it for each frame, and the clock says what is on
/// screen; once there, everything is where it belongs, and nothing runs.
private struct FlowBarDrawing: View, Animatable {
    var at: Double
    let arrived: Double
    let stage: FlowMarkStage
    let paint: FlowPaint
    let width: CGFloat
    let played: CGFloat
    let accent: Color
    let colors: [String: [Color]]

    var animatableData: Double {
        get { at }
        set { at = newValue }
    }

    var body: some View {
        let pictures = shown()
        ZStack(alignment: .leading) {
            line(FlowBarLine(pieces: pictures.map(\.place)))
            // The line gives way as a capsule comes: under one still clear it is all there. Below all of them: one that comes
            // where another still stands would draw the line across that. (Nothing to work out under one at rest.)
            ForEach(pictures) { picture in
                line(FlowBarLine(pieces: picture.opacity < 1 ? [picture.place] : [], but: picture.stronger(of: pictures).map(\.place), fills: true))
                    .opacity(1 - picture.opacity)
                    .transition(.identity)
            }
            ForEach(pictures) { picture in
                FlowCapsule(picture: picture, bar: width, played: played,
                            colors: colors[FlowPaint.key(picture.song, picture.begun)] ?? FlowPaint.plain)
                    .opacity(picture.opacity)
                    .transition(.identity)
            }
        }
    }

    private func shown() -> [FlowMarkStage.Picture] {
        guard at == arrived else { return stage.pictures(at: paint.clock.frame(at: ProcessInfo.processInfo.systemUptime)) }
        paint.clock.rest(after: stage.ends)
        return stage.pictures(at: .infinity)
    }

    private func line(_ shape: FlowBarLine) -> some View {
        ZStack(alignment: .leading) {
            shape.fill(.white.opacity(0.25))
            shape.fill(accent).frame(width: max(0, played))
        }
    }
}

/// The bar's line (all of it, or what has played, from the same left edge) without the pieces the transition's capsules take,
/// and a little more: what is behind the player shows through, so the capsule reads as a part of its own and not as a blot
/// on the line. Cut out of the line itself: a clip around it was a mask to draw on every tick, and most of the time there is
/// no transition to make room for.
nonisolated private struct FlowBarLine: Shape {
    let pieces: [FlowMarkMotion.Place]
    /// Left out of what was cut out: the pieces of other capsules.
    var but: [FlowMarkMotion.Place] = []
    /// What was cut out, instead of what is left.
    var fills = false

    func path(in rect: CGRect) -> Path {
        let whole = Capsule().path(in: rect)
        var line = whole
        if fills {
            guard let piece = pieces.first, let hole = cut(piece, in: rect) else { return Path() }
            line = whole.intersection(hole)
        }
        for piece in fills ? but : pieces {
            if let hole = cut(piece, in: rect) { line = line.subtracting(hole) }
        }
        return line
    }

    private func cut(_ piece: FlowMarkMotion.Place, in rect: CGRect) -> Path? {
        let height = rect.height * 2 + 2 * FlowPiece.gap
        let hole = CGRect(x: rect.minX + piece.start - FlowPiece.gap, y: rect.midY - height / 2, width: piece.width + 2 * FlowPiece.gap, height: height)
        // (Folded into the line the capsule is narrower than the hole is high: the corners can't be rounder than half of either.)
        return rect.intersects(hole) ? Path(roundedRect: hole, cornerRadius: min(hole.width, height) / 2) : nil
    }
}

/// The transition on the progress bar: twice as tall as the line, from one song's color to the other's; what has played is
/// at full strength.
private struct FlowCapsule: View {
    let picture: FlowMarkStage.Picture
    let bar: CGFloat
    let played: CGFloat
    let colors: [Color]
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// How far the glint shines to each side, in widths of the capsule (the same on Windows and Android).
    private static let glintReach = 0.4

    var body: some View {
        let place = picture.place
        let fill = LinearGradient(colors: colors, startPoint: point(place.start), endPoint: point(place.end))
        ZStack {
            FlowCapsuleShape(place: place, until: bar).fill(fill).opacity(0.55)
            FlowCapsuleShape(place: place, until: played).fill(fill)
            if let progress = picture.glint {
                let reach = place.width * Self.glintReach
                let middle = place.start + place.width * FlowMarkMotion.glint(progress, reach: Self.glintReach)
                FlowCapsuleShape(place: place, until: bar)
                    .fill(LinearGradient(colors: [.white.opacity(0), .white.opacity(0.55), .white.opacity(0)],
                                         startPoint: point(middle - reach), endPoint: point(middle + reach)))
                    .transition(.identity)
            }
        }
        .animation(.linear(duration: reduceMotion ? FlowMarkMotion.calmSeconds : FlowMarkMotion.colorSeconds), value: colors)
    }

    private func point(_ x: Double) -> UnitPoint { UnitPoint(x: x / max(1, bar), y: 0.5) }
}

/// The capsule on a line as tall as the shape's room, up to `until` (pt from the bar's left end).
nonisolated private struct FlowCapsuleShape: Shape {
    let place: FlowMarkMotion.Place
    var until: CGFloat

    /// The knob's way after a drag: what has played stays under it.
    var animatableData: CGFloat {
        get { until }
        set { until = newValue }
    }

    func path(in rect: CGRect) -> Path {
        let height = place.height(line: rect.height, full: rect.height * 2)
        let box = CGRect(x: rect.minX + place.start, y: rect.midY - height / 2, width: place.width, height: height)
        let end = rect.minX + until
        guard end > box.minX else { return Path() }
        let capsule = Path(roundedRect: box, cornerRadius: min(box.width, box.height) / 2)
        guard end < box.maxX else { return capsule }
        return capsule.intersection(Path(CGRect(x: box.minX, y: box.minY, width: end - box.minX, height: box.height)))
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
    @State private var said = FlowSaid()

    var body: some View {
        let now = model.flowNow
        said.take(now)
        return HStack(alignment: .top, spacing: 8) {
            // As wide as the wider one of the two times, on both sides: in the middle, and clear of them.
            time
            ZStack(alignment: .top) {
                // The countdown goes up and out as the way comes from below. Back the same way when there is no more to say.
                line(said.soon, now == nil ? .below : now?.isRunning == true ? .above : .here, passes: now?.isRunning == true)
                line(said.running, now?.isRunning == true ? .here : .below, passes: now?.isRunning == true)
            }
            .frame(maxWidth: .infinity)
            time
        }
    }

    /// One of the two lines where it is now; hidden it keeps its last words, so they are still there on the way out.
    private func line(_ now: FlowNow?, _ place: FlowWordsPlace, passes: Bool) -> some View {
        ZStack(alignment: .top) {
            if let now {
                Button { model.editFlow(now.mark) } label: { label(now) }
                    .buttonStyle(PressScale())
                    .accessibilityLabel(now.isRunning ? spoken(now.mark) : countdown(now))
                    .accessibilityHint(Text("Edit Transition"))
                    .accessibilityAddTraits(.updatesFrequently)
                    .transition(.identity)
            }
        }
        .frame(maxWidth: .infinity)
        .modifier(FlowWordsMotion(place: place, passes: passes))
        .allowsHitTesting(place == .here)
        .accessibilityHidden(place != .here)
    }

    private var time: some View {
        let length = Scrubber.format(model.player.duration ?? model.player.current?.duration ?? 0)
        // (Digits of one width: the song's length is as wide as any place in it gets.)
        return Text(verbatim: length).font(.caption.weight(.medium).monospacedDigit()).lineLimit(1).fixedSize().hidden()
            // As tall as the words with their touch area: nothing changes its size when they come.
            .padding(.bottom, gap)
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

/// What the two lines say, or said last. Not observed: it is filled in while they are drawn.
private final class FlowSaid {
    private(set) var soon: FlowNow?
    private(set) var running: FlowNow?

    func take(_ now: FlowNow?) {
        guard let now else { return }
        if now.isRunning { running = now } else { soon = now }
    }
}

private enum FlowWordsPlace { case below, here, above }

/// Words that rise into their place, and go out below or above it. Moved and faded only; the next place starts from where
/// they are.
private struct FlowWordsMotion: ViewModifier {
    let place: FlowWordsPlace
    /// Whether the other line goes as this one comes, or comes as this one goes.
    let passes: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func body(content: Content) -> some View {
        content
            .opacity(place == .here ? 1 : 0)
            .offset(y: place == .here || reduceMotion ? 0 : place == .below ? FlowMarkMotion.wordsRise : -FlowMarkMotion.wordsRise)
            .animation(passes && !reduceMotion ? .flowWordsPassing(coming: place == .here) : .flowWords(coming: place == .here, reduceMotion), value: place)
    }
}

private extension Animation {
    /// `FlowMarkMotion.easeOut` and `easeIn` as the curves SwiftUI takes.
    static func flowWords(coming: Bool, _ reduceMotion: Bool) -> Animation {
        if reduceMotion { return .linear(duration: FlowMarkMotion.calmSeconds) }
        return coming ? .timingCurve(1 / 3, 1, 2 / 3, 1, duration: FlowMarkMotion.wordsSeconds)
            : .timingCurve(1 / 3, 0, 2 / 3, 0, duration: FlowMarkMotion.wordsSeconds)
    }

    /// Two lines passing each other in the same place: the old one is nearly gone when the new one can be read (the same
    /// shares on Windows and Android).
    static func flowWordsPassing(coming: Bool) -> Animation {
        let seconds = FlowMarkMotion.wordsSeconds
        return coming ? .timingCurve(1 / 3, 1, 2 / 3, 1, duration: seconds * 0.65).delay(seconds * 0.35)
            : .timingCurve(1 / 3, 1, 2 / 3, 1, duration: seconds * 0.6)
    }
}

// MARK: Playing Next

/// Under the next song's artist, as soon as it is known: "Transition at 3:58 · Harmonic Blend · 11 s", or
/// "Your Transition at 3:58 · 11 s". A tap opens the editor.
struct FlowQueueLine: View {
    /// The next song; nil in the rows of the others.
    let next: Track?
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        if let mark = model.flowMark(into: next) {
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
            .transition(reduceMotion ? .opacity.animation(.linear(duration: FlowMarkMotion.calmSeconds)) : .opacity.combined(with: .offset(y: FlowMarkMotion.wordsRise)))
        }
    }

    /// (A cut has no length.)
    private func line(_ mark: FlowMark) -> Text {
        let start = Scrubber.format(mark.start)
        let way = mark.isOwn ? Text("Your Transition at \(start)") : Text("\(Text("Transition at \(start)")) · \(Text(mark.title))")
        return mark.shownSeconds.map { Text("\(way) · \(Text("\($0) s"))") } ?? way
    }
}

/// In the menu of the next song in the queue: its transition's editor.
struct FlowEditorButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let mark = FlowMarker.shared.mark, !mark.begun, mark.nextID == model.player.nextEntry?.track.id {
            Button("Edit Transition", systemImage: flowSymbol) { model.editFlow(mark) }
        }
    }
}

/// Around a row's words in Playing Next: the title and the artist make room for `FlowQueueLine` as it comes. The row keeps its
/// height.
struct FlowQueueMotion: ViewModifier {
    let next: Track?
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func body(content: Content) -> some View {
        let shown = model.flowMark(into: next) != nil
        // (Reduce Motion: the title is in its new place at once, and the line fades by itself.)
        content.animation(reduceMotion ? nil : .flowWords(coming: shown, false), value: shown)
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
