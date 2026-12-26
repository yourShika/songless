import AVKit
import OpenMusicCore
import SwiftUI
import YouTubeMusicKit

/// Full-screen Now Playing: artwork over a backdrop sampled from it, scrubber, transport, system volume, AirPlay,
/// and two modes that swap the artwork for synced lyrics or the Up Next queue. Always dark, like Apple Music.
struct NowPlayingView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.displayScale) private var displayScale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// Compact height: the phone turned sideways, where the lyrics sit beside the song.
    @Environment(\.verticalSizeClass) private var verticalSizeClass
    @Namespace private var art
    /// The colors sampled for the song on show. Nil until the first sample of this presentation.
    @State private var palette: ArtworkPalette?
    /// The song's music-video loop (Canvas), once found; shown after its first frame is ready.
    /// Usually one. On a skip the old loop stays until the new one's first frame is ready and the two crossfade, so
    /// going from one Canvas song to the next never flashes the cover in between; the newest is last.
    @State private var canvases: [CanvasSlot] = []
    /// For the small Canvas mark beside the grabber.
    @State private var canvasLookup: CanvasMark.State = .looking
    /// Which way the last skip went, so the next cover slides in from that side.
    @State private var skipForward = true
    /// Canvas was just turned on from its mark: say so if this song has none.
    @State private var announceMissing = false
    /// The cover following a finger (`CoverSwipe`), and the card flying out after a committed swipe.
    @State private var coverDrag = CoverDrag()
    /// The next song change came from a swipe, whose direction `skipForward` already holds.
    @State private var swipedSkip = false
    @State private var swipeCommits = 0
    /// Loops swiped off screen sideways: they stay (hidden) until the new song's loop takes over, as on any skip.
    @State private var canvasGone: Set<UUID> = []
    /// A swipe took a Canvas away: the cover stays hidden until the new song's loop shows, or turns out not to exist.
    @State private var awaitingCanvas = false
    /// Ends the wait after a swipe: the cover comes back after a moment, and the next loop crossfades in over it later.
    @State private var awaitingEnd: Task<Void, Never>?
    /// The song whose Canvas is being chosen (Choose Canvas… in the menu).
    @State private var canvasChooser: Track?
    /// The song whose lyrics are being chosen (Choose Lyrics… in the menu).
    @State private var lyricsChooser: Track?
    /// For the swipes down the system leaves out.
    @State private var closing = SwipeDownToClose()

    var body: some View {
        // Another device plays (Songless Hub): its song, with controls that send it commands.
        Group {
            if let remote = model.hub?.remote {
                RemoteNowPlayingView(remote: remote)
            } else {
                localBody
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { noteHeight($0) }
        // Nothing is typed here: the keyboard of the page below, or of a sheet that just closed, takes no room. Left over,
        // it pushed the whole player up by its height until the app was started anew.
        .ignoresSafeArea(.keyboard, edges: .bottom)
        .environment(\.swipeDownToClose, closing)
        .onAppear { closing.close = { [model] in model.isNowPlayingPresented = false } }
        // The phone may turn while this song plays here: sideways shows its lyrics beside it.
        .onChange(of: model.hub?.remote == nil, initial: true) { _, local in PlayerOrientation.allowLandscape(local) }
        .onDisappear { PlayerOrientation.allowLandscape(false) }
        .tempoSheet()
        .flowEditorSheet()
    }

    /// For the log, should the player ever leave a part of the screen empty again.
    private func noteHeight(_ height: CGFloat) {
        let windows = UIApplication.shared.connectedScenes.compactMap { ($0 as? UIWindowScene)?.keyWindow }
        guard let window = windows.first else { return }
        let missing = window.bounds.height - window.safeAreaInsets.top - window.safeAreaInsets.bottom - height
        if missing > 100, height > 0 { diag("ui", "Now Playing is \(Int(missing)) pt too short, keyboard \(KeyboardWatch.shared.isUp ? "up" : "down")") }
    }

    private var landscape: Bool { verticalSizeClass == .compact }

    private var localBody: some View {
        let player = model.player
        return ZStack {
            // Reopening for a song already sampled starts on its colors, not a fade from gray over the zoom.
            Backdrop(palette: palette ?? ArtworkPalette.cached(player.current?.artwork) ?? .neutral,
                     dimmed: model.nowPlayingMode == .lyrics || landscape)
            // Stays in place under Lyrics and Playing Next, hidden and paused, so it is back at once (and not a
            // black screen waiting for a new player) when the artwork returns.
            let shown = model.nowPlayingMode == .artwork && !landscape
            // A song without a Canvas, when the listener wants a picture then.
            if SoundPictureSetting.shared.isOn, shown, canvases.isEmpty, !model.canvasEnabled || canvasLookup == .none, let track = player.current {
                SoundPictureLayer(track: track, palette: palette ?? ArtworkPalette.cached(track.artwork) ?? .neutral, isPlaying: player.isPlaying)
                    .transition(.opacity)
            }
            ForEach(canvases) { slot in
                // A loop swiped away pauses (it is only waiting to be taken away), and isn't watched for stalls.
                CanvasLayer(clip: slot.clip, isPlaying: player.isPlaying && shown && !canvasGone.contains(slot.id), isReady: slot.ready && shown,
                            onReady: { canvasFrameReady(slot.id) }, onStuck: { canvasStuck(slot.id) })
                // A sideways swipe moves the loop itself, like the cover without one.
                .offset(x: canvasSwipeOffset)
                .opacity(canvasGone.contains(slot.id) ? 0 : 1 - (reduceMotion ? 0.6 : 0.25) * Double(coverDrag.axis == .horizontal ? coverDrag.progress : 0))
                .transition(.opacity)
            }
            if let track = player.current, landscape {
                LandscapePlayer(track: track, accent: songAccent, progress: progressAccent)
                    .transition(.opacity)
            } else if let track = player.current {
                // The player fills the screen; in the artwork view the lyrics card waits below it.
                ScrollViewReader { pageProxy in
                ScrollView {
                VStack(spacing: 0) {
                VStack(spacing: 0) {
                    topBar(track).closesOnSwipeDown()
                    switch model.nowPlayingMode {
                    case .artwork:
                        BigArtwork(track: track, cards: coverCards, isPlaying: player.isPlaying, namespace: art, forward: skipForward,
                                   drag: coverDrag, reduceMotion: reduceMotion)
                            .frame(maxHeight: .infinity)
                            // The loop takes the artwork's place (kept in the layout for the move to lyrics). Swiping
                            // sideways moves the loop itself, not the cover over it. After such a swipe the cover waits
                            // a moment for the next song's loop, so it doesn't flash between two; swiping again in that
                            // moment brings the cards back, so the finger moves something.
                            .opacity(canvasShowing || (awaitingCanvas && coverDrag.axis != .horizontal) ? 0 : 1)
                            // Swipes on the cover (or the Canvas in its place), like a stack of cards: left for the next
                            // song, right for the previous one. Up scrolls to the lyrics card, down closes, as anywhere.
                            .contentShape(.rect)
                            .gesture(CoverSwipe(closing: closing, changed: coverDragChanged, ended: coverDragEnded))
                            .closesOnSwipeDown()
                            .sensoryFeedback(.impact(weight: .light), trigger: swipeCommits)
                            .accessibilityAction(named: Text("Next")) { player.next() }
                            .accessibilityAction(named: Text("Previous")) { player.previous() }
                            .accessibilityAction(named: Text("Close")) { model.isNowPlayingPresented = false }
                        ZStack {
                            TitleRow(track: track, large: true)
                                .id(track.id)
                                .transition(.asymmetric(
                                    insertion: .opacity.combined(with: .offset(x: skipForward ? 28 : -28)),
                                    removal: .opacity.combined(with: .offset(x: skipForward ? -28 : 28))))
                        }
                        .opacity(1 - min(0.8, coverDrag.progress * 1.6))
                        .animation(.spring(response: 0.5, dampingFraction: 0.88), value: track.id)
                        .padding(.bottom, 18)
                        .closesOnSwipeDown()
                    case .lyrics:
                        CompactHeader(track: track, namespace: art).closesOnSwipeDown()
                        LyricsPane(track: track, accent: songAccent).id(track.id)
                    case .queue:
                        CompactHeader(track: track, namespace: art).closesOnSwipeDown()
                        QueuePane()
                    }
                    Controls(accent: progressAccent).closesOnSwipeDown()
                }
                .padding(.horizontal, 24)
                .padding(.bottom, 8)
                .containerRelativeFrame(.vertical)
                .id("player")
                if model.nowPlayingMode == .artwork, model.hasLyricsSource(track) {
                    LyricsCard(track: track, tint: cardTint) {
                        withAnimation(.smooth(duration: 0.4)) { model.nowPlayingMode = .lyrics }
                    }
                    .id(track.id)
                    .padding(.horizontal, 16)
                    .transition(.opacity)
                }
                }
                }
                .scrollIndicators(.hidden)
                // Lyrics and Playing Next have their own scrolling; the page only scrolls when there is a card.
                .scrollBounceBehavior(.basedOnSize)
                .onScrollGeometryChange(for: CGFloat.self) { $0.contentOffset.y + $0.contentInsets.top } action: { _, y in closing.pageOffset = y }
                .onDisappear { closing.pageOffset = 0 }
                // Left a few points off its top, the next swipe down would only scroll it back instead of closing.
                // Only after a finger: what VoiceOver scrolled into view stays there.
                .onScrollPhaseChange { before, phase, context in
                    let y = context.geometry.contentOffset.y + context.geometry.contentInsets.top
                    guard phase == .idle, before != .animating, PlayerSwipe.returnsToTop(from: y) else { return }
                    withAnimation(reduceMotion ? nil : .smooth(duration: 0.25)) { pageProxy.scrollTo("player", anchor: .top) }
                }
                .onChange(of: model.nowPlayingMode) { _, _ in pageProxy.scrollTo("player", anchor: .top) }
                .onChange(of: track.id) { _, _ in withAnimation { pageProxy.scrollTo("player", anchor: .top) } }
                }
            } else {
                ContentUnavailableView("Not Playing", systemImage: "music.note")
                    .onAppear { dismiss() }
            }
        }
        .preferredColorScheme(.dark)
        .foregroundStyle(.white)
        .tint(.white)
        .animation(.easeInOut(duration: 0.4), value: model.nowPlayingMode)
        .onChange(of: model.player.currentIndex) { old, new in
            // A swipe already chose the direction the covers move.
            if swipedSkip { swipedSkip = false; return }
            skipForward = (new ?? 0) >= (old ?? 0)
        }
        // Its own task, so turning Canvas on in the mark looks for this song's loop at once, and off takes it away.
        .task(id: "\(player.current?.id ?? "")|\(model.canvasEnabled)|\(model.canvasRevision)") {
            canvasLookup = .looking
            guard let track = player.current, model.canvasEnabled else {
                withAnimation(.easeInOut(duration: 0.5)) { canvases.removeAll(); awaitingCanvas = false }
                return
            }
            // Loops of songs skipped past that never showed are no use (they would never be shown): gone at once,
            // so quick skips don't leave several loading together.
            canvases.removeAll { !$0.ready && $0.trackID != track.id }
            // The last song's loop stays while this song's is on its way (it crossfades from it), so the cover doesn't
            // flash between two loops. Not longer: with no loop found within 0.4 s, or one that isn't on screen after
            // 1.5 s, the old song's picture goes, so it never plays on under the new song.
            // The saved loop of one of the listener's files plays on when a Private Session begins or ends.
            let staying = canvases.last { $0.trackID == track.id && model.keepsCanvas($0.clip, of: track) }?.id
            let leaving = canvases.map(\.id).filter { $0 != staying }
            let handOver = Task {
                try? await Task.sleep(for: .milliseconds(400))
                if !Task.isCancelled, canvasLookup == .loading { try? await Task.sleep(for: .milliseconds(1100)) }
                guard !Task.isCancelled else { return }
                withAnimation(.easeInOut(duration: 0.5)) {
                    canvases.removeAll { leaving.contains($0.id) }
                    awaitingCanvas = false
                }
            }
            defer { handOver.cancel() }
            if staying == nil {
                await loadCanvas(track)
            } else {
                canvasLookup = .loading
                announceMissing = false
            }
            if !Task.isCancelled, !canvases.contains(where: { !leaving.contains($0.id) }) {
                // No loop for this song: the cover comes back now.
                handOver.cancel()
                withAnimation(.easeInOut(duration: 0.5)) {
                    canvases.removeAll { leaving.contains($0.id) }
                    awaitingCanvas = false
                }
            }
            // Wait for the new loop's first frame (or the hand-over).
            while !Task.isCancelled, canvases.contains(where: { leaving.contains($0.id) }) {
                try? await Task.sleep(for: .milliseconds(100))
            }
            // The next song's loop is looked up in this song's last 30 s, so it's ready when it starts. Not sooner: a
            // song skipped early would have cost a search and a player request for nothing.
            while !Task.isCancelled {
                if let length = player.duration, length > 0, length - player.currentTime <= 30 { break }
                try? await Task.sleep(for: .seconds(2))
            }
            if !Task.isCancelled, let next = player.nextEntry?.track {
                // Its own task: a skip (which ends this one) mustn't cut the lookup short and leave the song without.
                Task { _ = await model.canvas(for: next) }
            }
        }
        .task(id: player.current?.id) {
            guard let track = player.current else { return }
            async let liked: Void = model.checkLiked(track)
            // Ready before Lyrics or Playing Next is tapped: the lyrics, and the small artwork the header flies to.
            async let lyrics: Void = model.prefetchLyrics(track)
            async let header: Void = CompactHeader.prepare(track, scale: displayScale)
            if let sampled = await ArtworkPalette.load(track.artwork, patience: .view) {
                if palette == nil, ArtworkPalette.cached(track.artwork) == sampled {
                    palette = sampled
                } else {
                    withAnimation(.easeInOut(duration: 0.6)) { palette = sampled }
                }
                ArtworkPalette.remember(sampled, for: track.artwork)
            }
            _ = await (liked, lyrics, header)
        }
        .accessibilityAction(.escape) { dismiss() }
        .sheet(item: $canvasChooser) { song in
            CanvasChooser(song: song).sheetToasts()
        }
        .sheet(item: $lyricsChooser) { song in
            LyricsVersionsSheet(track: song).sheetToasts()
        }
        // Karaoke (and its Reduce Vocals) belongs to the full lyrics: leaving them ends it.
        .onChange(of: model.nowPlayingMode) { _, mode in if mode != .lyrics { model.karaoke = false } }
        .onDisappear { model.karaoke = false }
    }

    /// The played part of the progress bar: the song's color (Settings › Now Playing), else white. Changes with the
    /// palette, which animates on song change.
    private var progressAccent: Color {
        guard model.songColoredProgress else { return .white }
        return (palette ?? ArtworkPalette.cached(model.player.current?.artwork))?.accent ?? .white
    }

    /// The song's color for the lyrics' Glow and karaoke, whatever the progress bar does.
    private var songAccent: Color {
        (palette ?? ArtworkPalette.cached(model.player.current?.artwork))?.accent ?? .white
    }

    /// The lyrics card's color: the middle of the cover, deepened.
    private var cardTint: Color {
        let p = palette ?? ArtworkPalette.cached(model.player.current?.artwork) ?? .neutral
        return p.colors[4].mix(with: .black, by: 0.35)
    }

    private func coverDragChanged(_ drag: CoverDrag) {
        coverDrag = drag
    }

    /// The covers a swipe can reach: the song before and after this one in the queue (the first one again after the last
    /// with Repeat All), past those that are skipped because they can't play. Each card is its queue entry, so the one that
    /// slides in stays the same view once it is current.
    private var coverCards: [CoverCard] {
        let player = model.player
        guard let current = player.currentEntry else { return [] }
        var cards = [CoverCard(id: current.uid, role: 0, track: current.track)]
        if let previous = player.entryBefore, previous.uid != current.uid {
            cards.append(CoverCard(id: previous.uid, role: -1, track: previous.track))
        }
        if let next = player.nextEntry, !cards.contains(where: { $0.id == next.uid }) {
            cards.append(CoverCard(id: next.uid, role: 1, track: next.track))
        }
        return cards
    }

    /// Past 30 % of the width, or thrown far enough, a sideways swipe flips to the neighbouring card: left to the next
    /// song, right to the previous one (without a card there it only stretches and springs back). Past a quarter of the
    /// height (or a flick) an upward one closes. Otherwise the cover springs back.
    private func coverDragEnded(_ drag: CoverDrag, velocity: CGSize) {
        let player = model.player
        switch drag.axis {
        case .horizontal:
            let dx = drag.offset.width
            let width = drag.space.width
            // Where a throw would come to rest, like DragGesture's predictedEndTranslation.
            let predicted = dx + velocity.width * 0.25
            let thrown = abs(predicted) > width * 0.3 && predicted * dx > 0 && abs(velocity.width) > 250
            let next = dx < 0
            let cards = coverCards
            guard abs(dx) > width * 0.3 || thrown, cards.contains(where: { $0.role == (next ? 1 : -1) }) else { return springBack() }
            swipeCommits += 1
            // The card flies out the way it was swiped while the neighbour settles in the middle; then the player moves
            // to that song. The cards already stand where the skip puts them, so the skip itself doesn't animate them
            // again (the title row still crossfades, from the side the cards went).
            var flying = drag
            flying.fling = next ? -1 : 1
            // Over a Canvas the loop flies out instead of the cover; it stays hidden after, and the cover with it,
            // until the next song's loop is there (or it has none).
            let canvasSwiped = canvasShowing || awaitingCanvas
            withAnimation(.spring(response: 0.35, dampingFraction: 0.8)) {
                coverDrag = flying
            } completion: {
                let before = player.current?.id
                // Read now: the loops may have gone during the fling.
                let hide = canvasSwiped && canvases.contains(where: \.ready)
                var quiet = Transaction()
                quiet.disablesAnimations = true
                withTransaction(quiet) {
                    // A loop once swiped away never comes back (it is only on its way out); the set keeps just those
                    // still there.
                    if hide {
                        canvasGone = Set(canvases.map(\.id))
                        awaitingCanvas = true
                    } else {
                        canvasGone = canvasGone.filter { id in canvases.contains { $0.id == id } }
                        awaitingCanvas = false
                    }
                    skipForward = next
                    swipedSkip = true
                    coverDrag = CoverDrag()
                }
                if next { player.next() } else { player.backOneEntry() }
                // The same song again (it is in the queue twice): its loop stays, nothing to wait for.
                if hide, player.current?.id == before {
                    withTransaction(quiet) {
                        canvasGone.removeAll()
                        awaitingCanvas = false
                    }
                    return
                }
                awaitingEnd?.cancel()
                guard hide else { return }
                // Whatever happens to the next loop, the cover comes back after a moment.
                awaitingEnd = Task {
                    try? await Task.sleep(for: .seconds(1.5))
                    guard !Task.isCancelled, awaitingCanvas else { return }
                    withAnimation(.easeInOut(duration: 0.4)) { awaitingCanvas = false }
                }
            }
        case nil:
            springBack()
        }
    }

    private func springBack() {
        withAnimation(.spring(response: 0.4, dampingFraction: 0.78)) { coverDrag = CoverDrag() }
    }

    private var canvasShowing: Bool {
        canvases.contains { $0.ready && !canvasGone.contains($0.id) } && model.nowPlayingMode == .artwork
    }

    /// How far a sideways swipe has moved the Canvas: with the finger towards a song that is there, stretched against
    /// resistance where there is none, off screen once the swipe is committed. Reduce Motion only fades it.
    private var canvasSwipeOffset: CGFloat {
        guard !reduceMotion else { return 0 }
        let width = coverDrag.space.width
        if coverDrag.fling != 0 { return coverDrag.fling * width }
        guard coverDrag.axis == .horizontal else { return 0 }
        let raw = coverDrag.offset.width
        guard raw != 0 else { return 0 }
        if coverCards.contains(where: { $0.role == (raw < 0 ? 1 : -1) }) { return raw }
        let limit = width * 0.12
        return (raw < 0 ? -1 : 1) * limit * (1 - 1 / (abs(raw) / limit + 1))
    }

    /// A loop's first frame is on screen: it fades in over the one before, which then goes.
    private func canvasFrameReady(_ id: UUID) {
        guard let index = canvases.firstIndex(where: { $0.id == id }), !canvases[index].ready else { return }
        // A loop for a song already skipped past finished loading late: it never shows over another song.
        guard canvases[index].trackID == model.player.current?.id else {
            canvases.remove(at: index)
            return
        }
        withAnimation(.easeInOut(duration: 0.6)) {
            canvases[index].ready = true
            awaitingCanvas = false
        }
        let older = canvases[..<index].map(\.id)
        guard !older.isEmpty else { return }
        Task {
            try? await Task.sleep(for: .milliseconds(650))
            canvases.removeAll { older.contains($0.id) }
        }
    }

    /// A loop stopped moving for good: it goes, and the cover comes back unless another loop is there.
    private func canvasStuck(_ id: UUID) {
        guard let slot = canvases.first(where: { $0.id == id }) else { return }
        let current = slot.trackID == model.player.current?.id
        withAnimation(.easeInOut(duration: 0.5)) {
            canvases.removeAll { $0.id == id }
            // Only this song's own loop decides that the cover comes back.
            if current { awaitingCanvas = false }
        }
        if current, !canvases.contains(where: { $0.ready && $0.trackID == slot.trackID }) { canvasLookup = .none }
    }

    private func loadCanvas(_ track: Track) async {
        let clip = await model.canvas(for: track)
        guard !Task.isCancelled, model.player.current?.id == track.id else { return }
        canvasLookup = clip == nil ? .none : .loading
        if announceMissing {
            announceMissing = false
            if clip == nil, model.canvasEnabled {
                model.show(AppModel.Toast(text: String(localized: "No Canvas for this song", bundle: .app), symbol: "video.slash"))
            }
        }
        guard let clip else { return }
        canvases.append(CanvasSlot(clip: clip, trackID: track.id))
    }

    /// Close on the left, where the music plays from in the middle, the song's menu on the right. Beside the menu,
    /// in the artwork view, a small mark says whether this song has a Canvas. A swipe down closes too.
    private func topBar(_ track: Track) -> some View {
        HStack(spacing: 0) {
            Button { dismiss() } label: {
                Image(systemName: "chevron.down")
                    .font(.system(size: 19, weight: .semibold))
                    .frame(width: 44, height: 44)
                    .contentShape(.rect)
            }
            .buttonStyle(PressScale())
            .accessibilityLabel("Close Now Playing")
            // Same width as the Canvas mark on the right, so the middle stays centered.
            Color.clear.frame(width: 44, height: 1)
            VStack(spacing: 2) {
                let context = model.player.currentContext
                Text(context.map { $0.kind != .autoplay } == true ? "PLAYING FROM" : "NOW PLAYING")
                    .font(.caption2.weight(.bold))
                    .tracking(1.4)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
                    .foregroundStyle(.white.opacity(0.6))
                if let context {
                    context.sourceName
                        .font(.footnote.weight(.bold))
                        .lineLimit(1)
                }
            }
            .frame(maxWidth: .infinity)
            .accessibilityElement(children: .combine)
            Group {
                if model.nowPlayingMode == .artwork {
                    CanvasMark(state: !model.canvasEnabled ? .off : (canvasShowing ? .showing : canvasLookup), track: track,
                               choose: { canvasChooser = track }) {
                        announceMissing = true
                    }
                        .transition(.opacity)
                } else {
                    Color.clear
                }
            }
            .frame(width: 44, height: 44)
            Menu {
                TrackMenu(track: track, removesTrim: false)
                Divider()
                TransitionMenu(track: track, next: model.player.nextEntry?.track)
                AdjustMenu(track: track)
                if model.hasLyricsSource(track) {
                    Button("Choose Lyrics…", systemImage: "text.magnifyingglass") { lyricsChooser = track }
                }
                Button("Auto Mode", systemImage: "car") { model.openAutoMode() }
                SleepTimerMenu()
            } label: {
                Image(systemName: "ellipsis")
                    .font(.system(size: 19, weight: .bold))
                    .frame(width: 44, height: 44)
                    .contentShape(.rect)
            }
            .accessibilityLabel(String(localized: "More for \(track.displayTitle)", bundle: .app))
        }
        .padding(.top, 4)
        // The two outer buttons sit closer to the screen edges than the content.
        .padding(.horizontal, -10)
    }

}

// MARK: Backdrop

struct Backdrop: View {
    let palette: ArtworkPalette
    /// Lyrics put a lot of white text on the backdrop; a darker one keeps the inactive lines at 3:1 or better
    /// even under light artwork.
    var dimmed = false

    var body: some View {
        ZStack {
            // The cover's colors where they sit on the cover, blended: a still mesh, so a paused player draws nothing.
            MeshGradient(width: 3, height: 3, points: [
                [0, 0], [0.5, 0], [1, 0],
                [0, 0.5], [0.5, 0.5], [1, 0.5],
                [0, 1], [0.5, 1], [1, 1],
            ], colors: palette.colors)
            // A soft vignette keeps controls readable whatever the artwork.
            // Cover colors at the top fading into near black at the bottom, where the controls sit.
            LinearGradient(stops: [
                .init(color: .black.opacity(0.0), location: 0),
                .init(color: .black.opacity(0.25), location: 0.45),
                .init(color: .black.opacity(0.62), location: 1),
            ], startPoint: .top, endPoint: .bottom)
            Color.black.opacity(dimmed ? 0.22 : 0)
        }
        .animation(.easeInOut(duration: 0.4), value: dimmed)
        // The next song's colors flow in rather than jump.
        .animation(.easeInOut(duration: 0.9), value: palette)
        .ignoresSafeArea()
    }
}

// MARK: Canvas

/// A small mark at the top right of Now Playing: the Canvas is being looked for, is loading, showing, missing for
/// this song, or turned off. A tap turns Canvas on or off (the setting in Settings › Now Playing); a long press says
/// in words what the mark shows.
struct CanvasMark: View {
    enum State: Equatable { case looking, loading, showing, none, off }
    let state: State
    let track: Track
    /// Choose Canvas… for this song.
    var choose: () -> Void = {}
    /// Called after Canvas was turned on here, so Now Playing can say when this song has none.
    var turnedOn: () -> Void = {}
    @Environment(AppModel.self) private var model
    @SwiftUI.State private var toggles = 0

    /// Every Canvas control in one place: what this song shows, its choices, and Canvas on or off for all songs
    /// (the setting in Settings › Now Playing).
    var body: some View {
        Menu {
            Section(text) {
                if model.canvasEnabled, model.canvasYouTube != nil {
                    let choice = CanvasChoices.choice(for: YouTubeMusicProvider.canvasKey(track))
                    Button("Choose Canvas…", systemImage: "film") { choose() }
                    if choice != .off {
                        Button("No Canvas for This Song", systemImage: "video.slash") { model.setCanvasChoice(.off, for: track) }
                    }
                    if choice != nil {
                        Button("Automatic Canvas", systemImage: "wand.and.stars") { model.setCanvasChoice(nil, for: track) }
                    }
                }
            }
            Section {
                Button(model.canvasEnabled ? "Turn Off Canvas for All Songs" : "Turn On Canvas",
                       systemImage: model.canvasEnabled ? "video.slash" : "video") { toggle() }
            }
        } label: {
            Image(systemName: symbol)
                .font(.system(size: 15, weight: .semibold))
                .contentTransition(.symbolEffect(.replace))
                .foregroundStyle(.white.opacity(state == .showing ? 0.9 : 0.6))
                .symbolEffect(.pulse, isActive: state == .looking || state == .loading)
                .frame(width: 32, height: 32)
                .background(.black.opacity(state == .showing ? 0.25 : 0), in: .circle)
                .frame(width: 44, height: 44)
                .contentShape(.rect)
        }
        .animation(.easeInOut(duration: 0.3), value: state)
        .sensoryFeedback(.selection, trigger: toggles)
        .accessibilityLabel("Canvas")
        .accessibilityValue(text)
    }

    private func toggle() {
        model.canvasEnabled.toggle()
        toggles += 1
        let on = model.canvasEnabled
        model.show(AppModel.Toast(text: on ? String(localized: "Canvas On", bundle: .app) : String(localized: "Canvas Off", bundle: .app),
                                  symbol: on ? "video.fill" : "video.slash"))
        if on { turnedOn() }
    }

    private var symbol: String {
        switch state {
        case .looking, .loading: "video"
        case .showing: "video.fill"
        case .none, .off: "video.slash"
        }
    }

    private var text: String {
        switch state {
        case .looking: String(localized: "Looking for a Canvas…", bundle: .app)
        case .loading: String(localized: "Loading the Canvas…", bundle: .app)
        case .showing: String(localized: "Canvas from the music video", bundle: .app)
        case .none: String(localized: "No Canvas for this song", bundle: .app)
        case .off: String(localized: "Canvas is off in Settings", bundle: .app)
        }
    }
}

/// One loop in Now Playing, with the song it belongs to.
private struct CanvasSlot: Identifiable, Equatable {
    let id = UUID()
    let clip: CanvasClip
    let trackID: String
    var ready = false
}

/// The music-video loop full screen, darkened top and bottom so the grabber, title and controls stay readable.
private struct CanvasLayer: View {
    let clip: CanvasClip
    let isPlaying: Bool
    let isReady: Bool
    let onReady: () -> Void
    let onStuck: () -> Void

    var body: some View {
        ZStack {
            CanvasVideo(clip: clip, isPlaying: isPlaying, onReady: onReady, onStuck: onStuck)
            LinearGradient(stops: [
                .init(color: .black.opacity(0.55), location: 0),
                .init(color: .black.opacity(0.0), location: 0.22),
                .init(color: .black.opacity(0.0), location: 0.45),
                .init(color: .black.opacity(0.85), location: 0.78),
                .init(color: .black.opacity(0.92), location: 1),
            ], startPoint: .top, endPoint: .bottom)
        }
        .opacity(isReady ? 1 : 0)
        .ignoresSafeArea()
        .accessibilityHidden(true)
    }
}

// MARK: Artwork and title

/// One cover in the stack Now Playing swipes through: the current song (role 0), the previous (-1) or the next (+1).
struct CoverCard: Identifiable, Equatable {
    /// The queue entry.
    let id: UUID
    let role: Int
    let track: Track
}

/// The cover as a small stack of cards. Swiping sideways moves the current card with the finger (turning up to 8° at the
/// screen's width and shrinking a little) while the neighbour in that direction slides in beside it; with Reduce Motion
/// the two crossfade in place instead. A skip from the buttons or the lock screen slides the cards the same way; a jump
/// further away brings the new cover in from the side.
private struct BigArtwork: View {
    let track: Track
    let cards: [CoverCard]
    let isPlaying: Bool
    let namespace: Namespace.ID
    var forward = true
    /// A swipe in progress, or the card flying out after one.
    var drag = CoverDrag()
    var reduceMotion = false

    /// Room between two cards.
    private static let gap: CGFloat = 32

    var body: some View {
        GeometryReader { geo in
            let side = min(geo.size.width, geo.size.height)
            let travel = side + Self.gap
            let dx = offset(travel: travel)
            ZStack {
                ForEach(cards) { card in
                    let x = CGFloat(card.role) * travel + dx
                    let away = min(1, abs(x) / travel)
                    ArtworkView(artwork: card.track.artwork, points: side)
                        .frame(width: side, height: side)
                        .clipShape(.rect(cornerRadius: 8))
                        .scaleEffect(reduceMotion ? 1 : 1 - 0.06 * away)
                        .rotationEffect(.degrees(reduceMotion || card.role != 0 ? 0 : 8 * Double(max(-1, min(1, dx / max(1, drag.space.width))))))
                        .offset(x: reduceMotion ? 0 : x)
                        .opacity(opacity(card, dx: dx, travel: travel))
                        .zIndex(card.role == 0 ? 1 : 0)
                        .transition(reduceMotion ? .opacity : .asymmetric(
                            insertion: .move(edge: forward ? .trailing : .leading).combined(with: .scale(scale: 0.92)),
                            removal: .move(edge: forward ? .leading : .trailing).combined(with: .opacity)))
                }
            }
            .animation(.spring(response: 0.55, dampingFraction: 0.86), value: cards.first?.id)
                .frame(width: side, height: side)
                .matchedGeometryEffect(id: "art", in: namespace)
                .shadow(color: .black.opacity(0.45), radius: isPlaying ? 28 : 12, y: isPlaying ? 18 : 8)
                .scaleEffect(isPlaying ? 1 : 0.9)
                .animation(.spring(response: 0.45, dampingFraction: 0.72), value: isPlaying)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .accessibilityElement()
                .accessibilityLabel("Artwork for \(track.displayTitle)")
        }
        .padding(.vertical, 24)
    }

    /// How far the cards are moved: with the finger, stretched against resistance where there is no card to come
    /// (`travel` at most), or all the way once a swipe is committed.
    private func offset(travel: CGFloat) -> CGFloat {
        if drag.fling != 0 { return drag.fling * travel }
        guard drag.axis == .horizontal else { return 0 }
        let raw = drag.offset.width
        guard raw != 0 else { return 0 }
        if cards.contains(where: { $0.role == (raw < 0 ? 1 : -1) }) { return max(-travel, min(travel, raw)) }
        let limit = travel * 0.18
        return (raw < 0 ? -1 : 1) * limit * (1 - 1 / (abs(raw) / limit + 1))
    }

    /// The current card is always shown; a neighbour only while the cards move towards it. Reduce Motion fades the two.
    private func opacity(_ card: CoverCard, dx: CGFloat, travel: CGFloat) -> Double {
        let progress = Double(min(1, abs(dx) / travel))
        let incoming = card.role != 0 && Double(card.role) * Double(dx) < 0
        if reduceMotion { return card.role == 0 ? 1 - progress : incoming ? progress : 0 }
        return card.role == 0 || (incoming && abs(dx) > 0.5) ? 1 : 0
    }
}

/// Where the cover is while a finger moves it, and which way the swipe was read.
struct CoverDrag: Equatable {
    enum Axis { case horizontal }
    var axis: Axis?
    var offset: CGSize = .zero
    /// The screen's size, for the thresholds.
    var space: CGSize = CGSize(width: 390, height: 844)
    /// After a committed sideways swipe: -1 while the card flies out to the left (next song), 1 to the right (previous).
    var fling: CGFloat = 0

    /// 0 at rest, 1 at the commit threshold's distance and beyond.
    var progress: CGFloat {
        switch axis {
        case .horizontal: min(1, abs(offset.width) / max(1, space.width * 0.3))
        case nil: 0
        }
    }
}

/// A pan on the cover that only takes clearly sideways drags (|dx| > 1.5 |dy|), read once the finger moved about
/// 12 pt. Everything else fails at once and stays the page's (scrolling to the lyrics card) and
/// the full-screen cover's (dragging down closes). A thumb's arc can begin sideways and then go down: that closes too.
private struct CoverSwipe: UIGestureRecognizerRepresentable {
    let closing: SwipeDownToClose
    let changed: (CoverDrag) -> Void
    let ended: (CoverDrag, CGSize) -> Void

    func makeCoordinator(converter: CoordinateSpaceConverter) -> Coordinator { Coordinator() }

    func makeUIGestureRecognizer(context: Context) -> UIPanGestureRecognizer {
        let pan = UIPanGestureRecognizer()
        pan.delegate = context.coordinator
        pan.maximumNumberOfTouches = 1
        return pan
    }

    func handleUIGestureRecognizerAction(_ pan: UIPanGestureRecognizer, context: Context) {
        let t = pan.translation(in: nil)
        let v = pan.velocity(in: nil)
        let space = pan.view?.window?.bounds.size ?? CGSize(width: 390, height: 844)
        let drag = CoverDrag(axis: context.coordinator.axis, offset: CGSize(width: t.x, height: t.y), space: space)
        switch pan.state {
        case .began, .changed:
            closing.isTaken = true
            changed(drag)
        case .ended where closing.isPageNearTop && PlayerSwipe.closes(dx: t.x, dy: t.y, speed: v.y):
            ended(CoverDrag(axis: nil, space: space), .zero)
            closing.finish(from: pan.view)
        case .ended:
            ended(drag, CGSize(width: v.x, height: v.y))
        case .cancelled, .failed:
            ended(CoverDrag(axis: nil, space: space), .zero)
        default:
            break
        }
    }

    final class Coordinator: NSObject, UIGestureRecognizerDelegate {
        var axis: CoverDrag.Axis?

        func gestureRecognizerShouldBegin(_ recognizer: UIGestureRecognizer) -> Bool {
            guard let pan = recognizer as? UIPanGestureRecognizer else { return false }
            var t = pan.translation(in: nil)
            if abs(t.x) + abs(t.y) < 1 { t = pan.velocity(in: nil) }
            // Only sideways (a skip): up stays the page's (scrolling to the lyrics), down the sheet's (closing).
            axis = abs(t.x) > abs(t.y) * 1.5 ? .horizontal : nil
            return axis != nil
        }

        /// The page's scrolling and the cover's drag-down wait the moment it takes to read the direction.
        func gestureRecognizer(_ recognizer: UIGestureRecognizer, shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool {
            other is UIPanGestureRecognizer && other !== recognizer
        }
    }
}

private struct CompactHeader: View {
    let track: Track
    let namespace: Namespace.ID
    @Environment(AppModel.self) private var model

    static let artworkPoints: CGFloat = 60

    /// Decodes the header's artwork into the memory cache, so it is drawn on the first frame of the move from the
    /// big artwork instead of a placeholder.
    static func prepare(_ track: Track, scale: CGFloat) async {
        let pixels = Int(artworkPoints * scale)
        guard let url = track.artwork?.shownURL(minPixels: pixels) else { return }
        _ = await ArtworkPipeline.shared.load(url, pixels: pixels, of: track.artwork)
    }

    var body: some View {
        HStack(spacing: 12) {
            Button { withAnimation(.smooth(duration: 0.4)) { model.nowPlayingMode = .artwork } } label: {
                ArtworkView(artwork: track.artwork, points: Self.artworkPoints)
                    .frame(width: 60, height: 60)
                    .clipShape(.rect(cornerRadius: 6))
                    .matchedGeometryEffect(id: "art", in: namespace)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Show Artwork")
            TitleRow(track: track, large: false)
        }
        .padding(.vertical, 12)
    }
}

private struct TitleRow: View {
    let track: Track
    let large: Bool
    @Environment(AppModel.self) private var model

    var body: some View {
        HStack(alignment: .center, spacing: 4) {
            VStack(alignment: .leading, spacing: 2) {
                MarqueeText(text: track.displayTitle, font: large ? .title2.weight(.heavy) : .headline, moves: model.player.isPlaying)
                if model.player.isWaitingForConnection {
                    WaitingForConnection()
                        .font(large ? .body.weight(.medium) : .subheadline)
                        .foregroundStyle(.white.opacity(0.65))
                } else {
                    // The service it plays from leads the artist line, in the same quiet white.
                    HStack(alignment: .firstTextBaseline, spacing: large ? 7 : 5) {
                        PlayingServiceMark(track: track, showsName: large)
                            .font(large ? .footnote.weight(.semibold) : .caption.weight(.semibold))
                            .foregroundStyle(.white.opacity(0.5))
                        if let entry = model.player.currentEntry, entry.isDiscovery, entry.track.id == track.id {
                            DiscoveryBadge().foregroundStyle(.white.opacity(0.85))
                        }
                        Button { model.goToArtist(track) } label: {
                            Text(track.artistLine)
                                .font(large ? .body.weight(.medium) : .subheadline)
                                .foregroundStyle(.white.opacity(0.65))
                                .lineLimit(1)
                        }
                        .buttonStyle(.plain)
                        // A stand-in from YouTube Music: which recording plays, and a tap chooses another.
                        if large, StandInMatch.hasVersions(track) {
                            StandInVersionMark(track: track)
                        }
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            if model.canLike(track) {
                let liked = model.isLiked(track)
                Button { model.toggleLike(track) } label: {
                    // A plain heart, as light as the title beside it; liked, it fills with the Songless green and pops.
                    Image(systemName: liked ? "heart.fill" : "heart")
                        .font(.system(size: 23, weight: .medium))
                        .contentTransition(.symbolEffect(.replace))
                        .symbolEffect(.bounce, value: liked)
                        .foregroundStyle(liked ? AnyShapeStyle(Color.songless) : AnyShapeStyle(.white.opacity(0.85)))
                        .shadow(color: liked ? Color.songless.opacity(0.55) : .clear, radius: 8)
                        .frame(width: 44, height: 44)
                        .contentShape(.rect)
                }
                .buttonStyle(PressScale())
                .sensoryFeedback(.selection, trigger: liked)
                .accessibilityLabel(liked ? "Unlike" : "Like")
            }
        }
    }
}

/// One line that scrolls when it doesn't fit, like Apple Music's Now Playing title: it rests for a moment, glides
/// to show the rest, then starts over. With Reduce Motion it wraps to two lines instead.
struct MarqueeText: View {
    let text: String
    let font: Font
    /// False rests the title at its start: paused, nothing glides (audit 2026-12-20, TECH-01).
    var moves = true

    var body: some View {
        // A new title starts from scratch: no width measured for the last one, no glide still running. (A short
        // title right after a long one used to inherit the long one's width and drift across the row.)
        MarqueeCore(text: text, font: font, moves: moves).id(text)
    }
}

private struct MarqueeCore: View {
    let text: String
    let font: Font
    let moves: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var textWidth: CGFloat = 0
    @State private var boxWidth: CGFloat = 0
    @State private var offset: CGFloat = 0

    private let gap: CGFloat = 40
    private let speed: CGFloat = 40 // points per second

    var body: some View {
        // Only a title that really doesn't fit moves; one a few points too long just ends in the fade.
        let overflows = textWidth > boxWidth + 6 && boxWidth > 0
        if reduceMotion {
            Text(text).font(font).lineLimit(2).frame(maxWidth: .infinity, alignment: .leading)
        } else {
            // A hidden one-line copy sets the height and the box width.
            Text(text).font(font).lineLimit(1).hidden()
                .frame(maxWidth: .infinity, alignment: .leading)
                .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { boxWidth = $0 }
                .overlay(alignment: .leading) {
                    HStack(spacing: gap) {
                        label.onGeometryChange(for: CGFloat.self) { $0.size.width } action: { textWidth = $0 }
                        if overflows { label }
                    }
                    .offset(x: offset)
                    .frame(width: boxWidth, alignment: .leading)
                    .clipped()
                    .mask {
                        HStack(spacing: 0) {
                            LinearGradient(colors: [.clear, .black], startPoint: .leading, endPoint: .trailing)
                                .frame(width: overflows && offset < 0 ? 12 : 0)
                            Rectangle()
                            LinearGradient(colors: [.black, .clear], startPoint: .leading, endPoint: .trailing)
                                .frame(width: overflows ? 16 : 0)
                        }
                    }
                }
                .task(id: "\(text)|\(overflows && moves)|\(Int(textWidth))") { await scroll(overflows && moves) }
                .accessibilityElement()
                .accessibilityLabel(text)
        }
    }

    private var label: some View {
        Text(text).font(font).lineLimit(1).fixedSize()
    }

    private func scroll(_ overflows: Bool) async {
        // Back to the start at once, even if a glide was under way.
        withTransaction(Transaction(animation: nil)) { offset = 0 }
        guard overflows else { return }
        let distance = textWidth + gap
        while !Task.isCancelled {
            try? await Task.sleep(for: .seconds(2.5))
            guard !Task.isCancelled else { return }
            withAnimation(.linear(duration: distance / speed)) { offset = -distance }
            try? await Task.sleep(for: .seconds(distance / speed))
            guard !Task.isCancelled else { return }
            offset = 0
        }
    }
}

// MARK: Controls

private struct Controls: View {
    var accent: Color = .white
    @Environment(AppModel.self) private var model

    var body: some View {
        VStack(spacing: 14) {
            TracklistRow()
            Scrubber(accent: accent).songAdjustments(gap: 14).tracklistMarks().flowLine(gap: 14)
            Transport(accent: accent)
            BottomBar()
        }
        .padding(.bottom, 6)
    }
}

struct Scrubber: View {
    /// The played part and the knob.
    var accent: Color = .white
    @Environment(AppModel.self) private var model
    @Environment(\.swipeDownToClose) private var closing
    /// A finger dragging the bar.
    @State private var drag: ScrubDrag?

    var body: some View {
        let player = model.player
        let duration = player.duration ?? player.current?.duration ?? 0
        let played = duration > 0 ? min(1, max(0, player.currentTime / duration)) : 0
        let fraction = drag?.fraction ?? played
        let elapsed = fraction * duration
        VStack(spacing: 6) {
            GeometryReader { geo in
                let dragging = drag != nil
                let line: CGFloat = dragging ? 6 : 4
                // Where Flow goes into the next song, or came in from the last one: a piece of the bar of its own.
                let flow = model.playback.settings.flowMarker
                    ? FlowPiece(FlowMarker.shared.mark, on: player.current?.id, duration: duration, width: geo.size.width) : nil
                ZStack(alignment: .leading) {
                    FlowBar(piece: flow, song: player.current?.id, width: geo.size.width, played: geo.size.width * fraction, accent: accent)
                    // The knob, a little larger while dragging.
                    Circle().fill(accent)
                        .frame(width: dragging ? 16 : 12, height: dragging ? 16 : 12)
                        .shadow(color: .black.opacity(0.25), radius: 2, y: 1)
                        .offset(x: max(0, geo.size.width * fraction - (dragging ? 8 : 6)))
                }
                .frame(height: line)
                .scrubbing($drag, from: played, width: geo.size.width, enabled: duration > 0, closing: closing) { player.seek(to: $0 * duration) }
            }
            .scrubBarHeight()
            HStack {
                Text(Self.format(elapsed))
                Spacer()
                Text(Self.format(duration))
            }
            .font(.caption.weight(.medium).monospacedDigit())
            .foregroundStyle(.white.opacity(0.6))
            .scaleEffect(drag == nil ? 1 : 1.04)
            .allowsHitTesting(false)
        }
        .animation(.spring(response: 0.3, dampingFraction: 0.8), value: drag == nil)
        // The next song's color flows in with the backdrop's.
        .animation(.easeInOut(duration: 0.9), value: accent)
        .sensoryFeedback(.selection, trigger: drag == nil)
        .accessibilityElement()
        .accessibilityLabel("Position")
        .accessibilityValue("\(Self.format(elapsed)) of \(Self.format(duration))")
        .accessibilityAdjustableAction { direction in
            let step: TimeInterval = direction == .increment ? 10 : -10
            player.seek(to: min(duration, max(0, player.currentTime + step)))
        }
    }

    static func format(_ seconds: TimeInterval) -> String {
        guard seconds.isFinite, seconds >= 0 else { return "0:00" }
        let s = Int(seconds.rounded(.down))
        return s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, (s % 3600) / 60, s % 60) : String(format: "%d:%02d", s / 60, s % 60)
    }
}

private struct Transport: View {
    /// The song color of the progress bar (white when that setting is off), for the loading ring.
    var accent: Color = .white
    @Environment(AppModel.self) private var model
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let player = model.player
        HStack {
            // Shuffle and repeat flank the transport, so repeating one song is a tap or two away.
            ModeToggle(symbol: "shuffle", isOn: player.shuffle, sparkles: player.shuffleMode == .discover,
                       label: player.discoverRests ? "Shuffle & Discover: rests while the playlist repeats"
                           : player.shuffleMode == .discover ? "Shuffle & Discover" : "Shuffle") {
                player.shuffleMode = player.shuffleMode.next
                if player.shuffleMode == .discover { sayDiscover() }
            }
            Spacer(minLength: 0)
            Button { player.previous() } label: {
                Image(systemName: "backward.fill").font(.system(size: 32)).skipButtonArea()
            }
            .accessibilityLabel("Previous")
            Spacer(minLength: 0)
            Button { player.togglePlayPause() } label: {
                Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                    .font(.system(size: 28, weight: .bold))
                    .contentTransition(.symbolEffect(.replace))
                    .foregroundStyle(.black)
                    .frame(width: 68, height: 68)
                    .background(.white, in: .circle)
                    .shadow(color: .black.opacity(0.25), radius: 10, y: 4)
            }
            .accessibilityLabel(player.isPlaying ? "Pause" : "Play")
            .accessibilityValue(isLoading ? String(localized: "Loading", bundle: .app) : "")
            // Loading: a thin arc turns just outside the disc; the symbol stays as it is.
            .background {
                LoadingRing(color: model.songColoredProgress ? accent : .white.opacity(0.85), active: isLoading)
                    .frame(width: 76, height: 76)
                    .opacity(isLoading ? 1 : 0)
                    .animation(.easeInOut(duration: 0.25), value: isLoading)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
            Spacer(minLength: 0)
            Button { player.next() } label: {
                Image(systemName: "forward.fill").font(.system(size: 32)).skipButtonArea()
            }
            .accessibilityLabel("Next")
            Spacer(minLength: 0)
            ModeToggle(symbol: player.repeatMode == .one ? "repeat.1" : "repeat", isOn: player.repeatMode != .off,
                       label: repeatLabel(player.repeatMode)) {
                // A playlist that repeats leaves Autoplay's songs behind: they go like the ones swiped away.
                withAnimation(reduceMotion ? nil : .snappy(duration: 0.25)) { player.repeatMode = player.repeatMode.next }
                if player.discoverRests { sayDiscover() }
            }
        }
        .buttonStyle(PressScale())
        .sensoryFeedback(.impact(weight: .medium), trigger: player.isPlaying)
        .padding(.vertical, 4)
    }

    private var isLoading: Bool { model.player.state == .loading || model.player.state == .buffering }

    private func sayDiscover() {
        let text = model.player.discoverRests ? String(localized: "Shuffle & Discover: rests while the playlist repeats", bundle: .app)
            : String(localized: "Shuffle & Discover: a new song that fits after every one or two.", bundle: .app)
        model.show(AppModel.Toast(text: text, symbol: "sparkles"))
    }

    private func repeatLabel(_ mode: RepeatMode) -> LocalizedStringKey {
        switch mode {
        case .off: "Repeat Off"
        case .all: "Repeat All"
        case .one: "Repeat One"
        }
    }
}

/// A small on/off control beside the transport (shuffle, repeat): dim when off, a light disc behind it when on.
struct ModeToggle: View {
    let symbol: String
    let isOn: Bool
    /// Shuffle & Discover: a sparkle beside the symbol.
    var sparkles = false
    let label: LocalizedStringKey
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 20, weight: .semibold))
                .contentTransition(.symbolEffect(.replace))
                .frame(width: 40, height: 40)
                .foregroundStyle(.white.opacity(isOn ? 1 : 0.55))
                // On: a small dot under the symbol.
                .overlay(alignment: .bottom) {
                    Circle().fill(.white).frame(width: 4, height: 4).offset(y: 2).opacity(isOn ? 1 : 0)
                }
                .overlay(alignment: .topTrailing) {
                    Image(systemName: "sparkle").font(.system(size: 11, weight: .bold)).foregroundStyle(.white)
                        .scaleEffect(sparkles ? 1 : 0.2).opacity(sparkles ? 1 : 0)
                        .offset(x: 1, y: 2)
                        .animation(.spring(response: 0.32, dampingFraction: 0.55), value: sparkles)
                }
                .frame(width: 44, height: 44)
        }
        .sensoryFeedback(.selection, trigger: symbol + "\(isOn)\(sparkles)")
        .accessibilityLabel(label)
        .accessibilityValue(isOn ? "On" : "Off")
    }
}

/// Shrinks a control while pressed, like the system transport buttons.
struct PressScale: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .scaleEffect(configuration.isPressed ? 0.86 : 1)
            .opacity(configuration.isPressed ? 0.7 : 1)
            .animation(.spring(response: 0.25, dampingFraction: 0.7), value: configuration.isPressed)
            .contentShape(.rect)
    }
}

