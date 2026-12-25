import OpenMusicCore
import SwiftUI

// MARK: Lyrics

/// Lyrics for the current song. Synced lyrics follow playback and a tap on a line jumps there; the karaoke switch
/// shows them a line at a time, filling word by word.
struct LyricsPane: View {
    let track: Track
    /// The song's color (`ArtworkPalette.accent`): Glow and karaoke use it.
    var accent: Color = .white
    /// Karaoke and Share at the top, and a tap on a line seeks: off while the remote display's controls are hidden (a
    /// tap then only brings them back).
    var showsButtons = true
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var phase: LoadPhase<Lyrics?> = .loading

    var body: some View {
        Group {
            switch resolved {
            case .loading:
                ProgressView().tint(.white).frame(maxWidth: .infinity, maxHeight: .infinity)
            case .failed(let error):
                message(title: "Lyrics Unavailable", detail: Text(error)).overlay(alignment: .topTrailing) { menu(nil) }
            case .loaded(let found?) where !found.lines.isEmpty:
                let shown = model.withTranslation(found, of: track), lyrics = shown.lyrics
                let timing = model.lyricsTools.timing == track.id && showsButtons
                VStack(spacing: 0) {
                    // Why there is no translation, while one is wanted; kept off the buttons.
                    TranslationNotice(track: track, lyrics: found).padding(.trailing, 48)
                    if lyrics.isSynced {
                        Group {
                            // Moving the lyrics needs lines to tap.
                            if model.karaoke, !timing {
                                KaraokeLyrics(lyrics: lyrics, below: shown.below, track: track, accent: accent)
                                    .padding(.top, 44)
                                    .transition(.opacity)
                            } else {
                                SyncedLyrics(lyrics: lyrics, below: shown.below, style: model.lyricsStyle.calmed(reduceMotion), accent: accent,
                                             seeks: showsButtons, syncs: timing ? track : nil)
                                    .transition(.opacity)
                            }
                        }
                        .overlay(alignment: .bottom) {
                            if timing { LyricsTimingBar(track: track).transition(.opacity.combined(with: .offset(y: 16))) }
                        }
                    } else {
                        PlainLyrics(lyrics: lyrics, below: shown.below)
                    }
                }
                .overlay(alignment: .topTrailing) {
                    VStack(spacing: 0) {
                        if lyrics.isSynced { KaraokeButton() }
                        ShareLyricsButton(track: track, lyrics: lyrics, accent: accent)
                        LyricsMenuButton(track: track, lyrics: found)
                    }
                    .opacity(showsButtons ? 1 : 0)
                    .allowsHitTesting(showsButtons)
                    .offset(x: 8)
                }
            case .loaded:
                message(title: "No Lyrics", detail: Text("Lyrics aren't available for this song.")).overlay(alignment: .topTrailing) { menu(nil) }
            }
        }
        .frame(maxHeight: .infinity)
        // Again when the listener chose another version, or another match for their file.
        .task(id: model.lyricsLoadID(track)) {
            if model.knowsLyrics(track) { return }
            phase = .loading
            do { phase = .loaded(try await model.lyrics(for: track)) } catch is CancellationError {} catch { phase = .failed(error.localizedDescription) }
        }
        .onDisappear { if model.lyricsTools.timing == track.id { model.lyricsTools.timing = nil } }
    }

    private func menu(_ lyrics: Lyrics?) -> some View {
        LyricsMenuButton(track: track, lyrics: lyrics)
            .opacity(showsButtons ? 1 : 0)
            .allowsHitTesting(showsButtons)
            .offset(x: 8)
    }

    /// What is known goes first: it moves with the timing the listener sets.
    private var resolved: LoadPhase<Lyrics?> {
        // Read in any case: it tells the view when the answer came for lyrics that only stood in.
        let phase = phase
        return model.cachedLyrics(track).map { .loaded($0) } ?? phase
    }

