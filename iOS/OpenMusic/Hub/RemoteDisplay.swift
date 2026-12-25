import OpenMusicCore
import SonglessHubKit
import SwiftUI
import YouTubeMusicKit

/// The iPhone as a display for another device (from its player here): the song's lyrics and its Canvas fill the screen,
/// upright or sideways, and follow the other device's clock, seeks, pauses and song changes. The screen stays on, the
/// controls fade until it is touched. Lyrics and Canvas are looked up only while this is open, through the same caches
/// and rules as this iPhone's own player (`AppModel.lyrics`, `AppModel.canvas`: no request while YouTube asks for a
/// break).
struct RemoteDisplay: View {
    let remote: HubSession.Remote
    /// The song's color, for Glow and karaoke.
    let accent: Color
    let close: () -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
    @Environment(\.accessibilitySwitchControlEnabled) private var switchControl
    @AppStorage("remoteDisplay.lyrics") private var wantsLyrics = true
    @AppStorage("remoteDisplay.canvas") private var wantsCanvas = true
    /// This song's loop; the last song's stays until this one's first frame is there, so the two crossfade.
    @State private var loops: [Loop] = []
    @State private var controlsVisible = true
    /// Counts touches: each one shows the controls again for a while.
    @State private var touches = 0
    @State private var scrubbing = false

    private struct Loop: Identifiable {
        let id = UUID()
        let clip: CanvasClip
        let trackID: String
        var ready = false
    }

    private var song: Track? { Track(hub: remote.track) }
    private var canLyrics: Bool { song.map(model.hasLyricsSource) ?? false }
    private var showsLyrics: Bool { wantsLyrics && canLyrics && !(song.map(model.hasNoLyrics) ?? true) }
    private var loopShows: Bool { loops.contains(where: \.ready) }
    /// With VoiceOver or Switch Control the controls stay: there is no touch that would bring them back.
    private var showsControls: Bool { controlsVisible || voiceOver || switchControl }

    var body: some View {
        GeometryReader { geo in
            let wide = geo.size.width > geo.size.height
            let layout = RemoteDisplayRules.layout(wide: wide, lyrics: showsLyrics, canvas: loopShows)
            let column = geo.size.width * 0.42
            ZStack {
                canvas(beside: layout == .beside, column: column)
                content(layout, size: geo.size, column: column)
                VStack(spacing: 0) {
                    topBar
                    Spacer(minLength: 0)
                    if wide, showsControls {
                        wideControls.transition(.opacity)
                    }
                }
            }
            .frame(width: geo.size.width, height: geo.size.height)
            .animation(.easeInOut(duration: 0.4), value: layout)
        }
        .padding(.horizontal, 20)
        .padding(.bottom, 8)
        .contentShape(.rect)
        // Beside the buttons and the lines, not instead of them. While the controls are hidden there is nothing else a tap
        // could do (`LyricsPane.showsButtons`).
        .simultaneousGesture(TapGesture().onEnded { touched() })
        .statusBarHidden(!showsControls)
        .persistentSystemOverlays(showsControls ? .automatic : .hidden)
        .interactiveDismissDisabled()
        .accessibilityAction(.escape) { close() }
        // Sideways too while this is open. Closing it goes back to what the player under it allows.
        .onAppear { PlayerOrientation.allowLandscape(true) }
        .onDisappear {
            PlayerOrientation.allowLandscape(model.isNowPlayingPresented && model.hub?.remote == nil)
            ScreenKeeper.shared.showsDisplay = false
        }
        .task(id: "\(touches)|\(scrubbing)") { await fadeControls() }
        .task(id: "\(remote.state.isPlaying ? -1 : touches)|\(scenePhase == .active)") { await keepScreenOn() }
        .task(id: "\(song?.id ?? "")|\(wantsCanvas && model.canvasEnabled)|\(model.canvasRevision)") { await loadCanvas() }
        .task(id: song?.id) { await lookAhead() }
    }

    private func touched() {
        touches += 1
        if !controlsVisible { withAnimation(.easeInOut(duration: 0.25)) { controlsVisible = true } }
    }

    private func fadeControls() async {
        guard !scrubbing else { return }
        try? await Task.sleep(for: .seconds(RemoteDisplayRules.controlsSeconds))
        guard !Task.isCancelled else { return }
        withAnimation(.easeInOut(duration: 0.6)) { controlsVisible = false }
    }