extension View {
    /// Previous and Next in the player: the symbol in a touch area of its own, at least 44 pt each way.
    func skipButtonArea() -> some View { frame(minWidth: 48, minHeight: 52).contentShape(.rect) }
}

private struct BottomBar: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        HStack(spacing: 6) {
            RoutePicker()
                .frame(width: 44, height: 44)
                .accessibilityLabel("AirPlay")
            HubDevicesButton()
            Spacer()
            lyricsButton
            modeButton(.queue, symbol: "list.bullet", activeSymbol: "list.bullet", label: "Playing Next")
        }
    }

    /// Crossed out when the song has no lyrics (looked up once per song, shared with the lyrics card and pane):
    /// a tap then says so instead of opening an empty page. While the lookup runs it looks and works as usual.
    @ViewBuilder private var lyricsButton: some View {
        let track = model.player.current
        let none = track.map(model.hasNoLyrics) ?? false
        if none && model.nowPlayingMode != .lyrics {
            Button {
                model.show(AppModel.Toast(text: String(localized: "No lyrics for this song", bundle: .app), symbol: "quote.bubble"))
            } label: {
                Image(systemName: "quote.bubble")
                    .font(.title3)
                    .overlay {
                        // SF Symbols has no slashed quote bubble: a thin line across it, as in video.slash.
                        Capsule()
                            .frame(width: 2, height: 30)
                            .rotationEffect(.degrees(-45))
                    }
                    .frame(width: 44, height: 44)
            }
            .buttonStyle(.plain)
            .foregroundStyle(.white.opacity(0.35))
            .accessibilityLabel("Lyrics")
            .accessibilityValue("Not available")
        } else {
            modeButton(.lyrics, symbol: "quote.bubble", activeSymbol: "quote.bubble.fill", label: "Lyrics")
                .disabled(!(track.map { model.hasLyricsSource($0) } ?? false))
        }
    }

    private func modeButton(_ mode: NowPlayingMode, symbol: String, activeSymbol: String, label: LocalizedStringKey) -> some View {
        let active = model.nowPlayingMode == mode
        return Button {
            withAnimation(.smooth(duration: 0.4)) { model.nowPlayingMode = active ? .artwork : mode }
        } label: {
            Image(systemName: active ? activeSymbol : symbol)
                .font(.title3)
                .frame(width: 44, height: 44)
                .background(active ? AnyShapeStyle(.white.opacity(0.18)) : AnyShapeStyle(.clear), in: .circle)
        }
        .buttonStyle(.plain)
        .foregroundStyle(.white.opacity(active ? 1 : 0.7))
        .accessibilityLabel(label)
        .accessibilityAddTraits(active ? .isSelected : [])
        .sensoryFeedback(.selection, trigger: active)
    }
}