    private func message(title: LocalizedStringKey, detail: Text) -> some View {
        VStack(spacing: 8) {
            Image(systemName: "quote.bubble").font(.largeTitle)
            Text(title).font(.title3.bold())
            detail.font(.subheadline).multilineTextAlignment(.center)
        }
        .foregroundStyle(.white.opacity(0.7))
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

/// Synced lyrics. Opening them has to be as cheap as the queue, so:
/// - only `LyricsClock`, a zero-size leaf, watches the playback time; this view updates when the sung line
///   changes, and then only the rows whose look changed (`LyricRow` is equatable);
/// - rows are lazy, so only the lines on screen are laid out and drawn (and blurred: a blur filter on every line
///   of a song was about 60 offscreen passes a frame);
/// - the first position is set before the first frame, without animation, so nothing scrolls while the pane
///   fades in; only later line changes glide;
/// - a seek to a line that isn't laid out yet fades over (`LyricsFollow`): gliding there went by guessed heights.
private struct SyncedLyrics: View {
    let lyrics: Lyrics
    /// The translation of each line.
    let below: [String?]?
    let style: LyricsStyle
    let accent: Color
    /// A tap on a line plays from there.
    let seeks: Bool
    /// Its lyrics are being moved: a tap on a line says that it is sung now instead.
    let syncs: Track?
    /// Each timed line's index and time, in order, for the clock's lookup.
    private let cues: [LyricCue]
    @Environment(AppModel.self) private var model
    /// Another device's song: its clock, and seeks go there.
    @Environment(\.remoteClock) private var remote
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var step = LyricStep()
    /// The list is faded out while it goes to a far line.
    @State private var hidden = false
    @State private var list = LyricList()
    /// After the listener scrolls by hand, following the song waits a few seconds.
    @State private var manualScrollAt: Date?
    /// The first line is placed by `onAppear`; its `onChange` must not glide there again during the transition.
    @State private var placedInstantly = false

    init(lyrics: Lyrics, below: [String?]?, style: LyricsStyle, accent: Color, seeks: Bool, syncs: Track?) {
        self.lyrics = lyrics
        self.below = below
        self.syncs = syncs
        self.style = style
        self.accent = accent
        self.seeks = seeks
        cues = lyrics.lines.enumerated().compactMap { i, line in line.time.map { LyricCue(index: i, time: $0) } }
    }

    private static let anchor = UnitPoint(x: 0, y: 0.32)

    var body: some View {
        let active = step.line
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 26) {
                    ForEach(lyrics.lines.indices, id: \.self) { i in
                        let line = lyrics.lines[i]
                        LyricRow(text: line.text, time: line.time, emphasis: LyricRow.Emphasis(i, active: active),
                                 blur: manualScrollAt == nil ? LyricRow.blur(distance: abs(i - (active ?? 0)), style: style) : 0,
                                 style: style, accent: accent, below: below?[i], syncs: syncs != nil) {
                            if let time = line.time {
                                if let syncs {
                                    model.syncLyrics(syncs, line: time, now: remote?.exactTime ?? model.player.exactTime)
                                } else if let remote { remote.seek(to: time) } else { model.player.seek(to: time) }
                                setManualScroll(nil)
                            }
                        }
                        .equatable()
                        // Outside `equatable`, so it counts at once; the tap then reaches the view around the lyrics.
                        .allowsHitTesting(seeks)
                        .onAppear { list.laidOut.insert(i) }
                        .onDisappear { list.laidOut.remove(i) }
                        .id(i)
                    }
                    if let source = lyrics.source {
                        Text(lyricsCredit(source)).font(.footnote).foregroundStyle(.white.opacity(0.5)).padding(.top, 12)
                    }
                }
                .padding(.vertical, 140)
            }
            .scrollIndicators(.hidden)
            // A fade at each edge: lines leaving at the top dissolve under the header instead of showing cut glyphs.
            .mask {
                VStack(spacing: 0) {
                    LinearGradient(colors: [.clear, .black], startPoint: .top, endPoint: .bottom).frame(height: 56)
                    Rectangle()
                    LinearGradient(colors: [.black, .clear], startPoint: .top, endPoint: .bottom).frame(height: 36)
                }
            }
            .opacity(hidden ? 0 : 1)
            .background { LyricsClock(cues: cues, step: $step) }
            .onScrollPhaseChange { _, phase in
                list.isHeld = phase == .interacting
                if phase == .interacting {
                    list.stop()
                    hidden = false
                    setManualScroll(Date())
                }
            }
            .onAppear {
                // Read once here, not in `body`: the clock owns the per-tick updates.
                if let remote, let hub = model.hub { remote.look(at: hub) }
                let start = LyricsClock.line(in: cues, at: remote?.currentTime ?? model.player.currentTime)
                var instant = Transaction()
                instant.disablesAnimations = true
                withTransaction(instant) {
                    // `onChange` runs only when the value changes (it may already be set when the pane reappears).
                    placedInstantly = start != step.line
                    step.line = start
                    if let start { proxy.scrollTo(start, anchor: Self.anchor) }
                }
                list.placed = start ?? 0
                // Nothing was laid out yet: once more by the line's own height.
                if let start { list.run { await place(start, times: LyricsFollow.placings - 1, with: proxy) } }
            }
            .onChange(of: step) { old, new in
                if placedInstantly { placedInstantly = false; return }
                // No line yet (the song starts over, or was wound back into its intro): the top.
                follow(new.line ?? 0, jumped: new.jumps != old.jumps, with: proxy)
            }
            .onDisappear {
                list.stop()
                hidden = false
            }
        }
    }
}

extension SyncedLyrics {
    /// Brings `line` to its place. A jump ends the wait after scrolling by hand, unless the finger is still on the list.
    private func follow(_ line: Int, jumped: Bool, with proxy: ScrollViewProxy) {
        if jumped {
            if list.isHeld { return }
        } else if let manualScrollAt, Date().timeIntervalSince(manualScrollAt) < 4 {
            return
        }
        let placed = manualScrollAt == nil ? list.placed : nil
        manualScrollAt = nil
        list.placed = line
        let isLaidOut = list.laidOut.contains(line)
        // Still faded out from the seek before: straight on to this one.
        if !hidden, !(jumped && reduceMotion), LyricsFollow.glides(to: line, from: placed, isLaidOut: isLaidOut, jumped: jumped) {
            list.stop()
            withAnimation(.smooth(duration: 0.6)) { proxy.scrollTo(line, anchor: Self.anchor) }
            guard jumped || !isLaidOut else { return }
            // Every line around it is laid out by then.
            list.run { await settle(at: line, with: proxy) }
        } else {
            list.run { await goOver(to: line, with: proxy) }
        }
    }

    /// To a far line: fade out, there at once, fade in. With Reduce Motion straight there. A newer line cancels this and
    /// goes on from where it is; the last one fades in.
    private func goOver(to line: Int, with proxy: ScrollViewProxy) async {
        if !reduceMotion {
            withAnimation(.easeOut(duration: LyricsFollow.fadeOutSeconds)) { hidden = true }
            try? await Task.sleep(for: .seconds(LyricsFollow.fadeOutSeconds))
        }
        await place(line, times: LyricsFollow.placings, with: proxy)
        if !Task.isCancelled, hidden { withAnimation(.easeOut(duration: LyricsFollow.fadeInSeconds)) { hidden = false } }
        await settle(at: line, with: proxy)
    }