    /// On while the other device plays; a while after it paused, Auto-Lock may take over again. A touch starts over.
    private func keepScreenOn() async {
        guard scenePhase == .active else { return ScreenKeeper.shared.showsDisplay = false }
        ScreenKeeper.shared.showsDisplay = true
        let paused = Date()
        while !Task.isCancelled {
            try? await Task.sleep(for: .seconds(5))
            guard !Task.isCancelled else { return }
            let over = !remote.state.isPlaying && Date().timeIntervalSince(paused) >= RemoteDisplayRules.pausedScreenSeconds
            // Said again now and then: a video player or the system may have handed the screen back to Auto-Lock.
            ScreenKeeper.shared.showsDisplay = !over
            if over { return }
        }
    }

    // MARK: Canvas

    private func canvas(beside: Bool, column: CGFloat) -> some View {
        ZStack {
            ForEach(loops) { loop in
                CanvasVideo(clip: loop.clip, isPlaying: remote.state.isPlaying && scenePhase == .active,
                            onReady: { ready(loop.id) }, onStuck: { stuck(loop.id) })
                    .opacity(loop.ready ? 1 : 0)
                    .transition(.opacity)
            }
            // Darker under lyrics, so their lines stay readable on any picture.
            if loopShows {
                Color.black.opacity(showsLyrics && !beside ? 0.5 : 0)
                LinearGradient(stops: [
                    .init(color: .black.opacity(0.45), location: 0),
                    .init(color: .clear, location: 0.2),
                    .init(color: .clear, location: 0.6),
                    .init(color: .black.opacity(0.75), location: 1),
                ], startPoint: .top, endPoint: .bottom)
            }
        }
        .frame(maxWidth: beside ? column : .infinity, maxHeight: .infinity)
        .clipShape(.rect(cornerRadius: beside ? 14 : 0))
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        // Past the display's own margins and the safe area, unless it stands beside the lyrics.
        .padding(.horizontal, beside ? 0 : -20)
        .padding(.bottom, beside ? 0 : -8)
        .ignoresSafeArea(edges: beside ? [] : .all)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private func ready(_ id: UUID) {
        guard let index = loops.firstIndex(where: { $0.id == id }), !loops[index].ready else { return }
        // A loop for a song already skipped past never shows over another one.
        guard loops[index].trackID == song?.id else {
            loops.remove(at: index)
            return
        }
        let older = loops[..<index].map(\.id)
        withAnimation(.easeInOut(duration: 0.6)) { loops[index].ready = true }
        Task {
            try? await Task.sleep(for: .milliseconds(650))
            loops.removeAll { older.contains($0.id) }
        }
    }

    private func stuck(_ id: UUID) {
        withAnimation(.easeInOut(duration: 0.5)) { loops.removeAll { $0.id == id } }
    }

    private func loadCanvas() async {
        guard let song, wantsCanvas, model.canvasEnabled else {
            withAnimation(.easeInOut(duration: 0.5)) { loops.removeAll() }
            return
        }
        loops.removeAll { !$0.ready && $0.trackID != song.id }
        // The saved loop of one of the listener's files plays on when a Private Session begins or ends.
        let staying = loops.last { $0.trackID == song.id && model.keepsCanvas($0.clip, of: song) }?.id
        let leaving = loops.map(\.id).filter { $0 != staying }
        let clip = staying == nil ? await model.canvas(for: song) : nil
        guard !Task.isCancelled else { return }
        if let clip { loops.append(Loop(clip: clip, trackID: song.id)) }
        if clip != nil || staying != nil {
            // The last loop goes when the new one shows (`ready`), or after a moment if it doesn't.
            try? await Task.sleep(for: .seconds(6))
            guard !Task.isCancelled else { return }
        }
        withAnimation(.easeInOut(duration: 0.5)) { loops.removeAll { leaving.contains($0.id) } }
    }

    /// The next song's lyrics and Canvas near this one's end, so both are there when it starts.
    private func lookAhead() async {
        guard let id = song?.id else { return }
        while !Task.isCancelled {
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled, let now = model.hub?.remote, let current = Track(hub: now.track), current.id == id else { return }
            guard scenePhase == .active, now.state.isPlaying,
                  RemoteDisplayRules.looksAhead(position: model.hub?.livePosition(now) ?? 0, duration: current.duration) else { continue }
            guard let next = now.state.upcoming.first.flatMap({ Track(hub: $0.track) }) else { return }
            let model = model
            let lyrics = wantsLyrics, canvas = wantsCanvas
            // Its own task: the song change (which ends this one) mustn't cut the lookups short.
            Task {
                if lyrics { await model.prefetchLyrics(next) }
                if canvas { _ = await model.canvas(for: next) }
            }
            return
        }
    }

    // MARK: What is on screen

    @ViewBuilder
    private func content(_ layout: RemoteDisplayRules.Layout, size: CGSize, column: CGFloat) -> some View {
        switch layout {
        case .lyrics:
            VStack(spacing: 12) {
                Color.clear.frame(height: 44)
                lyrics
                title(large: false)
                uprightControls
            }
        case .beside:
            HStack(spacing: 28) {
                VStack(alignment: .leading, spacing: 10) {
                    if loopShows {
                        Spacer(minLength: 0)
                    } else {
                        Spacer(minLength: 0)
                        cover(side: max(80, min(column, size.height - 120)))
                    }
                    title(large: false).padding(.horizontal, loopShows ? 14 : 0)
                    if !loopShows { Spacer(minLength: 0) }
                }
                .padding(.bottom, loopShows ? 12 : 0)
                .frame(width: column)
                lyrics
            }
        case .canvas:
            VStack(spacing: 12) {
                Spacer()
                title(large: true)
                if size.width <= size.height { uprightControls }
            }
        case .cover:
            if size.width > size.height {
                HStack(spacing: 28) {
                    cover(side: max(80, min(column, size.height - 60)))
                    title(large: true)
                }
            } else {
                VStack(spacing: 24) {
                    Spacer()
                    cover(side: min(size.width, size.height * 0.5))
                    title(large: true)
                    Spacer()
                    uprightControls
                }
            }
        }
    }

    @ViewBuilder private var lyrics: some View {
        if let song {
            LyricsPane(track: song, accent: accent, showsButtons: showsControls).id(song.id)
        }
    }

    private func cover(side: CGFloat) -> some View {
        ArtworkView(artwork: remote.track.artwork, points: side)
            .frame(width: side, height: side)
            .clipShape(.rect(cornerRadius: 12))
            .shadow(color: .black.opacity(0.4), radius: 24, y: 12)
            .accessibilityHidden(true)
    }

    private func title(large: Bool) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            MarqueeText(text: remote.track.displayTitle, font: large ? .title.weight(.heavy) : .headline)
            Text(remote.track.artistLine)
                .font(large ? .title3.weight(.medium) : .subheadline)
                .foregroundStyle(.white.opacity(0.7))
                .lineLimit(1)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .id(remote.track.id)
        .transition(.opacity)
    }