/// A thin arc around the play button while a song loads, turned by Core Animation (nothing re-renders in SwiftUI per
/// frame). With Reduce Motion the whole ring pulses gently instead of turning.
struct LoadingRing: UIViewRepresentable {
    let color: Color
    let active: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    func makeUIView(context: Context) -> RingView { RingView() }

    func updateUIView(_ view: RingView, context: Context) {
        view.update(color: UIColor(color), active: active, reduceMotion: reduceMotion)
    }

    final class RingView: UIView {
        private let arc = CAShapeLayer()
        private var active = false
        private var reduceMotion = false

        override init(frame: CGRect) {
            super.init(frame: frame)
            isUserInteractionEnabled = false
            backgroundColor = .clear
            arc.fillColor = UIColor.clear.cgColor
            arc.lineWidth = 2.75
            arc.lineCap = .round
            layer.addSublayer(arc)
        }

        required init?(coder: NSCoder) { fatalError() }

        override func layoutSubviews() {
            super.layoutSubviews()
            arc.frame = bounds
            let inset = arc.lineWidth / 2
            let rect = bounds.insetBy(dx: inset, dy: inset)
            arc.path = UIBezierPath(ovalIn: rect).cgPath
            // A bit over a quarter of the circle.
            arc.strokeStart = 0
            arc.strokeEnd = reduceMotion ? 1 : 0.28
        }