    /// Once everything rests (a glide from before the seek may still have run), the place is checked. Right already,
    /// nothing moves.
    private func settle(at line: Int, with proxy: ScrollViewProxy) async {
        try? await Task.sleep(for: .seconds(0.65))
        if Task.isCancelled { return }
        if reduceMotion { return await place(line, times: 1, with: proxy) }
        withAnimation(.smooth(duration: 0.25)) { proxy.scrollTo(line, anchor: Self.anchor) }
    }

    /// Puts `line` in its place without animation, `times` times with a layout between them.
    private func place(_ line: Int, times: Int, with proxy: ScrollViewProxy) async {
        var instant = Transaction()
        instant.disablesAnimations = true
        for _ in 0..<times {
            if Task.isCancelled { return }
            withTransaction(instant) { proxy.scrollTo(line, anchor: Self.anchor) }
            try? await Task.sleep(for: .milliseconds(34))
        }
    }

    /// Scrolling by hand sharpens the far lines at once; only a new sung line animates them.
    private func setManualScroll(_ date: Date?) {
        var instant = Transaction()
        instant.disablesAnimations = true
        withTransaction(instant) { manualScrollAt = date }
    }
}

/// The sung line, and how often the song went somewhere else: a seek within a line brings it back to its place too.
private struct LyricStep: Equatable {
    var line: Int?
    var jumps = 0
}

/// What the synced lyrics know about their list. Nothing here redraws anything.
@MainActor
private final class LyricList {
    /// The lines that have their real height.
    var laidOut: Set<Int> = []
    /// The line the list was put at last.
    var placed: Int?
    /// The finger is on it.
    var isHeld = false
    private var task: Task<Void, Never>?

    /// The last step of getting to a line. Only the newest runs.
    func run(_ work: @escaping @MainActor () async -> Void) {
        task?.cancel()
        task = Task { await work() }
    }

    func stop() {
        task?.cancel()
        task = nil
    }
}

private struct LyricCue {
    let index: Int
    let time: TimeInterval
}

/// The only lyrics view that reads the playback time. It sets `step` when the sung line changes or the song jumps, so
/// the half-second time tick redraws nothing else.
private struct LyricsClock: View {
    let cues: [LyricCue]
    @Binding var step: LyricStep
    @Environment(AppModel.self) private var model
    @Environment(\.remoteClock) private var remote

    private struct Place: Equatable {
        let time: TimeInterval
        let line: Int?
    }

    var body: some View {
        let time = remote?.currentTime ?? model.player.currentTime
        Color.clear
            .frame(width: 0, height: 0)
            .accessibilityHidden(true)
            .onChange(of: Place(time: time, line: Self.line(in: cues, at: time))) { old, new in
                var next = step
                next.line = new.line
                // Not when the list was put there already as it opened (`onAppear`).
                let isThere = new.line == step.line && new.line != old.line
                if !isThere, LyricsFollow.jumped(from: old.time, to: new.time) { next.jumps += 1 }
                if next != step { step = next }
            }
    }

    /// The last line whose time has come. A quarter second early, so a line lights as it's sung.
    static func line(in cues: [LyricCue], at time: TimeInterval) -> Int? {
        let now = time + 0.25
        var low = 0, high = cues.count
        while low < high {
            let mid = (low + high) / 2
            if cues[mid].time <= now { low = mid + 1 } else { high = mid }
        }
        return low > 0 ? cues[low - 1].index : nil
    }
}

/// One synced line. Equatable on what it shows, so a new sung line redraws only the rows whose look changes.
/// The dimming is view opacity, not a text color: an animated text color redraws the glyphs on the CPU every frame.
/// Lines blur a little more the further they are from the sung one; rows are lazy, so only the few on screen carry
/// the filter. The style (Settings › Now Playing › Lyrics Style) adds a glow in the song's color (Glow), more blur
/// and a larger sung line (Focus), a hop (Bounce) or words rising one by one (Wave).
struct LyricRow: View, Equatable {
    enum Emphasis: Equatable {
        case active, sung, upcoming

        init(_ i: Int, active: Int?) {
            guard let active else { self = .upcoming; return }
            self = i == active ? .active : i < active ? .sung : .upcoming
        }

        /// The sung line is white; the others stay at 3:1 or better against the backdrop (Now Playing dims it
        /// further in lyrics mode): sung lines at 50% white, upcoming ones at 56%.
        var opacity: Double {
            switch self {
            case .active: 1
            case .sung: 0.5
            case .upcoming: 0.56
            }
        }
    }

    let text: String
    /// Not shown, but `seek` goes there: without it in `==`, a row would keep the old place after the lyrics were moved.
    var time: TimeInterval?
    let emphasis: Emphasis
    let blur: CGFloat
    var style: LyricsStyle = .classic
    var accent: Color = .white
    /// The line in the listener's language, smaller below it.
    var below: String?
    /// A tap says that the line is sung now (the lyrics are being moved).
    var syncs = false
    /// Smaller, for the preview in Settings.
    var compact = false
    let seek: () -> Void
    /// Large, like Apple Music's lyrics, and still following Dynamic Type.
    @ScaledMetric(relativeTo: .title) private var size: CGFloat = 30
    /// Settings › Now Playing › Lyrics Size and Lyrics Alignment (`LyricsLook`), as on Windows.
    @AppStorage(LyricsLook.sizeKey) private var sizeChoice = "medium"
    @AppStorage(LyricsLook.alignKey) private var alignChoice = "left"
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// Counts the times this line became the sung one: Bounce hops on each.
    @State private var hops = 0