    // MARK: Controls

    private var topBar: some View {
        HStack(spacing: 0) {
            Button(action: close) {
                Image(systemName: "xmark")
                    .font(.system(size: 17, weight: .bold))
                    .frame(width: 44, height: 44)
                    .contentShape(.rect)
            }
            .buttonStyle(PressScale())
            .accessibilityLabel("Close Display")
            Color.clear.frame(width: 44, height: 1)
            Label(remote.device.name, systemImage: HubDeviceRow.symbol(remote.device.kind))
                .font(.footnote.weight(.bold))
                .lineLimit(1)
                .frame(maxWidth: .infinity)
            toggle("Canvas", symbol: wantsCanvas ? "video.fill" : "video.slash", isOn: $wantsCanvas).opacity(model.canvasEnabled ? 1 : 0)
                .disabled(!model.canvasEnabled)
                .accessibilityHidden(!model.canvasEnabled)
            toggle("Lyrics", symbol: wantsLyrics ? "quote.bubble.fill" : "quote.bubble", isOn: $wantsLyrics)
                .disabled(!canLyrics)
        }
        .padding(.horizontal, -10)
        .opacity(showsControls ? 1 : 0)
        .allowsHitTesting(showsControls)
    }

    private func toggle(_ label: LocalizedStringKey, symbol: String, isOn: Binding<Bool>) -> some View {
        Button { withAnimation(.easeInOut(duration: 0.35)) { isOn.wrappedValue.toggle() } } label: {
            Image(systemName: symbol)
                .font(.system(size: 17, weight: .semibold))
                .frame(width: 44, height: 44)
                .contentShape(.rect)
        }
        .buttonStyle(PressScale())
        .foregroundStyle(.white.opacity(isOn.wrappedValue ? 1 : 0.6))
        .accessibilityLabel(label)
        .accessibilityAddTraits(isOn.wrappedValue ? .isSelected : [])
    }

    @ViewBuilder private var uprightControls: some View {
        if showsControls {
            VStack(spacing: 10) {
                RemoteScrubber(remote: remote) { scrubbing = $0 }
                RemoteTransport(remote: remote)
            }
            .transition(.opacity)
        }
    }

    private var wideControls: some View {
        HStack(spacing: 24) {
            RemoteTransport(remote: remote).frame(width: 300)
            RemoteScrubber(remote: remote) { scrubbing = $0 }
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 4)
        .background(.black.opacity(0.55), in: .rect(cornerRadius: 22))
    }
}