        override func didMoveToWindow() {
            super.didMoveToWindow()
            // Animations are dropped when the view leaves the window (and the app the foreground): start again.
            restart()
        }

        func update(color: UIColor, active: Bool, reduceMotion: Bool) {
            arc.strokeColor = color.cgColor
            let changed = active != self.active || reduceMotion != self.reduceMotion
            self.active = active
            self.reduceMotion = reduceMotion
            if changed {
                setNeedsLayout()
                restart()
            }
        }

        private func restart() {
            arc.removeAllAnimations()
            guard active, window != nil else { return }
            if reduceMotion {
                let pulse = CABasicAnimation(keyPath: "opacity")
                pulse.fromValue = 1
                pulse.toValue = 0.35
                pulse.duration = 0.9
                pulse.autoreverses = true
                pulse.repeatCount = .infinity
                pulse.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut)
                arc.add(pulse, forKey: "pulse")
            } else {
                let spin = CABasicAnimation(keyPath: "transform.rotation.z")
                spin.fromValue = 0
                spin.toValue = 2 * Double.pi
                spin.duration = 0.9
                spin.repeatCount = .infinity
                spin.timingFunction = CAMediaTimingFunction(name: .linear)
                arc.add(spin, forKey: "spin")
            }
        }
    }
}