    /// No blur on the sung line and its neighbours, then a little more per line; Focus blurs more, from the
    /// neighbours on.
    static func blur(distance: Int, style: LyricsStyle = .classic) -> CGFloat {
        if style == .focus { return distance == 0 ? 0 : min(6, 1.2 + CGFloat(distance - 1) * 1.4) }
        return distance <= 1 ? 0 : min(2.4, CGFloat(distance - 1) * 0.8)
    }

    static func == (a: LyricRow, b: LyricRow) -> Bool {
        a.text == b.text && a.time == b.time && a.emphasis == b.emphasis && a.blur == b.blur && a.style == b.style && a.accent == b.accent
            && a.compact == b.compact && a.below == b.below && a.syncs == b.syncs
    }

    private var scale: CGFloat {
        if reduceMotion || emphasis == .active { return 1 }
        return style == .focus ? 0.86 : 0.95
    }

    private var opacity: Double {
        style == .focus && emphasis != .active ? emphasis.opacity * 0.9 : emphasis.opacity
    }

    var body: some View {
        let shown = text.isEmpty ? "♪" : text
        let fontSize = (compact ? size * 0.68 : size) * LyricsLook.scale(sizeChoice)
        let centered = alignChoice == "center"
        let lines: TextAlignment = centered ? .center : .leading
        Button(action: seek) {
            VStack(alignment: centered ? .center : .leading, spacing: 4) {
                if style == .wave {
                    WaveWords(text: shown, risen: emphasis != .upcoming, spacing: fontSize * 0.26, centered: centered)
                } else {
                    Text(shown).multilineTextAlignment(lines)
                }
                if let below {
                    Text(verbatim: below)
                        .font(.system(size: fontSize * 0.6, weight: .semibold))
                        .multilineTextAlignment(lines)
                        .opacity(0.85)
                }
            }
            .font(.system(size: fontSize, weight: .bold))
            .frame(maxWidth: .infinity, alignment: centered ? .center : .leading)
            .foregroundStyle(.white)
            .modifier(GlowModifier(on: style == .glow && emphasis == .active, enabled: style == .glow, accent: accent))
            .opacity(opacity)
            .scaleEffect(scale, anchor: centered ? .center : .leading)
            .blur(radius: blur)
            .modifier(BounceModifier(enabled: style == .bounce, hops: hops))
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .animation(.smooth(duration: 0.45), value: emphasis)
        .animation(.smooth(duration: 0.45), value: blur)
        .onChange(of: emphasis) { _, new in if new == .active { hops += 1 } }
        .accessibilityAddTraits(emphasis == .active ? .isSelected : [])
        .accessibilityHint(syncs ? Text("Sets this line as the one sung right now") : Text(verbatim: ""))
    }
}

/// Glow: the sung line shines in the song's color. Only Glow carries the shadows at all.
private struct GlowModifier: ViewModifier {
    let on: Bool
    let enabled: Bool
    let accent: Color

    func body(content: Content) -> some View {
        if enabled {
            content
                .shadow(color: accent.opacity(on ? 0.95 : 0), radius: 5)
                .shadow(color: accent.opacity(on ? 0.7 : 0), radius: 16)
        } else {
            content
        }
    }
}

/// Bounce: a quick dip and spring up when the line becomes the sung one.
private struct BounceModifier: ViewModifier {
    let enabled: Bool
    let hops: Int

    func body(content: Content) -> some View {
        if enabled {
            content.keyframeAnimator(initialValue: BounceMotion(), trigger: hops) { view, motion in
                view.scaleEffect(motion.scale, anchor: .leading).offset(y: motion.lift)
            } keyframes: { _ in
                KeyframeTrack(\.scale) {
                    CubicKeyframe(0.93, duration: 0.08)
                    SpringKeyframe(1.06, duration: 0.22, spring: .snappy)
                    SpringKeyframe(1, duration: 0.4, spring: .bouncy)
                }
                KeyframeTrack(\.lift) {
                    CubicKeyframe(14, duration: 0.08)
                    SpringKeyframe(-5, duration: 0.22, spring: .snappy)
                    SpringKeyframe(0, duration: 0.4, spring: .bouncy)
                }
            }
        } else {
            content
        }
    }
}

private struct PlainLyrics: View {
    let lyrics: Lyrics
    let below: [String?]?

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 14) {
                ForEach(Array(lyrics.lines.enumerated()), id: \.offset) { i, line in
                    VStack(alignment: .leading, spacing: 2) {
                        Text(line.text).font(.title3.weight(.semibold)).foregroundStyle(.white.opacity(0.85))
                        if let text = below?[i] { Text(verbatim: text).font(.subheadline.weight(.medium)).foregroundStyle(.white.opacity(0.7)) }
                    }
                    .accessibilityElement(children: .combine)
                }
                if let source = lyrics.source {
                    Text(lyricsCredit(source)).font(.footnote).foregroundStyle(.white.opacity(0.5)).padding(.top, 12)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.vertical, 24)
        }
        .scrollIndicators(.hidden)
    }
}

// MARK: Queue

/// Up Next: shuffle, repeat and autoplay, then the queue. Every row has a reorder handle: drag it to move the song
/// (the row lifts on a glass card and the others make room). Tap a row to play it; touch and hold for Play Now,
/// Play Next and Remove.
///
/// Not a `List`: its reorder lifts a snapshot of the cell on an opaque background, a dark slab over this backdrop.
struct QueuePane: View {
    @Environment(AppModel.self) private var model
    @State private var showsPlayed = false

    var body: some View {
        let player = model.player
        let upNext = Array(player.upNext)
        let played = Array(player.queue.prefix(player.currentIndex ?? 0))
        // The queue is the list being played: one list of all its songs with the current one in it (the list opens
        // there), instead of Played Before and Playing Next apart. Autoplay's songs follow at its end.
        let oneList = player.currentEntry != nil
        VStack(spacing: 10) {
            QueueToggles()
            if !played.isEmpty, !oneList {
                PlayedBefore(entries: Array(played.suffix(50)), expanded: $showsPlayed)
            }
            HStack(spacing: 0) {
                VStack(alignment: .leading, spacing: 1) {
                    (oneList ? Text("Queue") : Text("Playing Next")).font(.headline).foregroundStyle(.white)
                    if let context = player.currentContext {
                        (player.currentEntry?.isDiscovery == true ? Text("Discovered for you")
                            : context.kind == .autoplay ? Text("Autoplay: similar music") : Text("From \(context.sourceName)"))
                            .font(.subheadline).foregroundStyle(.white.opacity(0.6)).lineLimit(1)
                    }
                }
                .accessibilityElement(children: .combine)
                .accessibilityAddTraits(.isHeader)
                Spacer(minLength: 8)
                if let current = player.current, !upNext.isEmpty {
                    // How this song goes into the next one (Flow).
                    TransitionMenu(track: current, next: player.nextEntry?.track, area: 44)
                        .labelStyle(.iconOnly)
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.white.opacity(0.8))
                        .accessibilityLabel("Transition into the Next Song")
                }
                if let current = player.current {
                    Menu {
                        // The whole list as it shows (Android saves the same): the songs played, the current one and
                        // what follows (also a list's front behind its end); Autoplay's songs only when there is nothing else.
                        Button("Save Queue as Playlist", systemImage: "text.badge.plus") {
                            let own = player.queue.filter { !$0.isAutoplay }.map(\.track)
                            let tracks = !own.isEmpty ? own : (oneList || showsPlayed ? played.map(\.track) : []) + [current] + upNext.map(\.track)
                            let title = player.currentContext.flatMap { $0.kind == .autoplay || $0.title.isEmpty ? nil : String(localized: "\($0.kind == .radio ? TitleNoise.display($0.title) : $0.title) Queue", bundle: .app) }
                                ?? String(localized: "Queue of \(Date().formatted(Date.FormatStyle(date: .abbreviated, time: .omitted, locale: AppLanguage.locale)))", bundle: .app)
                            let mix = model.mixes.create(title: title, tracks: tracks)
                            model.show(AppModel.Toast(text: String(localized: "Saved as \(mix.title)", bundle: .app), symbol: "text.badge.plus"))
                        }
                        EarlierQueuesMenu()
                        // In the menu, not a button beside it: a near miss no longer empties the queue.
                        if !upNext.isEmpty {
                            Button("Clear Queue", systemImage: "xmark.circle", role: .destructive) {
                                let cleared = withAnimation { player.clearUpNext(includingAutoplay: true) }
                                if let cleared {
                                    model.show(AppModel.Toast(text: String(localized: "Queue cleared", bundle: .app), symbol: "xmark.circle.fill",
                                                              undo: { [player] in withAnimation { player.restoreUpNext(cleared) } }))
                                }
                            }
                        }
                    } label: {
                        Image(systemName: "ellipsis")
                            .font(.subheadline.weight(.semibold))
                            .foregroundStyle(.white.opacity(0.8))
                            .frame(width: 44, height: 44)
                            .contentShape(.rect)
                    }
                    .accessibilityLabel("Queue Options")
                }
            }
            // The menus' symbols end at the edge, their touch area a little past it.
            .padding(.trailing, -12)
            if oneList, let current = player.currentEntry {
                ReorderableQueue(entries: upNext, before: played, current: current)
            } else if upNext.isEmpty {
                Text(player.repeatsPlaylist ? "The playlist starts over after this song."
                    : model.playback.settings.autoplay ? "Autoplay picks similar songs when the queue ends." : "Nothing playing next.")
                    .font(.subheadline)
                    .foregroundStyle(.white.opacity(0.6))
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            } else {
                ReorderableQueue(entries: upNext)
            }
        }
        .frame(maxHeight: .infinity)
    }
}

/// The songs before the current one in this queue, folded away by default; tap one to go back to it.
private struct PlayedBefore: View {
    let entries: [QueueEntry]
    @Binding var expanded: Bool
    @Environment(AppModel.self) private var model

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Button {
                withAnimation(.snappy) { expanded.toggle() }
            } label: {
                HStack(spacing: 6) {
                    Text("Played Before").font(.headline).foregroundStyle(.white)
                    Text(verbatim: "\(entries.count)").font(.subheadline).foregroundStyle(.white.opacity(0.5))
                    Spacer()
                    Image(systemName: "chevron.down")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.white.opacity(0.7))
                        .rotationEffect(.degrees(expanded ? 180 : 0))
                }
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityValue(expanded ? Text("Shown") : Text("Hidden"))
            if expanded {
                ScrollViewReader { proxy in
                    ScrollView {
                        LazyVStack(spacing: 0) {
                            ForEach(entries, id: \.uid) { entry in
                                Button {
                                    model.jump(to: entry.uid)
                                } label: {
                                    HStack(spacing: 12) {
                                        ArtworkView(artwork: entry.track.artwork, points: 36)
                                            .frame(width: 36, height: 36)
                                            .clipShape(.rect(cornerRadius: 5))
                                        VStack(alignment: .leading, spacing: 0) {
                                            Text(entry.track.displayTitle).foregroundStyle(.white.opacity(0.75)).lineLimit(1)
                                            Text(entry.track.artistLine).font(.footnote).foregroundStyle(.white.opacity(0.45)).lineLimit(1)
                                        }
                                        Spacer(minLength: 0)
                                    }
                                    .padding(.vertical, 5)
                                    .contentShape(.rect)
                                }
                                .buttonStyle(.plain)
                                .id(entry.uid)
                                .contextMenu {
                                    Button("Play Now", systemImage: "play") { model.jump(to: entry.uid) }
                                }
                            }
                        }
                    }
                    .frame(maxHeight: 190)
                    .scrollIndicators(.hidden)
                    // The latest one, right above the current song, in view.
                    .onAppear { if let last = entries.last { proxy.scrollTo(last.uid, anchor: .bottom) } }
                }
                .transition(.opacity.combined(with: .move(edge: .top)))
            }
        }
    }
}