// MARK: System views

/// AirPlay and Bluetooth output picker.
struct RoutePicker: UIViewRepresentable {
    func makeUIView(context: Context) -> AVRoutePickerView {
        let view = AVRoutePickerView()
        view.tintColor = UIColor.white.withAlphaComponent(0.7)
        view.activeTintColor = .white
        view.prioritizesVideoDevices = false
        return view
    }

    func updateUIView(_ uiView: AVRoutePickerView, context: Context) {}
}

/// Now Playing with the phone turned sideways: the song on the left (cover, title, progress, controls), its lyrics on
/// the right (Playing Next when it has none), over the song's colors.
private struct LandscapePlayer: View {
    let track: Track
    var accent: Color
    var progress: Color
    @Environment(AppModel.self) private var model

    var body: some View {
        GeometryReader { geo in
            // At least 20 pt to the left and right edge. Phones with a notch or the Dynamic Island have that room (and
            // more) from the system; one with a Home button has none.
            let leading = max(0, 20 - geo.safeAreaInsets.leading)
            let trailing = max(0, 20 - geo.safeAreaInsets.trailing)
            let width = geo.size.width - leading - trailing
            // Wide enough for the five transport buttons.
            let column = min(380, max(268, width * 0.4))
            let side = max(72, min(column, geo.size.height - 200))
            HStack(alignment: .center, spacing: 32) {
                VStack(alignment: .leading, spacing: 8) {
                    ArtworkView(artwork: track.artwork, points: side)
                        .frame(width: side, height: side)
                        .clipShape(.rect(cornerRadius: 10))
                        .shadow(color: .black.opacity(0.35), radius: 16, y: 8)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .overlay(alignment: .topTrailing) {
                            Button { model.isNowPlayingPresented = false } label: {
                                Image(systemName: "chevron.down")
                                    .font(.system(size: 15, weight: .bold))
                                    .frame(width: 36, height: 36)
                                    .background(.ultraThinMaterial, in: .circle)
                                    .frame(width: 44, height: 44)
                                    .contentShape(.rect)
                            }
                            .buttonStyle(PressScale())
                            .accessibilityLabel("Close")
                            .offset(x: 4, y: -4)
                        }
                    TitleRow(track: track, large: false)
                    Scrubber(accent: progress).songAdjustments(gap: 8).tracklistMarks().flowLine(gap: 8)
                    Transport(accent: progress)
                }
                .frame(width: column)
                .closesOnSwipeDown()
                Group {
                    if hasNoLyrics {
                        QueuePane().transition(.opacity)
                    } else {
                        LyricsPane(track: track, accent: accent).id(track.id).transition(.opacity)
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .animation(.easeInOut(duration: 0.3), value: hasNoLyrics)
            }
            .padding(.leading, leading)
            .padding(.trailing, trailing)
            .frame(width: geo.size.width, height: geo.size.height)
        }
        .padding(.vertical, 8)
    }

    /// The song was looked up and has no lyrics, or its service never has any (and none were saved with a download).
    private var hasNoLyrics: Bool {
        model.hasNoLyrics(track) || (!model.hasLyricsSource(track) && model.downloads.song(track)?.lyrics == nil)
    }
}

/// Which ways the phone may turn: portrait, and sideways while Now Playing plays a song here.
@MainActor
enum PlayerOrientation {
    static private(set) var allowed: UIInterfaceOrientationMask = .portrait

    static func allowLandscape(_ on: Bool) {
        let mask: UIInterfaceOrientationMask = on ? .allButUpsideDown : .portrait
        guard mask != allowed else { return }
        allowed = mask
        for scene in UIApplication.shared.connectedScenes.compactMap({ $0 as? UIWindowScene }) {
            for window in scene.windows { window.rootViewController?.setNeedsUpdateOfSupportedInterfaceOrientations() }
            // Leaving it sideways: back upright at once.
            if !on { scene.requestGeometryUpdate(.iOS(interfaceOrientations: .portrait)) { _ in } }
        }
    }
}