private struct ReorderableQueue: View {
    let entries: [QueueEntry]
    /// One list (`QueuePane`): the songs reached before the current one, and the current one.
    var before: [QueueEntry] = []
    var current: QueueEntry?
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// The row being dragged, where it is in `entries` now and how far the finger moved. Kept by identity: when the
    /// queue changes mid-drag (playback advances, autoplay adds songs) `from` follows the song, and the drag ends
    /// if the song left Up Next.
    @State private var drag: (uid: UUID, from: Int, dy: CGFloat)?
    /// The row being swiped sideways to remove it, and how far.
    @State private var swipe: (uid: UUID, dx: CGFloat)?
    /// 58 pt at the default text size, growing with Dynamic Type so two lines of scaled text fit; the reorder math
    /// uses the same height.
    @ScaledMetric(relativeTo: .body) private var rowHeight: CGFloat = 58
    /// The current song's row in one list.
    private static let nowRow = "queue.now"

    var body: some View {
        let player = model.player
        // Not always the first one: a song that can't play stays in the list and is skipped.
        let next = player.nextEntry?.uid
        ScrollViewReader { proxy in
        ScrollView {
            LazyVStack(spacing: 0) {
                if let current {
                    // Ids of their own as well: a song that was heard moves from below the current one to above it (and
                    // back with Previous), and under the same uid it stayed drawn as a song still to come.
                    ForEach(before, id: \.playedRowID) { entry in
                        PlayedRow(entry: entry)
                            .frame(height: rowHeight)
                            .contentShape(.rect)
                            .onTapGesture { model.jump(to: entry.uid) }
                            .contextMenu { Button("Play Now", systemImage: "play") { model.jump(to: entry.uid) } }
                            .accessibilityAction(named: "Play Now") { model.jump(to: entry.uid) }
                    }
                    // An id of its own, not the song's: the song's uid also names its row above or below, and with both
                    // the list kept showing the song before as the one playing after a song was picked.
                    PlayedRow(entry: current, isCurrent: true)
                        .frame(height: rowHeight)
                        .id(Self.nowRow)
                }
                ForEach(Array(entries.enumerated()), id: \.element.uid) { offset, entry in
                    let lifted = drag?.uid == entry.uid
                    let uid = entry.uid
                    let whySkipped = model.whySkipped(entry)
                    QueueRow(entry: entry, isNext: uid == next, whySkipped: whySkipped, lifted: lifted, divider: offset < entries.count - 1 && !lifted) {
                        handle(entry, at: offset)
                    }
                    // Swipe left to remove, as in a list; the row slides out of the way and Undo brings it back.
                    .offset(x: swipe?.uid == uid ? min(0, swipe?.dx ?? 0) : 0)
                    .background(alignment: .trailing) {
                        if swipe?.uid == uid {
                            Image(systemName: "minus.circle.fill").font(.title3).foregroundStyle(.red)
                                .padding(.trailing, 18)
                                .opacity(min(1, Double(-(swipe?.dx ?? 0)) / 90))
                        }
                    }
                    .simultaneousGesture(swipeToRemove(uid), including: drag == nil ? .all : .none)
                    .frame(height: rowHeight)
                    .offset(y: lifted ? drag?.dy ?? 0 : shift(for: offset))
                    .zIndex(lifted ? 1 : 0)
                    .contentShape(.rect)
                    .onTapGesture { model.jump(to: uid) }
                    // Every action names the song by its id and finds it when it runs, never by a captured offset.
                    .contextMenu {
                        Button("Play Now", systemImage: "play") { model.jump(to: uid) }
                        if offset > 0 {
                            Button("Play Next", systemImage: "text.line.first.and.arrowtriangle.forward") {
                                player.moveUpNext(uid: uid, by: -entries.count)
                            }
                        }
                        if whySkipped != nil { versionButton(entry) }
                        TransitionMenu(track: entry.track, next: entries[(offset + 1)...].first { model.whySkipped($0) == nil }?.track)
                        if uid == next { FlowEditorButton() }
                        Divider()
                        Button("Remove from Queue", systemImage: "minus.circle", role: .destructive) { remove(uid) }
                    }
                    .accessibilityAction(named: "Play Now") { model.jump(to: uid) }
                    .accessibilityAction(named: "Move Up") { player.moveUpNext(uid: uid, by: -1) }
                    .accessibilityAction(named: "Move Down") { player.moveUpNext(uid: uid, by: 1) }
                    .accessibilityAction(named: "Remove from Queue") { remove(uid) }
                    .accessibilityActions {
                        if whySkipped != nil { versionButton(entry) }
                        if uid == next { FlowEditorButton() }
                    }
                }
            }
            .padding(.bottom, 24)
        }
        .scrollIndicators(.hidden)
        .scrollDisabled(drag != nil)
        .contentMargins(.top, 4, for: .scrollContent)
        // The current song near the top, the songs before it above, in reach by scrolling back. Once more after the
        // first layout: a long list isn't measured yet when it appears.
        .onAppear { if current != nil { proxy.scrollTo(Self.nowRow, anchor: UnitPoint(x: 0.5, y: 0.3)) } }
        .task {
            try? await Task.sleep(for: .milliseconds(80))
            if current != nil { proxy.scrollTo(Self.nowRow, anchor: UnitPoint(x: 0.5, y: 0.3)) }
        }
        .onChange(of: current?.uid) { _, uid in
            guard uid != nil else { return }
            withAnimation(reduceMotion ? nil : .snappy) { proxy.scrollTo(Self.nowRow, anchor: UnitPoint(x: 0.5, y: 0.3)) }
        }
        // Rows fade out at both edges instead of stopping hard at the header or the scrubber.
        .mask {
            VStack(spacing: 0) {
                LinearGradient(colors: [.clear, .black], startPoint: .top, endPoint: .bottom).frame(height: 14)
                Rectangle()
                LinearGradient(colors: [.black, .clear], startPoint: .top, endPoint: .bottom).frame(height: 28)
            }
        }
        .sensoryFeedback(.selection, trigger: target)
        .onChange(of: entries.map(\.uid)) { _, uids in
            guard let current = drag else { return }
            if let index = uids.firstIndex(of: current.uid) {
                drag?.from = index
            } else {
                drag = nil
            }
        }
        }
    }

    /// For a song that will be skipped: another recording of it may play in its place.
    @ViewBuilder private func versionButton(_ entry: QueueEntry) -> some View {
        let song = entry.playsFor ?? entry.track
        if song.provider == .local {
            Button("Change Match…", systemImage: "arrow.triangle.swap") { model.ownMatching = song }
        } else {
            Button("Choose Another Version", systemImage: "arrow.triangle.swap") { model.chooseVersion(for: song) }
        }
    }

    /// Takes the song out of the queue and offers Undo.
    private func remove(_ uid: UUID) {
        let player = model.player
        let title = entries.first { $0.uid == uid }?.track.displayTitle ?? ""
        guard let removed = withAnimation(reduceMotion ? nil : .snappy(duration: 0.25), { player.removeUpNext([uid], undoManager: nil) })
        else { return }
        model.show(AppModel.Toast(text: String(localized: "Removed “\(title)”", bundle: .app), symbol: "minus.circle.fill",
                                  undo: { [player] in withAnimation { player.restoreUpNext(removed) } }))
    }

    /// A sideways swipe on a row: only when it is clearly sideways, so scrolling the queue still works.
    private func swipeToRemove(_ uid: UUID) -> some Gesture {
        DragGesture(minimumDistance: 18)
            .onChanged { value in
                guard abs(value.translation.width) > abs(value.translation.height) * 1.5 || swipe?.uid == uid else { return }
                swipe = (uid, value.translation.width)
            }
            .onEnded { value in
                guard swipe?.uid == uid else { return }
                if value.translation.width < -90 || value.predictedEndTranslation.width < -220 {
                    swipe = nil
                    remove(uid)
                } else {
                    withAnimation(.snappy(duration: 0.2)) { swipe = nil }
                }
            }
    }

    /// Where the dragged row would land now, in `entries`.
    private var target: Int? {
        guard let drag else { return nil }
        return min(entries.count - 1, max(0, drag.from + places(drag.dy)))
    }

    /// Whole rows the finger has moved.
    private func places(_ dy: CGFloat) -> Int { Int((dy / rowHeight).rounded()) }

    /// Rows between the dragged row's place and its landing place slide over by one row.
    private func shift(for offset: Int) -> CGFloat {
        guard let drag, let target else { return 0 }
        if drag.from < offset, offset <= target { return -rowHeight }
        if target <= offset, offset < drag.from { return rowHeight }
        return 0
    }

    private func handle(_ entry: QueueEntry, at offset: Int) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .global)
            .onChanged { value in
                if drag == nil {
                    withAnimation(reduceMotion ? nil : .snappy(duration: 0.2)) { drag = (entry.uid, offset, 0) }
                }
                guard drag?.uid == entry.uid else { return }
                var transaction = Transaction()
                transaction.animation = reduceMotion ? nil : .interactiveSpring(response: 0.25, dampingFraction: 0.86)
                withTransaction(transaction) { drag?.dy = value.translation.height }
            }
            .onEnded { _ in
                guard let drag, drag.uid == entry.uid else { return }
                let delta = places(drag.dy)
                withAnimation(reduceMotion ? nil : .snappy(duration: 0.25)) {
                    self.drag = nil
                    // By identity and relative to where the song is now (it may have moved since the drag began).
                    if delta != 0 { model.player.moveUpNext(uid: drag.uid, by: delta) }
                }
            }
    }
}

private struct QueueToggles: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var settings = model.playback.settings
        // Shuffle and Repeat are in the controls right below; only Autoplay belongs to the queue alone.
        HStack(spacing: 10) {
            // Like a song radio: similar music keeps playing when the queue ends.
            toggle("Autoplay", label: "Autoplay", symbol: "dot.radiowaves.left.and.right", isOn: settings.autoplay) { settings.autoplay.toggle() }
        }
    }

    /// A capsule with the symbol and a short name beside it; `title` is the longer name VoiceOver reads.
    private func toggle(_ title: LocalizedStringKey, label: LocalizedStringKey, symbol: String, isOn: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 5) {
                Image(systemName: symbol)
                    .font(.footnote.weight(.semibold))
                Text(label)
                    .font(.footnote.weight(.semibold))
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
            }
                .padding(.horizontal, 8)
                .frame(maxWidth: .infinity, minHeight: 34)
                .foregroundStyle(isOn ? Color.black : Color.white)
                .background(isOn ? AnyShapeStyle(.white.opacity(0.9)) : AnyShapeStyle(.white.opacity(0.14)), in: .capsule)
                .contentShape(.capsule)
        }
        .buttonStyle(PressScale())
        .accessibilityLabel(title)
        .accessibilityValue(isOn ? "On" : "Off")
        .sensoryFeedback(.selection, trigger: isOn)
    }
}

private extension QueueEntry {
    /// The row id of a song above the current one in one list, apart from its id below it.
    var playedRowID: String { "played." + uid.uuidString }
}

/// A song of the one-list queue that was reached already (dimmed; tap to go back to it), or the current one (marked).
private struct PlayedRow: View {
    let entry: QueueEntry
    var isCurrent = false

    var body: some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: entry.track.artwork, points: 44)
                .frame(width: 44, height: 44)
                .clipShape(.rect(cornerRadius: 6))
                .opacity(isCurrent ? 1 : 0.6)
            VStack(alignment: .leading, spacing: 1) {
                Text(entry.track.displayTitle).foregroundStyle(.white.opacity(isCurrent ? 1 : 0.6)).fontWeight(isCurrent ? .semibold : .regular).lineLimit(1)
                Text(entry.track.artistLine).font(.subheadline).foregroundStyle(.white.opacity(isCurrent ? 0.7 : 0.4)).lineLimit(1)
            }
            Spacer(minLength: 0)
            if isCurrent {
                Image(systemName: "speaker.wave.2.fill")
                    .font(.subheadline)
                    .foregroundStyle(.white.opacity(0.85))
                    .frame(width: 44, height: 44)
                    .accessibilityLabel("Now Playing")
            }
        }
        .padding(.horizontal, 10)
        .background {
            if isCurrent { RoundedRectangle(cornerRadius: 12, style: .continuous).fill(.white.opacity(0.1)) }
        }
        .padding(.horizontal, -10)
        .accessibilityElement(children: .combine)
    }
}

private struct QueueRow<Handle: Gesture>: View {
    let entry: QueueEntry
    /// The song that comes next: Flow's way into it stands under its artist.
    var isNext = false
    /// It can't play and is skipped at its turn: why. The row stays as tall and where it is.
    var whySkipped: String?
    var lifted = false
    var divider = true
    let handle: () -> Handle
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var isSkipped: Bool { whySkipped != nil }

    var body: some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: entry.track.artwork, points: 44)
                .frame(width: 44, height: 44)
                .clipShape(.rect(cornerRadius: 6))
                .opacity(isSkipped ? 0.45 : 1)
            VStack(alignment: .leading, spacing: 1) {
                Text(entry.track.displayTitle).foregroundStyle(.white).lineLimit(1)
                    .opacity(isSkipped ? 0.45 : 1)
                ZStack(alignment: .leading) {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        // Shuffle & Discover put this song in, it isn't from the playlist.
                        if entry.isDiscovery { DiscoveryBadge().foregroundStyle(.white.opacity(0.85)) }
                        WishBadge(entry: entry.uid)
                        Text(entry.track.artistLine).font(.subheadline).foregroundStyle(.white.opacity(0.6)).lineLimit(1)
                    }
                    .opacity(isSkipped ? 0 : 1)
                    if let whySkipped {
                        Text("Will be skipped").font(.subheadline).foregroundStyle(.white.opacity(0.7)).lineLimit(1)
                            .accessibilityLabel(Text("Will be skipped: \(whySkipped)"))
                            .transition(.opacity)
                    }
                }
                FlowQueueLine(next: isNext ? entry.track : nil)
            }
            .modifier(FlowQueueMotion(next: isNext ? entry.track : nil))
            Spacer(minLength: 0)
            if entry.isAutoplay {
                Image(systemName: "dot.radiowaves.left.and.right").font(.caption).foregroundStyle(.white.opacity(0.5)).accessibilityLabel("Autoplay")
            }
            Image(systemName: "line.3.horizontal")
                .font(.body.weight(.medium))
                .foregroundStyle(.white.opacity(lifted ? 0.9 : 0.45))
                .frame(width: 44, height: 44)
                .contentShape(.rect)
                .gesture(handle())
                .accessibilityHidden(true)
        }
        // The lifted card reaches 10 pt past the row on each side, so the row's content doesn't move when lifted.
        .animation(.easeInOut(duration: reduceMotion ? 0.2 : 0.35), value: isSkipped)
        .padding(.horizontal, 10)
        .background {
            if lifted {
                RoundedRectangle(cornerRadius: 14, style: .continuous)
                    .fill(.white.opacity(0.12))
                    .glassEffect(.regular, in: .rect(cornerRadius: 14, style: .continuous))
                    .overlay { RoundedRectangle(cornerRadius: 14, style: .continuous).strokeBorder(.white.opacity(0.18), lineWidth: 0.5) }
                    .shadow(color: .black.opacity(0.28), radius: 14, y: 8)
                    .padding(.vertical, 2)
            }
        }
        .padding(.horizontal, -10)
        .overlay(alignment: .bottom) {
            if divider {
                Rectangle().fill(.white.opacity(0.15)).frame(height: 0.5).padding(.leading, 56)
            }
        }
        .scaleEffect(lifted ? 1.03 : 1)
        .accessibilityElement(children: .combine)
    }
}

extension RepeatMode {
    var next: RepeatMode {
        switch self {
        case .off: .all
        case .all: .one
        case .one: .off
        }
    }
}

/// "Lyrics from LRCLIB", or the provider's own credit line as given ("Source: LyricFind").
func lyricsCredit(_ source: String) -> String {
    source.lowercased().hasPrefix("source") ? source : String(localized: "Lyrics from \(source)", bundle: .app)
}
