import OpenMusicCore
import SwiftUI

/// Flow's measurements for the songs on a playlist page, and the one transition preview: songs are measured as their
/// rows show up, two at a time.
@MainActor
@Observable
final class FlowLab {
    static let shared = FlowLab()

    private(set) var infos: [String: FlowInfo] = [:]
    private(set) var measuring: Set<String> = []
    private(set) var unmeasurable: Set<String> = []
    let preview = FlowPreview()
    /// The preview's two songs are being fetched; it plays right after.
    private(set) var isLoadingPreview = false
    /// A preview plays or is about to.
    var isPreviewing: Bool { isLoadingPreview || preview.isPlaying }
    @ObservationIgnored private var previewTask: Task<Void, Never>?
    /// When a song's audio last couldn't be had while there was a network (a song without a match on YouTube Music, say):
    /// asked again no sooner than `askAgain` later.
    @ObservationIgnored private var notLoaded: [String: Date] = [:]
    private static let askAgain: TimeInterval = 2 * 60
    @ObservationIgnored private var queue: [Track] = []
    @ObservationIgnored private var running = 0
    /// The editor's two songs as they were found, by song: playing the preview again, with another Flow or another way,
    /// asks no service again. Gone when the editor closes (`forgetStreams`). Observed: from the moment one is there, the beat
    /// around a place in it can be measured.
    private var streams: [String: PlayableStream] = [:]
    /// Whether the player finds them reported twice as long as they are (`movedLength`), by address.
    @ObservationIgnored private var reportedDouble: [URL: Bool] = [:]
    /// The recording that was measured for the editor's songs, by song.
    @ObservationIgnored private var audio: [String: String] = [:]
    /// Songs whose stream can't have filters (HLS): only their volume moves, in playback too.
    private(set) var untappable: Set<String> = []

    func info(_ track: Track) -> FlowInfo? {
        if let known = infos[track.id] { return known }
        return FlowAnalyzer.shared.cached(track)
    }

    /// What another device measured counts for showing even while its beat isn't known well enough here to mix on.
    func shown(_ track: Track) -> FlowInfo? { info(track) ?? FlowAnalyzer.shared.shown(track) }

    /// The song's tempo: the beat at its end, else at its start (only beats Flow trusts).
    func bpm(_ track: Track) -> Double? {
        guard let info = shown(track) else { return nil }
        if let tail = info.tail, tail.isTrusted { return tail.bpm }
        if let intro = info.intro, intro.isTrusted { return intro.bpm }
        return nil
    }

    func request(_ track: Track, model: AppModel) {
        guard shown(track) == nil, !measuring.contains(track.id), !unmeasurable.contains(track.id),
              !queue.contains(where: { $0.id == track.id }),
              notLoaded[track.id].map({ Date().timeIntervalSince($0) >= Self.askAgain }) ?? true else { return }
        queue.append(track)
        pump(model)
    }

    /// The row went off screen before its turn: it isn't measured (scrolling through a long playlist asks nothing for
    /// the songs passed by).
    func cancel(_ track: Track) {
        queue.removeAll { $0.id == track.id }
    }

    private func pump(_ model: AppModel) {
        // YouTube refused this network for a while: measuring waits (the rows ask again when they show up).
        while running < 2, !queue.isEmpty, !YouTubeBotCheck.isPaused {
            let track = queue.removeFirst()
            // A tempo in a list is no reason to ask YouTube for a whole page of songs: a few at a time, the others when the
            // list is looked at again (`YouTubeRequests`). Songs kept on the iPhone are measured from their file.
            if track.provider != .soundcloud, track.provider != .local, !model.downloads.isDownloaded(track), !PlayedSongs.shared.has(track), !YouTubeRequests.tryExtra(.listBeats) { continue }
            running += 1
            measuring.insert(track.id)
            Task {
                let result = await tryMeasuring(track, model: model)
                measuring.remove(track.id)
                switch result {
                case .measured(let info): infos[track.id] = info
                case .unmeasurable: unmeasurable.insert(track.id)
                // No verdict: the row asks again when it shows up, or the network is back.
                case .notLoaded: notLoaded[track.id] = model.downloads.isOffline || YouTubeBotCheck.isPaused ? nil : Date()
                }
                running -= 1
                pump(model)
            }
        }
    }

    private enum Measurement {
        case measured(FlowInfo)
        /// Its audio is there but can't be measured (it only streams as HLS, or couldn't be decoded).
        case unmeasurable
        /// Its audio wasn't there (offline, the service didn't answer, YouTube's bot-check pause).
        case notLoaded
    }

    private func tryMeasuring(_ track: Track, model: AppModel, detailed: Bool = false) async -> Measurement {
        // What a row measured counts for a transition only where the same copy will play.
        let isSame = !detailed || model.playingCopy(track, exact: true) == model.playingCopy(track, exact: false)
        var known = isSame ? info(track) : nil
        if let known, !detailed || known.isCurrent { return .measured(known) }
        let playable = await model.flowPlayable(track, exact: detailed)
        if detailed { audio[track.id] = playable.map { FlowAnalyzer.key(for: $0.track) } }
        // The editor's songs are opened once, for all it measures and plays of them.
        func opened(_ found: (track: Track, engine: AVPlaybackEngine)) async -> PlayableStream? {
            guard detailed, let stream = streams[track.id], Self.isGood(stream) else { return await Self.backgroundStream(found) }
            return stream
        }
        if !isSame, let playable {
            known = FlowAnalyzer.shared.cached(playable.track)
            if let known, known.isCurrent { return .measured(known) }
        }
        guard let found = playable, let stream = await opened(found) else { return known.map { .measured($0) } ?? .notLoaded }
        if detailed, !Task.isCancelled { keep(stream, for: track, as: found.track) }
        if FlowAnalyzer.canMeasure(stream) {
            if let info = await FlowAnalyzer.shared.info(for: found.track, stream: stream, detailed: detailed) { return .measured(info) }
            if known == nil, FlowAnalyzer.shared.wasUnreached(found.track, stream: stream) { return .notLoaded }
        }
        if let known { return .measured(known) }
        // During the pause YouTube hands out no file to measure, which says nothing about the song.
        return YouTubeBotCheck.isPaused ? .notLoaded : .unmeasurable
    }

    /// For the editor: as a transition needs it (`FlowAnalyzer.info`).
    func measure(_ track: Track, model: AppModel) async -> FlowInfo? {
        guard case .measured(let found) = await tryMeasuring(track, model: model, detailed: true) else { return nil }
        let info = FlowAnalyzer.shared.sized(found, id: audioID(of: track))
        infos[track.id] = info
        return info
    }

    /// The recording `measure` took for the song.
    func audioID(of track: Track) -> String { audio[track.id] ?? FlowAnalyzer.key(for: track) }

    /// The song's stream for the editor, from which the beat around any place is measured, and of a streamed song its
    /// waveform at both ends (`FlowAnalyzer.wave`; a file's comes piece by piece: `nextWave`).
    func openForEditor(_ track: Track, model: AppModel) async {
        guard let found = await model.flowPlayable(track, exact: true) else { return }
        var stream = streams[track.id].flatMap { Self.isGood($0) ? $0 : nil }
        if stream == nil { stream = await Self.backgroundStream(found) }
        // (The editor closed meanwhile: nothing is kept for it.)
        guard let stream, !Task.isCancelled else { return }
        keep(stream, for: track, as: found.track)
        guard FlowAnalyzer.canMeasure(stream), !stream.url.isFileURL else { return }
        _ = await FlowAnalyzer.shared.waveform(for: found.track, stream: stream)
    }

    /// The stream there is for one of the editor's songs. Nothing is looked up for it.
    func stream(of track: Track) -> PlayableStream? { streams[track.id] }

    /// The stream to finish a saved transition with, when the editor closed before it had one: the one playback asks for too.
    func laterStream(of track: Track, audioID: String, model: AppModel) async -> PlayableStream? {
        guard let found = await model.flowPlayable(track, exact: true), let stream = await Self.backgroundStream(found),
              FlowAnalyzer.key(for: found.track, stream: stream) == audioID else { return nil }
        return stream
    }

    /// The length a transition moved by beats is counted back from (`TransitionPlaces.movedLength`), as the player finds it when the
    /// song is open there.
    func movedLength(of track: Track, real: TimeInterval) -> TimeInterval? {
        guard let stream = streams[track.id] ?? AVPlaybackEngine.localStream(for: track) else {
            return TransitionPlaces.movedLength(stated: track.duration, real: real)
        }
        let isDouble = reportedDouble[stream.url] ?? AVPlaybackEngine.isReportedDouble(stream)
        reportedDouble[stream.url] = isDouble
        return isDouble ? TransitionPlaces.movedLength(stated: stream.duration ?? track.duration, real: real) : nil
    }

    private static func isGood(_ stream: PlayableStream) -> Bool { (stream.expiresAt?.timeIntervalSinceNow ?? .infinity) > 60 }

    /// The song's stream for measuring, looked up as background work: it never takes YouTube's one try during a
    /// bot-check pause (that's the played song's).
    private static func backgroundStream(_ found: (track: Track, engine: AVPlaybackEngine)) async -> PlayableStream? {
        try? await YouTubeBotCheck.$background.withValue(true) { try await found.engine.flowStream(for: found.track) }
    }

    /// The editor opened: the music pauses until it closes (`EditorPause`).
    func editorOpened(_ id: UUID, model: AppModel) {
        let stop: @MainActor () -> Void = { [weak self, weak model] in
            if let self, let model { stopPreview(model: model) }
        }
        model.player.endsPreview = stop
        preview.onEnd = stop
        model.player.editorOpened(id)
    }

    /// Plays the transition from `a` into `b` as `plan` lays it out; music that plays all the same (the listener wanted it, or
    /// a group does) pauses once it starts. One at a time: a new one replaces it, `stopPreview` ends it also while its songs
    /// are still being fetched.
    func startPreview(_ plan: FlowPlan, a: Track, b: Track, model: AppModel, failed: @escaping @MainActor () -> Void) {
        previewTask?.cancel()
        preview.stop()
        isLoadingPreview = true
        model.player.previewAsked()
        previewTask = Task {
            let streams = await previewStreams(a, b, model: model)
            // Stopped or closed meanwhile: whoever did that tidied up.
            guard !Task.isCancelled else { return }
            isLoadingPreview = false
            guard let streams else {
                // An earlier preview may have paused a group's music.
                stopPreview(model: model)
                return failed()
            }
            model.player.previewStarts()
            model.playback.audioSession.isPreviewing = true
            // Only what the deck shows: from where the first song comes into view to where the next one leaves it.
            let shown = TransitionDeck.margin(plan)
            preview.play(plan, a: streams.a, b: streams.b, before: shown, after: shown,
                         tempoA: model.player.tempo(of: a), tempoB: model.player.tempo(of: b))
        }
    }

    private func previewStreams(_ a: Track, _ b: Track, model: AppModel) async -> (a: PlayableStream, b: PlayableStream)? {
        guard let sa = await previewStream(a, model: model), !Task.isCancelled,
              let sb = await previewStream(b, model: model) else { return nil }
        return (sa, sb)
    }

    private func previewStream(_ track: Track, model: AppModel) async -> PlayableStream? {
        if let known = streams[track.id], Self.isGood(known) { return known }
        guard let found = await model.flowPlayable(track, exact: true), !Task.isCancelled,
              let stream = try? await found.engine.flowStream(for: found.track) else { return nil }
        keep(stream, for: track, as: found.track)
        return stream
    }

    /// `playable`: the song it is a stream of (`AppModel.flowPlayable`).
    private func keep(_ stream: PlayableStream, for track: Track, as playable: Track) {
        streams[track.id] = stream
        audio[track.id] = FlowAnalyzer.key(for: playable, stream: stream)
        if VocalReduction.canTap(stream) { untappable.remove(track.id) } else { untappable.insert(track.id) }
    }

    /// The editor closed, or a song of its preview didn't load: looked up anew the next time.
    func forgetStreams() {
        preview.close()
        streams = [:]
        reportedDouble = [:]
    }

    func stopPreview(model: AppModel) {
        previewTask?.cancel()
        previewTask = nil
        isLoadingPreview = false
        preview.stop()
        model.playback.audioSession.isPreviewing = false
        model.player.previewEnded()
    }
}

/// The Flow switch of a playlist (or album): its songs blend like a mix, and each one shows its tempo and the way
/// into the next.
struct FlowPlaylistToggle: View {
    let context: PlaybackContext
    @Environment(AppModel.self) private var model

    var body: some View {
        let settings = model.playback.settings
        let on = settings.isFlowOn(context)
        Button {
            settings.setFlow(!on, for: context)
        } label: {
            Label {
                on ? Text("Flow On") : Text("Flow")
            } icon: {
                Image(systemName: on ? "wand.and.stars.inverse" : "wand.and.stars")
            }
            .font(.subheadline.weight(.semibold))
        }
        .buttonStyle(.plain)
        .foregroundStyle(on ? Color.songless : .secondaryText)
        .accessibilityValue(on ? Text("On") : Text("Off"))
        .accessibilityHint("Songs of this playlist blend into each other like a mix.")
    }
}

/// Under a song in a Flow playlist: its tempo, and the transition into the next song with a button to edit it.
struct FlowSongLine: View {
    let track: Track
    let next: Track?
    @Environment(AppModel.self) private var model
    @State private var editing = false

    var body: some View {
        let lab = FlowLab.shared
        let settings = model.playback.settings
        HStack(spacing: 10) {
            HStack(spacing: 4) {
                Image(systemName: "metronome")
                if let bpm = lab.bpm(track) {
                    Text("\(Int(bpm.rounded())) BPM").monospacedDigit()
                } else if lab.measuring.contains(track.id) {
                    ProgressView().controlSize(.mini)
                } else if lab.shown(track) != nil {
                    // Measured, and there is none. A song that couldn't be loaded or measured keeps the dash.
                    Text("No steady beat")
                } else {
                    Text("– BPM")
                }
            }
            .foregroundStyle(.secondaryText)
            // The tempo is whole, the transition takes what is left.
            .layoutPriority(1)
            if let next {
                // As the editor keeps it and playback asks for it: a stand-in counts as the song it stands for.
                let song = DownloadCenter.songID(track)
                let own = settings.transition(from: song, to: DownloadCenter.songID(next))
                let choice = own ?? settings.transition(after: song) ?? settings.defaultTransition
                let words = choice.wording(isOwn: own != nil)
                Button { editing = true } label: {
                    HStack(spacing: 4) {
                        Image(systemName: own != nil ? "slider.horizontal.3" : choice.style.symbol)
                        // Narrow, the beats go first, then the way: that it is the listener's own stays.
                        ViewThatFits(in: .horizontal) {
                            ForEach(words.forms, id: \.self) { transitionLine($0) }
                        }
                        Image(systemName: "chevron.right").font(.caption2.weight(.bold))
                    }
                }
                .buttonStyle(.plain)
                .foregroundStyle(Color.songless)
                .accessibilityLabel(Text("Edit Transition"))
                .accessibilityValue(transitionLine(words))
                .frame(maxWidth: .infinity, alignment: .trailing)
            }
        }
        .font(.caption.weight(.medium))
        .lineLimit(1)
        .onAppear { lab.request(track, model: model) }
        .onDisappear { lab.cancel(track) }
        .onChange(of: model.downloads.isOffline) { _, offline in
            if !offline { lab.request(track, model: model) }
        }
        .sheet(isPresented: $editing) {
            if let next { TransitionEditor(a: track, b: next).sheetToasts() }
        }
    }
}

/// Edits the transition from one song into the next: a stage that always stays in sight, laid out like a DJ deck, and one panel
/// under it (`EditorTab`), the only thing that scrolls. On the stage the ending song lies above, the next one below, and the
/// stretch they play together is a box with the volume or EQ curves in it. Drag a song to move it, the box's right edge to
/// change the length. Position has the two whole songs, any place in them can be chosen, and the rows that go by beats, parts of
/// one and 10 ms. What a change does to what is picked is `TransitionDraft`'s (SonglessLogic).
///
/// Flow Classic and Flow Experimental are both here, whichever is on: it opens with the one these songs would play with now,
/// each keeps what was changed in it while the editor is open (the places belong to both), and what is saved plays as it was
/// heard here. A change plays by itself once it has settled.
struct TransitionEditor: View {
    let a: Track
    let b: Track
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.verticalSizeClass) private var heightClass
    /// The Flow that is shown, and what is picked for each of the two.
    @State private var draft = TransitionDraft(version: .classic, classic: TransitionChoice(), gentle: TransitionChoice())
    /// What is kept for the two songs, and whether the editor has begun with it.
    @State private var saved: TransitionChoice?
    @State private var isOpen = false
    /// The ways each Flow played last when the editor opened: it shows what would play now.
    @State private var recent: (blends: [FlowBlend]?, ways: [FlowRecipe]?)
    @State private var planned = PlanMemory()
    @State private var showsWhy = false
    /// Both songs as they were measured, and as they are planned with: from and to where the listener set them.
    @State private var measured: (a: FlowInfo, b: FlowInfo)?
    @State private var infos: (a: FlowInfo, b: FlowInfo)?
    /// Counts what came to be known since: beats around a place, waveforms, streams.
    @State private var known = 0
    /// A song dragged in its overview: the transition goes along as it is, planned anew where it is let go.
    @State private var moving: Moving?
    /// A finger holds a song, the box's edge or a point in the deck.
    @State private var holdsDeck = false
    /// The beat around a place was measured meanwhile.
    @State private var measuredMeanwhile = false
    /// Let go in the overview before the beat was known there (ms): from here to the next bar, unless it was moved since.
    @State private var toBar: (a: Int?, b: Int?) = (nil, nil)
    /// Where the songs are still drawn after they were moved, against where they are now (s of each).
    @State private var glide: (a: Double, b: Double) = (0, 0)
    @State private var step = PlaceStep.beat
    @State private var loading = true
    @State private var previewFailed = false
    /// No beat is known where a song was moved to. Not anew with every place a finger passes.
    @State private var goesByTime = false
    /// What the panel under the stage shows, and which way it was reached: the new one comes from there.
    @State private var tab = EditorTab.style
    @State private var isForward = true
    /// The part shown under Sound; the deck shows its curves then.
    @State private var part = TransitionPart.volume
    /// Its curves are being drawn by hand in the deck (Customize): the panel gives way to a small bar.
    @State private var isDrawing = false
    /// What its preset does, as points: they are dragged from there, and Reset goes back to it.
    @State private var preset: CurvePair?
    @State private var restart: Task<Void, Never>?
    /// A change is to be heard: once it has settled, no finger holds anything and the beat there is known.
    @State private var previewDue = false
    /// This editor, for the music it pauses.
    @State private var id = UUID()
    /// Cancel with changes not saved: asked before they go.
    @State private var askDiscard = false

    private var version: FlowVersion { draft.version }
    private var choice: TransitionChoice { draft.classic }

    var body: some View {
        let plan = moving?.shown ?? currentPlan, next = heardNext(plan)
        VStack(spacing: 0) {
            topBar
            StageLayout(grown: isDrawing ? 1 : 0, isWide: heightClass == .compact) {
                SongLine(track: a, bpm: (grid(true).flatMap { $0.isTrusted ? $0.bpm : nil } ?? FlowLab.shared.bpm(a)).map { $0 * rates.a })
                stage(plan)
                SongLine(track: b, bpm: next.bpm, from: next.from)
                notice
                VStack(spacing: 0) {
                    tabs
                    panel(plan)
                }
                .animation(Self.fade) { $0.opacity(isDrawing ? 0 : 1) }
                .allowsHitTesting(!isDrawing)
                .accessibilityHidden(isDrawing)
                drawingBar
                    .animation(Self.fade) { $0.opacity(isDrawing ? 1 : 0) }
                    .allowsHitTesting(isDrawing)
                    .accessibilityHidden(!isDrawing)
            }
            .animation(motion, value: [previewFailed, goesByTime])
        }
        .background(Color(white: 0.07).ignoresSafeArea())
        .preferredColorScheme(.dark)
        // Swiping it away would lose the changes too.
        .interactiveDismissDisabled(edited || isDrawing)
        // VoiceOver's way back: out of Customize first.
        .accessibilityAction(.escape) { if isDrawing { finishDrawing() } else { cancel() } }
        .confirmationDialog("Discard your changes to this transition?", isPresented: $askDiscard, titleVisibility: .visible) {
            Button("Discard", role: .destructive) { dismiss() }
        }
        .onAppear {
            // First what plays now, which the pause changes: a running transition ends with it.
            if !isOpen {
                open()
                model.transitionEditorOpens()
            }
            FlowLab.shared.editorOpened(id, model: model)
        }
        .background(ClosedWatch { [id = id, model = model] in model.player.editorClosed(id) })
        .task { await load() }
        // The beat around a place that isn't known yet. One that isn't needed any more is given up.
        .task(id: missing(true)) { await measurePlace(true) }
        .task(id: missing(false)) { await measurePlace(false) }
        .task(id: Filling(a: hasFile(a), b: hasFile(b), waits: waitsToFill)) { await fillWaves() }
        // (Also when something only covers it: the preview stops, the music stays paused.)
        .onDisappear {
            restart?.cancel()
            previewDue = false
            FlowLab.shared.stopPreview(model: model)
            FlowLab.shared.forgetStreams()
        }
        // Something to be heard; not on opening, which sets it too.
        .onChange(of: Picked(version: version, choice: draft.current, isOpen: isOpen)) { before, _ in if before.isOpen { changedPreview() } }
        .onChange(of: isHeld) { _, held in
            if held { restart?.cancel() } else { letGoOfAll() }
        }
        .onChange(of: isWithoutBeat) { _, without in if let without { goesByTime = without } }
        .onChange(of: isMeasuring) { _, measuring in if !measuring { restartPreview() } }
        .onChange(of: FlowLab.shared.preview.hasFailed) { _, failed in
            // Found, but it didn't load: the next try looks the songs up anew.
            guard failed else { return }
            previewFailed = true
            FlowLab.shared.forgetStreams()
            FlowLab.shared.stopPreview(model: model)
        }
    }

    // MARK: Parts

    /// Fades alone are the same with Reduce Motion.
    private static let fade = Animation.easeInOut(duration: 0.25)
    /// What moves; with Reduce Motion it is just there.
    private var motion: Animation? { reduceMotion ? nil : .smooth(duration: 0.3) }

    /// Something else is picked: what is drawn moves there.
    private func change(_ act: () -> Void) { withAnimation(reduceMotion ? nil : .snappy, act) }

    /// The deck, or why there is none.
    private func stage(_ plan: FlowPlan?) -> some View {
        ZStack {
            if let plan {
                deck(plan)
            } else if loading {
                VStack(spacing: 10) {
                    ProgressView()
                    Text("Measuring the beat…").font(.footnote).foregroundStyle(.secondaryText)
                }
            } else {
                let reason = Text("These two songs can't be measured right now (offline, or the service didn't give the audio).")
                    .font(.footnote).foregroundStyle(.secondaryText).multilineTextAlignment(.center).padding(.horizontal, 30)
                ViewThatFits(in: .vertical) {
                    reason
                    ScrollView { reason }
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    /// Between the songs and the panel, whatever that shows: that the preview couldn't be loaded, and that there is no beat to go by.
    private var notice: some View {
        VStack(spacing: 0) {
            if previewFailed { notice(Text("Couldn't load the songs for the preview."), .red) }
            if goesByTime { notice(Text("No beat known here: the songs go by time."), .secondaryText) }
        }
        .frame(maxWidth: .infinity)
    }

    private func notice(_ text: Text, _ color: Color) -> some View {
        text.font(.footnote).foregroundStyle(color).multilineTextAlignment(.center)
            // (The panel keeps its room.)
            .dynamicTypeSize(...DynamicTypeSize.accessibility1)
            .fixedSize(horizontal: false, vertical: true)
            .padding(.horizontal, EditorGrid.edge).padding(.top, 8)
            .transition(.opacity)
    }

    private var tabs: some View {
        // (Flow Experimental picks its sound itself.)
        Segments(label: "Edit Transition", values: version == .classic ? EditorTab.allCases : [.style, .position], selected: tab, isWide: true) { Text($0.title) } pick: { new in
            isForward = new.rawValue > tab.rawValue
            withAnimation(Self.fade) { tab = new }
        }
        // (Not from under a finger that holds a song.)
        .allowsHitTesting(!isHeld)
        .padding(.horizontal, EditorGrid.edge)
        .padding(.top, 8)
        .padding(.bottom, EditorGrid.group)
    }

    private func panel(_ plan: FlowPlan?) -> some View {
        ZStack(alignment: .top) {
            ScrollViewReader { scroll in
                ScrollView {
                    Group {
                        switch tab {
                        case .style: style(plan)
                        case .position: position(plan)
                        case .sound: sound(plan)
                        }
                    }
                    .padding(.horizontal, EditorGrid.edge)
                    .padding(.bottom, EditorGrid.group)
                }
                .scrollBounceBehavior(.basedOnSize)
                // Opened at the panel's lower edge, it would be out of sight.
                .onChange(of: showsWhy) { _, shows in if shows { withAnimation(motion) { scroll.scrollTo(Self.reasons, anchor: .top) } } }
            }
            .id(tab)
            .transition(reduceMotion ? .opacity : .asymmetric(insertion: .offset(x: isForward ? 16 : -16).combined(with: .opacity), removal: .opacity))
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
    }

    private static let reasons = "reasons"

    /// What something is, and its small control at the right edge; under each other where the text is large.
    private func line(_ title: Text, @ViewBuilder _ control: () -> some View) -> some View {
        let title = title.font(.subheadline), control = control()
        return ViewThatFits(in: .horizontal) {
            HStack(spacing: 0) { title.lineLimit(1); Spacer(minLength: EditorGrid.row); control }
            VStack(alignment: .leading, spacing: 8) { title; control }.frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    /// The small buttons beside a line and under the stage.
    private func small(_ title: Text) -> some View {
        title.font(.subheadline.weight(.medium)).lineLimit(1).minimumScaleFactor(0.6)
            .padding(.horizontal, 14)
            .frame(minHeight: EditorGrid.control)
            .background(EditorGrid.fill, in: .rect(cornerRadius: EditorGrid.corner))
            .touchable()
    }

    // MARK: Style

    private func style(_ plan: FlowPlan?) -> some View {
        VStack(alignment: .leading, spacing: EditorGrid.group) {
            versionPicker
            if version == .classic { presets }
            way(plan)
            if version == .experimental, let plan { otherWays(plan) }
            if let plan, plan.style != .cut || !plan.reasons.isEmpty { why(plan).id(Self.reasons) }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var versionPicker: some View {
        line(Text("Flow Version")) {
            // Names, the same in every language, as in Settings.
            Segments(label: "Flow Version", values: [FlowVersion.classic, .experimental], selected: version) { Text(verbatim: $0 == .classic ? "Classic" : "Experimental") } pick: {
                draft.turn(to: $0, shown: currentPlan)
                toBar = (nil, nil)
            }
        }
    }

    /// What the way is called, how long it takes, and what it does.
    @ViewBuilder
    private func way(_ plan: FlowPlan?) -> some View {
        let isOwn = version == .classic && choice.mix != nil
        if plan != nil || version == .classic {
            VStack(alignment: .leading, spacing: 3) {
                HStack(alignment: .firstTextBaseline, spacing: 12) {
                    (isOwn ? Text("Custom") : Text(plan?.title ?? choice.style.title)).font(.title3.weight(.semibold))
                    Spacer(minLength: 0)
                    if let plan, plan.style != .cut {
                        Text("\(Int((plan.length / rates.a).rounded())) s").font(.body).monospacedDigit().foregroundStyle(.secondaryText).fixedSize()
                    }
                }
                // With the room of the longest one it could be: what lies below stays where it is.
                if !isOwn {
                    ZStack(alignment: .topLeading) {
                        Group {
                            if version == .experimental {
                                ForEach(FlowBlend.allCases, id: \.self) { Text($0.detail) }
                            } else {
                                ForEach(TransitionStyle.allCases, id: \.self) { Text($0.detail) }
                                ForEach(FlowRecipe.allCases, id: \.self) { Text($0.detail) }
                            }
                        }
                        .hidden()
                        Text(plan?.detail ?? choice.style.detail)
                    }
                    .font(.footnote).foregroundStyle(.secondaryText)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityElement(children: .combine)
        }
    }

    /// Flow Classic's ways to pick from, all of them in sight. None is marked once the parts were changed one by one: it is Custom then.
    private var presets: some View {
        ChipGrid {
            ForEach(TransitionStyle.allCases, id: \.self) { style in
                Chip(title: Text(style.title), symbol: style.symbol, isOn: choice.style == style && choice.mix == nil) {
                    // Flow (Automatic) picks the length too; another preset keeps the length as it is.
                    change { draft.style(style, shown: currentPlan) }
                }
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(Text("Presets"))
    }

    /// Flow Experimental's other ways.
    @ViewBuilder
    private func otherWays(_ plan: FlowPlan) -> some View {
        let ways = variants
        if ways.count < 2 {
            Text("Flow found no other way that suits these songs.").font(.footnote).foregroundStyle(.secondaryText)
        } else {
            let shown = ways.firstIndex { $0.score?.blend == plan.score?.blend }
            line(shown.map { Text("Variant \($0 + 1) of \(ways.count)").monospacedDigit() } ?? Text(verbatim: "")) {
                Button { nextVariant(after: plan, of: ways) } label: { small(Text("Another Variant")) }.buttonStyle(.plain)
            }
        }
    }

    /// Closed until it is asked for: what spoke for it, and what is heard of each song meanwhile.
    private func why(_ plan: FlowPlan) -> some View {
        DisclosureGroup(isExpanded: $showsWhy) {
            VStack(alignment: .leading, spacing: EditorGrid.group) {
                if !plan.reasons.isEmpty {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach(plan.reasons, id: \.self) { reason in
                            HStack(alignment: .firstTextBaseline, spacing: 8) {
                                Text(verbatim: "·").accessibilityHidden(true)
                                Text(reason.text)
                            }
                        }
                    }
                    .font(.subheadline).foregroundStyle(.secondaryText)
                }
                if plan.style != .cut { WayLines(plan: plan, a: a, b: b, rateA: rates.a) }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.top, EditorGrid.row)
        } label: {
            Text("Why This Transition").font(.subheadline.weight(.medium)).foregroundStyle(.white)
                .multilineTextAlignment(.leading)
                .frame(minHeight: EditorGrid.control)
                .touchable()
        }
        .tint(.white)
    }

    // MARK: Sound

    /// The parts of the transition, and the ways to do the one that is shown.
    private func sound(_ plan: FlowPlan?) -> some View {
        let mix = choice.mix ?? plan?.mix ?? .of(choice.style)
        return Group {
            if choice.style == .cut, choice.mix == nil {
                Text("A cut has no overlap to shape.").font(.footnote).foregroundStyle(.secondaryText)
                    .frame(maxWidth: .infinity, alignment: .leading)
            } else {
                VStack(spacing: EditorGrid.group) {
                    Segments(label: "Sound", values: TransitionPart.allCases, selected: part, isWide: true) { Text($0.title) } dot: { $0.color } pick: { one in
                        withAnimation(Self.fade) { part = one }
                    }
                    ZStack(alignment: .top) {
                        Group {
                            switch part {
                            case .volume:
                                ways(TransitionMix.Volume.allCases, mix.volume, \.title, mix, plan) { $0.volume = $1; $0.customVolume = nil }
                            case .eq:
                                ways(TransitionMix.EQ.allCases, mix.eq, \.title, mix, plan) { $0.eq = $1; $0.customEQ = nil }
                            case .filter:
                                ways(TransitionMix.Filter.allCases, mix.filter, \.title, mix, plan) { $0.filter = $1; $0.customFilter = nil }
                            case .effect:
                                ways(TransitionMix.Effect.allCases, mix.effect, \.title, mix, plan) { $0.effect = $1 }
                            }
                        }
                        .transition(.opacity)
                    }
                }
            }
        }
    }

    /// The ways to do the part that is shown, the one in use marked, and in the first row's corner the way to curves of one's own: at
    /// one place for every part, and never to be scrolled to.
    private func ways<Option: Hashable>(_ options: [Option], _ selected: Option, _ title: KeyPath<Option, LocalizedStringKey>, _ mix: TransitionMix,
                                        _ plan: FlowPlan?, _ pick: @escaping (inout TransitionMix, Option) -> Void) -> some View {
        let key = TransitionDeck.curveKey(part), isOwn = key.map { mix[keyPath: $0] != nil } ?? false
        return ChipGrid {
            ForEach(options, id: \.self) { option in
                Chip(title: Text(option[keyPath: title]), isOn: option == selected && !isOwn) {
                    var mix = mix
                    pick(&mix, option)
                    // The transition is kept part by part from now on (Custom).
                    change { draft.mix(mix, shown: currentPlan) }
                }
            }
            if key != nil, plan != nil {
                Chip(title: Text("Customize"), symbol: "slider.horizontal.3", isOn: isOwn) { customize(plan) }.layoutValue(key: IsInCorner.self, value: true)
            }
        }
        .sensoryFeedback(.selection, trigger: selected)
    }

    // MARK: Customize

    /// The curves being drawn, as points.
    private var drawn: CurvePair? {
        guard isDrawing, let key = TransitionDeck.curveKey(part) else { return nil }
        return choice.mix?[keyPath: key] ?? preset
    }

    /// The curves of the part that is shown, as `plan` has them.
    private func points(_ plan: FlowPlan) -> CurvePair {
        let level: (FlowLayers) -> (Double, Double) = switch part {
        case .eq: { (Double(TransitionDeck.eqLevel($0.eqA)), Double(TransitionDeck.eqLevel($0.eqB))) }
        case .filter: { (Double(TransitionDeck.eqLevel($0.filterA)), Double(TransitionDeck.eqLevel($0.filterB))) }
        default: { (Double($0.volumeA), Double($0.volumeB)) }
        }
        return CurvePair(a: .sampled { level(plan.layers(at: $0 * plan.length)).0 }, b: .sampled { level(plan.layers(at: $0 * plan.length)).1 })
    }

    /// Customize: the part's curves become points to drag in the deck, starting from what the preset does.
    private func customize(_ plan: FlowPlan?) {
        guard let plan, let key = TransitionDeck.curveKey(part) else { return }
        var mix = choice.mix ?? plan.mix
        // (Drawn before, the preset is what would play without that.)
        var plain = asked
        plain?.choice.mix?[keyPath: key] = nil
        let preset = points(mix[keyPath: key] == nil ? plan : plain.flatMap { PlanMemory.make($0).plan } ?? plan)
        self.preset = preset
        mix[keyPath: key] = mix[keyPath: key] ?? preset
        draft.mix(mix, shown: currentPlan)
        withAnimation(motion) { isDrawing = true }
    }

    private func finishDrawing() {
        withAnimation(motion) { isDrawing = false }
    }

    /// Under the stage while a curve is drawn: whose it is, how it goes, back to the preset, and out.
    private var drawingBar: some View {
        let canReset = drawn != nil && drawn != preset
        let name = Text(part.title).font(.headline).foregroundStyle(part.color).lineLimit(1).minimumScaleFactor(0.6).accessibilityAddTraits(.isHeader)
        let buttons = HStack(spacing: 8) {
            Button {
                // (Its points can still be dragged.)
                guard let key = TransitionDeck.curveKey(part), var mix = choice.mix else { return }
                mix[keyPath: key] = nil
                change { draft.mix(mix, shown: currentPlan) }
                // Automatic may close its filters only partly, picked part by part they close all the way: as the line is now.
                if let plan = currentPlan { preset = points(plan) }
            } label: {
                small(Text("Reset"))
            }
            .disabled(!canReset)
            .opacity(canReset ? 1 : 0.45)
            Button { finishDrawing() } label: { small(Text("Done")) }
        }
        .buttonStyle(.plain)
        return VStack(alignment: .leading, spacing: 8) {
            ViewThatFits(in: .horizontal) {
                HStack(spacing: 0) { name; Spacer(minLength: EditorGrid.row); buttons }
                VStack(alignment: .leading, spacing: 6) { name; buttons.frame(maxWidth: .infinity, alignment: .trailing) }
            }
            .dynamicTypeSize(...DynamicTypeSize.accessibility1)
            ScrollView {
                Text("Drag points. Tap to add or remove.")
                    .font(.footnote).foregroundStyle(.secondaryText)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            .scrollBounceBehavior(.basedOnSize)
        }
        .padding(.horizontal, EditorGrid.edge).padding(.vertical, EditorGrid.row)
    }

    private func cancel() { if edited { askDiscard = true } else { dismiss() } }

    private var topBar: some View {
        let settings = model.playback.settings
        return HStack(spacing: 12) {
            Button { cancel() } label: {
                Image(systemName: "xmark").font(.system(size: 17, weight: .semibold)).frame(width: 44, height: 44)
            }
            .buttonStyle(.plain)
            .background(Color.white.opacity(0.08), in: .circle)
            .accessibilityLabel(Text("Cancel"))
            Spacer(minLength: 0)
            if let plan = currentPlan {
                let playing = FlowLab.shared.isPreviewing
                // Until the first sound: fetching the songs, then getting both players ready.
                let starting = FlowLab.shared.isLoadingPreview || FlowLab.shared.preview.isStarting
                Button { togglePreview(plan) } label: {
                    Image(systemName: playing ? "stop.fill" : "play.fill")
                        .font(.system(size: 16, weight: .bold))
                        .contentTransition(.symbolEffect(.replace))
                        .opacity(starting ? 0 : 1)
                        .overlay { if starting { ProgressView().tint(.white) } }
                        .frame(width: 44, height: 44)
                        .background(Color.white.opacity(0.08), in: .circle)
                }
                .buttonStyle(.plain)
                .accessibilityLabel(playing ? Text("Stop Preview") : Text("Preview Transition"))
                .accessibilityValue(starting ? String(localized: "Loading", bundle: .app) : "")
            }
            Menu {
                Button("Reset Positions", systemImage: "arrow.uturn.backward") { resetPlaces() }
                    .disabled(!draft.isMoved)
                Button("Back to Automatic", systemImage: "wand.and.stars", role: .destructive) {
                    settings.setTransition(nil, from: songA, to: songB)
                    dismiss()
                }
                .disabled(settings.transition(from: songA, to: songB) == nil)
            } label: {
                Image(systemName: "ellipsis").font(.system(size: 17, weight: .semibold)).frame(width: 44, height: 44)
                    .background(Color.white.opacity(0.08), in: .circle)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("More Options")
            Button {
                let kept = kept
                settings.setTransition(kept, from: songA, to: songB)
                finishLater(kept)
                dismiss()
            } label: {
                // (The bar stays one row: with large text on a small iPhone the word gives way.)
                Text("Save").font(.body.weight(.semibold)).dynamicTypeSize(...DynamicTypeSize.xxxLarge).lineLimit(1).minimumScaleFactor(0.5)
                    .padding(.horizontal, 22).frame(height: 44)
            }
            .buttonStyle(.plain)
            .foregroundStyle(changed ? Color.black : .secondaryText)
            .background(changed ? Color.songless : Color.white.opacity(0.08), in: .capsule)
            .disabled(!changed)
        }
        .padding(.horizontal, EditorGrid.edge)
        .padding(.top, 14)
        .padding(.bottom, 6)
    }

    // MARK: State

    /// What is picked, and whether that is the listener's doing: opening sets it too.
    private struct Picked: Equatable { var version: FlowVersion, choice: TransitionChoice, isOpen: Bool }

    /// Something was changed since the editor opened: asked before it goes.
    private var edited: Bool { isOpen && draft.isEdited }
    /// There is something to save: what would be kept isn't kept yet. What is kept and was only looked at stays as it is.
    private var changed: Bool { saved == nil || edited && saved != kept }

    /// What Save keeps: these songs go together this way again, whichever Flow is on.
    private var kept: TransitionChoice { draft.kept(currentPlan, sure: isSure) }

    /// The songs as their transitions are kept: a stand-in counts as the song it stands for, as in playback.
    private var songA: String { DownloadCenter.songID(a) }
    private var songB: String { DownloadCenter.songID(b) }

    /// The tempos the two songs play at here.
    private var rates: (a: Double, b: Double) { (model.player.tempo(of: a).rate, model.player.tempo(of: b).rate) }

    /// The plans for what is picked, kept while nothing they are made from changes: the page asks for them several times each
    /// time it is drawn.
    private final class PlanMemory {
        struct Asked: Equatable {
            var a: FlowInfo, b: FlowInfo
            var edges: FlowEdges
            /// With the places that count now.
            var choice: TransitionChoice
            /// Flow Experimental's way that is kept for them.
            var saved: FlowBlend?
            /// Nil: Flow Classic.
            var taste: FlowTaste?
            var blends: [FlowBlend]?, ways: [FlowRecipe]?
            var effects: Bool
            var rateA: Double, rateB: Double
            var plainIn: TimeInterval

            /// The same songs with what is picked for them, and what is known around its places.
            func with(_ picked: TransitionChoice, _ around: (a: FlowPlace, b: FlowPlace)) -> Asked {
                var asked = self
                asked.choice = picked.fitted(edges)
                asked.a.place = asked.choice.outAt == nil ? nil : around.a.info.place
                asked.b.place = asked.choice.inAt == nil ? nil : around.b.info.place
                asked.choice.version = nil
                return asked
            }
        }

        struct Answer {
            var plan: FlowPlan?
            var variants: [FlowPlan] = []
            /// The most beats that fit there.
            var most = 1
            /// The length Flow picks for these songs, also while another one is picked.
            var automatic: FlowPlan?
        }

        private var asked: Asked?
        private var answer = Answer()
        /// What was known around the places when a finger took hold: nothing changes under it.
        var around: (out: Int?, into: Int?, a: FlowPlace, b: FlowPlace)?

        func plans(_ new: Asked) -> Answer {
            if new != asked {
                answer = Self.make(new)
                asked = new
            }
            return answer
        }

        static func make(_ q: Asked) -> Answer {
            func plan(_ choice: TransitionChoice, varied: Bool) -> FlowPlan? {
                FlowPlanner.plan(a: q.a, b: q.b, aEnd: q.edges.endA, choice: choice, effects: q.effects, rateA: q.rateA, rateB: q.rateB,
                                 recent: varied ? q.ways : nil, taste: q.taste, recentBlends: varied ? q.blends : nil, edges: q.edges)
                    // No beat to time it by: a plain fade over the last seconds, as in playback.
                    ?? FlowPlanner.fallbackFade(aEnd: q.edges.endA, earliest: 0, inStart: q.choice.inAt.map { Double($0) / 1000 } ?? q.plainIn, rateA: q.rateA, rateB: q.rateB,
                                                choice: choice, a: q.a, b: q.b)
            }
            var answer = Answer()
            answer.variants = q.taste.map {
                FlowPlanner.variants(a: q.a, b: q.b, aEnd: q.edges.endA, choice: q.choice, effects: q.effects, rateA: q.rateA, rateB: q.rateB, taste: $0,
                                     edges: q.edges)
            } ?? []
            // A way just picked is its variant; the one that is kept, or none, is asked for as playback asks.
            if q.taste != nil, let way = q.choice.blend, way != q.saved, let variant = answer.variants.first(where: { $0.score?.blend == way }) {
                answer.plan = variant
            } else {
                answer.plan = plan(q.choice, varied: true)
            }
            guard answer.plan != nil else { return answer }
            var other = q.choice
            other.beats = TransitionChoice.mostBeats
            let gridA = q.choice.outAt == nil ? q.a.tail : q.a.place
            // (a fade over half seconds at the song's end isn't cut to what was measured, it just isn't made)
            answer.most = gridA?.isTrusted != true && !q.choice.hasPlace ? max(1, min(TransitionChoice.mostBeats, Int((q.edges.endA - 1) * 2)))
                : plan(other, varied: false)?.beats ?? 1
            other.beats = TransitionChoice.automaticBeats
            answer.automatic = q.choice.isAutomaticLength ? answer.plan : plan(other, varied: false)
            return answer
        }
    }

    private var currentPlan: FlowPlan? { plans?.plan }
    private var variants: [FlowPlan] { plans?.variants ?? [] }

    /// Where the two songs start and end as they play now. Nil: not measured yet, or it isn't known how long the first one is.
    private var edges: FlowEdges? {
        guard let infos else { return nil }
        // (Not the end of a file that holds the song several times.)
        let whole = min(infos.a.length ?? a.duration ?? 0, LoopedUploads.shared.pass(of: FlowLab.shared.audioID(of: a)) ?? .infinity)
        guard whole > 0 else { return nil }
        // (Skip Silence: where its long quiet ending starts, as in playback.)
        let silence = model.playback.settings.skipSilence ? SilenceAnalyzer.shared.cached(for: a, audioID: FlowLab.shared.audioID(of: a)) : nil
        let trimA = model.player.trim(of: a).fitted(to: whole), lengthB = infos.b.length ?? b.duration, trimB = model.player.trim(of: b).fitted(to: lengthB)
        let pass = LoopedUploads.shared.pass(of: FlowLab.shared.audioID(of: b)) ?? .infinity
        func end(_ whole: TimeInterval) -> TimeInterval { trimA.end ?? min(whole, silence?.endTime(duration: whole) ?? whole) }
        let moved = FlowLab.shared.movedLength(of: a, real: whole)
        return FlowEdges(startA: trimA.start ?? 0, endA: end(whole), startB: trimB.start ?? 0,
                         endB: lengthB.map { trimB.end ?? min($0, pass) }, repeats: RepeatTransition.isRepeat(a.id, b.id), movedFrom: moved.map(end))
    }

    /// Where the next song starts without a beat to come in on, as in playback (its own start; Skip Silence: its first sound).
    private func plainIn(_ length: TimeInterval?) -> TimeInterval {
        if let start = model.player.trim(of: b).fitted(to: length).start { return start }
        return model.playback.settings.skipSilence ? SilenceAnalyzer.shared.cached(for: b, audioID: FlowLab.shared.audioID(of: b))?.introSkip ?? 0 : 0
    }

    private var plans: PlanMemory.Answer? { asked.map(planned.plans) }

    private var asked: PlanMemory.Asked? {
        guard let infos, let edges, let around else { return nil }
        let current = draft.current
        let gently = version == .experimental, lab = FlowLab.shared
        // Left to Flow as it is: only then it varies its ways (`FlowVariety`).
        let varies = current.style == .auto && current.mix == nil && !draft.isMoved && current.isAutomaticLength
        // (With Reduce Vocals, or a stream that can't have filters, only the volumes move, as in playback. Flow Classic's
        // parts are drawn as they are picked, as ever.)
        let effects = !gently || (VocalReduction.shared.amount == 0 && !lab.untappable.contains(a.id) && !lab.untappable.contains(b.id))
        return PlanMemory.Asked(a: infos.a, b: infos.b, edges: edges, choice: current, saved: gently ? saved?.blend : nil,
                                taste: gently ? model.playback.settings.flowTaste : nil, blends: gently && varies ? recent.blends : nil,
                                ways: !gently && varies ? recent.ways : nil,
                                effects: effects, rateA: rates.a, rateB: rates.b, plainIn: plainIn(infos.b.length ?? b.duration)).with(current, around)
    }

    /// Opens with what the two songs would play with now.
    private func open() {
        let settings = model.playback.settings
        let own = settings.transition(from: songA, to: songB)
        let pickedBefore = own ?? settings.transition(after: songA)?.withoutPlaces()
        let start = pickedBefore ?? settings.defaultTransition
        // (A style or parts someone picked play as Flow Classic has them, whichever Flow is on.)
        let gently = settings.taste(for: start) != nil && start.style == .auto && start.mix == nil
        // (Which Flow it is stands on its own in there.)
        draft = TransitionDraft(version: gently ? .experimental : .classic,
                                classic: gently && (pickedBefore == nil || start.version == .experimental) ? settings.flowDefault : start,
                                gentle: gently ? start : TransitionChoice())
        // What was kept before there were two plays as the one that is on.
        saved = own.map { own in
            var own = own
            own.version = version
            if version == .classic { own.blend = nil }
            return own
        }
        isOpen = true
        let repeating = RepeatTransition.isRepeat(a.id, b.id)
        recent = (FlowVariety.shared.blends(for: start, repeating: repeating), FlowVariety.shared.recent(for: start, repeating: repeating))
        // It is playing right now: what it was picked from, not what comes after it.
        if let mark = FlowMarker.shared.mark, mark.begun, mark.trackID == a.id, mark.nextID == b.id {
            if mark.blend != nil { recent.blends = recent.blends?.dropLast() } else if mark.recipe != nil { recent.ways = recent.ways?.dropLast() }
        }
    }

    private func load() async {
        let lab = FlowLab.shared
        // (Covered by another page meanwhile: its songs are opened again, the beats are known.)
        if measured == nil {
            async let ia = lab.measure(a, model: model)
            async let ib = lab.measure(b, model: model)
            let (foundA, foundB) = await (ia, ib)
            guard !Task.isCancelled else { return }
            // What can't be measured goes by time, as long as it is known how long the songs are.
            take(foundA ?? FlowInfo(intro: nil, tail: nil, lead: 0, length: a.duration),
                 foundB ?? FlowInfo(intro: nil, tail: nil, lead: plainIn(b.duration), length: b.duration))
            loading = false
        }
        async let wa: Void = lab.openForEditor(a, model: model)
        async let wb: Void = lab.openForEditor(b, model: model)
        _ = await (wa, wb)
        // Fetched for the picture, the songs told how long they really are: from now on it is planned with the end the player
        // will find.
        if let (beforeA, beforeB) = measured {
            let (sizedA, sizedB) = (FlowAnalyzer.shared.sized(beforeA, id: lab.audioID(of: a)), FlowAnalyzer.shared.sized(beforeB, id: lab.audioID(of: b)))
            if sizedA.length != beforeA.length || sizedB.length != beforeB.length { take(sizedA, sizedB) }
        }
        known += 1
    }

    /// The two songs as they were measured, and as a transition is planned with them: as in playback up to the first song's own
    /// end, from the next one's own start.
    private func take(_ foundA: FlowInfo, _ foundB: FlowInfo) {
        let pass = LoopedUploads.shared.pass(of: FlowLab.shared.audioID(of: a))
        var ownA = foundA.ending(at: model.player.trim(of: a).fitted(to: foundA.length ?? a.duration).end ?? pass)
        var ownB = foundB.starting(at: model.player.trim(of: b).fitted(to: foundB.length ?? b.duration).start)
        // Two voices are kept apart, when the lyrics are here.
        ownA.sung = SungLine.of(model.cachedLyrics(a) ?? nil)
        ownB.sung = SungLine.of(model.cachedLyrics(b) ?? nil)
        measured = (foundA, foundB)
        infos = (ownA, ownB)
    }

    /// The rest of the waveforms, from files only: piece by piece, those next to the places first, while no beat is waited for.
    private struct Filling: Equatable { var a: Bool, b: Bool, waits: Bool }

    private var waitsToFill: Bool { isMeasuring || currentPlan == nil }
    private func hasFile(_ track: Track) -> Bool { FlowLab.shared.stream(of: track)?.url.isFileURL == true }

    private func fillWaves() async {
        guard !waitsToFill else { return }
        var more = (a: true, b: true)
        while more.a || more.b {
            if more.a { more.a = await next(true) }
            if more.b { more.b = await next(false) }
        }

        func next(_ leaving: Bool) async -> Bool {
            let track = leaving ? a : b, lab = FlowLab.shared
            guard !Task.isCancelled, let plan = currentPlan, let stream = lab.stream(of: track),
                  let length = (leaving ? measured?.a.length : measured?.b.length) ?? stream.duration ?? track.duration,
                  await FlowAnalyzer.shared.nextWave(of: lab.audioID(of: track), stream: stream, length: length, near: leaving ? plan.outStart : plan.inStart) != nil
            else { return false }
            known += 1
            return !Task.isCancelled
        }
    }

    // MARK: Hearing it

    private func togglePreview(_ plan: FlowPlan) {
        let lab = FlowLab.shared
        restart?.cancel()
        // Stopped: until the next change.
        if lab.isPreviewing || previewDue { previewDue = false; lab.stopPreview(model: model); return }
        playAgain(plan)
    }

    /// From the start of the preview, with the songs already found.
    private func playAgain(_ plan: FlowPlan) {
        restart?.cancel()
        previewDue = false
        previewFailed = false
        FlowLab.shared.startPreview(plan, a: a, b: b, model: model) {
            previewFailed = true
            FlowLab.shared.forgetStreams()
        }
    }

    /// The next best way after the one that is shown; after the last one the best again.
    private func nextVariant(after plan: FlowPlan, of ways: [FlowPlan]) {
        guard ways.count > 1 else { return }
        let shown = ways.firstIndex { $0.score?.blend == plan.score?.blend } ?? -1
        change { draft.blend(ways[(shown + 1) % ways.count].score?.blend, shown: plan) }
    }

    /// After every change: it is heard from its start as it now is, whether something played or not. In a group that plays in
    /// sync only while a preview plays already: each would hold up everybody's music. Where the songs couldn't be played, only
    /// the button tries again (each try asks the services).
    private func changedPreview() {
        guard !previewFailed, FlowLab.shared.isPreviewing || !model.player.isInSync else { return }
        previewDue = true
        restartPreview()
    }

    /// Once the change has settled, so that dragging a point or a held button doesn't start it at every step. What ends a wait
    /// asks for it again.
    private func restartPreview() {
        restart?.cancel()
        guard previewDue, !isHeld, !isMeasuring else { return }
        restart = Task {
            try? await Task.sleep(for: .milliseconds(350))
            guard !Task.isCancelled, previewDue, !isHeld, !isMeasuring, let plan = currentPlan else { return }
            playAgain(plan)
        }
    }

    // MARK: Places

    /// A song dragged in its overview.
    private struct Moving {
        /// What was shown when it was taken, and what is shown now.
        var taken: FlowPlan, shown: FlowPlan
        var leaving: Bool
    }

    private var isHeld: Bool { moving != nil || holdsDeck }

    /// One of the two songs, as its beats are looked up around a place in it.
    private struct Side {
        let track: Track, leaving: Bool
        let info: FlowInfo, audio: String
        var stream: PlayableStream?

        /// `place`: ms, if one holds.
        @MainActor func at(_ place: Int?) -> FlowPlace {
            FlowAnalyzer.shared.at(info, audioID: audio, place: place.map { Double($0) / 1000 }, leaving: leaving, length: info.length ?? track.duration, stream: stream)
        }
    }

    private func side(_ leaving: Bool, _ info: FlowInfo) -> Side {
        let track = leaving ? a : b, lab = FlowLab.shared
        return Side(track: track, leaving: leaving, info: info, audio: lab.audioID(of: track), stream: lab.stream(of: track))
    }

    /// What is known of the songs around the places that count.
    private var around: (a: FlowPlace, b: FlowPlace)? {
        guard let measured, let edges else { return nil }
        // (asked anew when more came to be known)
        _ = known
        let held = draft.current.fitted(edges)
        if isHeld, let kept = planned.around, kept.out == held.outAt, kept.into == held.inAt { return (kept.a, kept.b) }
        let found = (a: side(true, measured.a).at(held.outAt), b: side(false, measured.b).at(held.inAt))
        planned.around = (held.outAt, held.inAt, found.a, found.b)
        return found
    }

    /// The beat of the ending song where it is left, or of the next one where it comes in.
    private func grid(_ leaving: Bool) -> BeatGrid? {
        guard let edges, let infos else { return nil }
        let held = draft.current.fitted(edges)
        return leaving ? (held.outAt == nil ? infos.a.tail : around?.a.info.place) : (held.inAt == nil ? infos.b.intro : around?.b.info.place)
    }

    /// No beat where the first song is left: its plan counts half seconds.
    private var hasNoBeat: Bool { grid(true)?.isTrusted != true }

    /// The plan shown knows the beats it goes by, or that there are none.
    private var isSure: Bool { around.map { $0.a.isSettled && $0.b.isSettled } ?? false }

    /// The piece of a song still to be measured for the place in it.
    private struct Missing: Equatable { var audio: String, start: TimeInterval }

    private func missing(_ leaving: Bool) -> Missing? {
        guard let around else { return nil }
        let place = leaving ? around.a : around.b, track = leaving ? a : b
        // Not where there is nothing it can be had from.
        guard !place.isSettled, let start = place.stretch, FlowLab.shared.stream(of: track) != nil else { return nil }
        return Missing(audio: FlowLab.shared.audioID(of: track), start: start)
    }

    private var isMeasuring: Bool { missing(true) != nil || missing(false) != nil }

    private func measurePlace(_ leaving: Bool) async {
        guard let missing = missing(leaving), let stream = FlowLab.shared.stream(of: leaving ? a : b) else { return }
        // Several moves in a row ask for the last one only.
        try? await Task.sleep(for: .milliseconds(250))
        guard !Task.isCancelled else { return }
        await FlowAnalyzer.shared.stretch(missing.audio, stream: stream, start: missing.start)
        // (Drawn in the moment between, the page asks for nothing any more and ends this: it was measured all the same.)
        guard !Task.isCancelled || self.missing(leaving) == nil else { return }
        if isHeld { measuredMeanwhile = true } else { placesMeasured() }
    }

    /// The beat around a place is known now, or known not to be had: what was let go in the overview goes on to the bar there.
    private func placesMeasured() {
        measuredMeanwhile = false
        known += 1
        for leaving in [true, false] {
            guard let letGo = leaving ? toBar.a : toBar.b, let around, (leaving ? around.a : around.b).isSettled else { continue }
            if leaving { toBar.a = nil } else { toBar.b = nil }
            guard (leaving ? draft.current.outAt : draft.current.inAt) == letGo, let plan = currentPlan, let edges else { continue }
            let from = leaving ? plan.outStart : plan.inStart
            draft.place(plan, edges, leaving: leaving, at: TransitionPlaces.atBar(letGo, grid: grid(leaving)), sure: false)
            glides(leaving, from: from)
        }
        // It went by time, or waited for this.
        if FlowLab.shared.isPreviewing { previewDue = true }
        restartPreview()
    }

    /// Saved before the beat at a new place was known: what was saved is written once more when it is
    /// (`TransitionDraft.finished`), unless it was changed since. The page is gone by then, so all of it is taken along now.
    private func finishLater(_ kept: TransitionChoice) {
        // (Known a moment ago, a place may still have to go to its bar.)
        guard edited, !isSure || toBar.a != nil || toBar.b != nil, let measured, let edges, let asked, draft.current.fitted(edges).hasPlace else { return }
        let draft = draft, toBar = toBar, sides = Sides(side(true, measured.a), side(false, measured.b))
        let (songA, songB, model) = (songA, songB, model)
        let titles = "\(a.title) → \(b.title)"
        func around(_ choice: TransitionChoice) -> (a: FlowPlace, b: FlowPlace) {
            let held = choice.fitted(edges)
            return (sides.a.at(held.outAt), sides.b.at(held.inAt))
        }
        Task {
            let whole = await draft.finished(toBar: toBar, edges, around: around) {
                PlanMemory.make(asked.with($0.current, around($0.current))).plan
            } measure: { pieces in
                // (Together with the page, which gives them up as it closes.)
                async let a: Void = sides.measure(true, pieces.first { $0.leaving }?.start, model)
                async let b: Void = sides.measure(false, pieces.first { !$0.leaving }?.start, model)
                _ = await (a, b)
            }
            let settings = model.playback.settings
            guard let whole, whole != kept, settings.transition(from: songA, to: songB) == kept else { return }
            settings.setTransition(whole, from: songA, to: songB)
            diag("flow", "the saved transition for \(titles) goes on to its bars: \(whole.beats) beats, \(whole.outAt ?? -1) > \(whole.inAt ?? -1) ms")
        }
    }

    /// Both songs, after the page is gone.
    @MainActor
    private final class Sides {
        var a: Side, b: Side

        init(_ a: Side, _ b: Side) { (self.a, self.b) = (a, b) }

        func measure(_ leaving: Bool, _ start: TimeInterval?, _ model: AppModel) async {
            guard let start else { return }
            var side = leaving ? a : b
            if side.stream == nil {
                side.stream = await FlowLab.shared.laterStream(of: side.track, audioID: side.audio, model: model)
                if leaving { a = side } else { b = side }
            }
            guard let stream = side.stream else { return }
            await FlowAnalyzer.shared.stretch(side.audio, stream: stream, start: start)
        }
    }

    /// What waited for the finger to be lifted.
    private func letGoOfAll() {
        if measuredMeanwhile { placesMeasured() } else { restartPreview() }
    }

    /// Where a song may be moved to (ms) while the other one stays.
    private func range(_ leaving: Bool) -> ClosedRange<Int>? {
        guard let edges, let plan = moving?.taken ?? currentPlan else { return nil }
        return draft.current.fitted(edges).pinned(plan).range(edges, leaving: leaving)
    }

    /// One song to a place in it (ms); the other one stays. `toBar`: on to the bar nearest to it.
    private func move(_ leaving: Bool, to place: Int, toBar snaps: Bool = false) {
        guard let edges, let plan = currentPlan else { return }
        let shown = moving?.shown ?? plan, sure = isSure
        var next = draft, waits: Int?
        next.place(plan, edges, leaving: leaving, at: place, sure: sure)
        if snaps, let measured {
            let there = (leaving ? next.current.outAt : next.current.inAt) ?? place
            let around = side(leaving, leaving ? measured.a : measured.b).at(there)
            if around.isSettled {
                next = draft
                next.place(plan, edges, leaving: leaving, at: TransitionPlaces.atBar(there, grid: around.info.place), sure: sure)
            } else {
                waits = there
            }
        }
        if leaving { toBar.a = waits } else { toBar.b = waits }
        // The deck draws it where it was let go already, and glides from there.
        moving = nil
        draft = next
        glides(leaving, from: leaving ? shown.outStart : shown.inStart)
    }

    /// Some steps later (negative: earlier). A step by beats keeps what the song is off its beat.
    private func move(_ leaving: Bool, by step: PlaceStep, _ count: Int) {
        guard let plan = currentPlan else { return }
        move(leaving, to: TransitionPlaces.moved(TransitionPlaces.ms(leaving ? plan.outStart : plan.inStart), grid: grid(leaving), step: step, count: count,
                                                 rate: leaving ? rates.a : rates.b))
    }

    /// The song comes to where it is drawn now from where it was a moment ago.
    private func glides(_ leaving: Bool, from before: TimeInterval) {
        guard !reduceMotion, let plan = currentPlan else { return }
        let by = (leaving ? plan.outStart : plan.inStart) - before
        // (further than the deck shows, there is nothing to follow)
        guard abs(by) > 0.0005, abs(by) < 2 * TransitionDeck.margin(plan) + plan.length else { return }
        if leaving { glide.a = by } else { glide.b = by }
        Task {
            // Drawn there once, then on its way.
            try? await Task.sleep(for: .milliseconds(20))
            withAnimation(.spring(response: 0.3, dampingFraction: 0.85)) { glide = (0, 0) }
        }
    }

    private func dragged(_ leaving: Bool, to seconds: TimeInterval) {
        guard let plan = moving?.taken ?? currentPlan, let range = range(leaving) else { return }
        let place = Double(max(range.lowerBound, min(range.upperBound, TransitionPlaces.ms(seconds)))) / 1000
        var shown = plan
        if leaving {
            shown.outStart = place
            shown.outEnd = place + plan.length
        } else {
            shown.inStart = place
        }
        moving = Moving(taken: plan, shown: shown, leaving: leaving)
    }

    private func released(_ leaving: Bool, _ letGo: Bool) {
        guard let moving else { return }
        guard letGo else { self.moving = nil; return }
        move(leaving, to: TransitionPlaces.ms(leaving ? moving.shown.outStart : moving.shown.inStart), toBar: true)
    }

    private func resetPlaces() {
        toBar = (nil, nil)
        change { draft.reset() }
    }

    /// How long they play together, counted from what plays: where less fits than was picked, minus is heard at once.
    private func lengthen(by beats: Int) {
        guard let plans, let plan = plans.plan, plan.style != .cut, takesLength else { return }
        setLength(plan.beats + beats)
    }

    /// Another length would be heard. (Flow Classic's parts are shown as they are picked, its echo too.)
    private var takesLength: Bool { edges.map { draft.current.fitted($0).takesLength(infos?.a.tail, effects: true) } ?? true }

    private func setLength(_ beats: Int) {
        guard let plans, let plan = plans.plan else { return }
        change { draft.beats(beats <= TransitionChoice.automaticBeats ? TransitionChoice.automaticBeats : max(1, min(plans.most, beats)), shown: plan) }
    }

    // MARK: The songs and the rows under them

    private func overview(_ plan: FlowPlan, leaving: Bool) -> some View {
        let track = leaving ? a : b, audio = FlowLab.shared.audioID(of: track)
        // What the deck shows beside the box, in the song's own time.
        let beside = TransitionDeck.margin(plan), pace = plan.rate / rates.a
        let edges = edges, length = max(1, (leaving ? infos?.a.length : infos?.b.length) ?? track.duration ?? plan.inStart + 60)
        let own = leaving ? (edges?.startA ?? 0, edges?.endA ?? length) : (edges?.startB ?? 0, edges?.endB ?? length)
        let window = leaving ? (plan.outStart - beside, plan.outEnd + beside)
            : (plan.inStart - beside * pace, plan.inStart + (plan.length + beside) * pace)
        let piece = leaving ? (plan.outStart, plan.outEnd) : (plan.inStart, plan.inStart + plan.length * pace)
        _ = known
        return SongOverview(title: title(leaving), wave: FlowAnalyzer.shared.wave(of: audio), colors: leaving ? TransitionDeck.colorsA : TransitionDeck.colorsB,
                            length: length, own: own.0...max(own.0, own.1), window: window.0...max(window.0, window.1), piece: piece.0...max(piece.0, piece.1),
                            place: leaving ? plan.outStart : plan.inStart, isEnabled: !holdsDeck && (moving.map { $0.leaving == leaving } ?? true)) {
            dragged(leaving, to: $0)
        } released: {
            released(leaving, $0)
        } step: {
            move(leaving, by: step, $0)
        }
    }

    private func deck(_ plan: FlowPlan) -> some View {
        let lab = FlowLab.shared, plans = plans
        _ = known
        return TransitionDeck(plan: plan, waveA: FlowAnalyzer.shared.wave(of: lab.audioID(of: a)), waveB: FlowAnalyzer.shared.wave(of: lab.audioID(of: b)),
                              gridA: grid(true), gridB: grid(false), lengthA: infos?.a.length ?? a.duration, lengthB: infos?.b.length ?? b.duration,
                              choice: draft.current, layer: tab == .sound ? part : .volume, points: drawn, opened: isDrawing ? 1 : 0, isMeasuring: isMeasuring, preview: lab.preview,
                              rates: rates, most: plans?.most ?? 1, glide: glide, isHeld: $holdsDeck, range: range,
                              move: { move($0, by: .beat, $1) }, hasLength: takesLength && plan.style != .cut, lengthen: setLength, draw: { draft.mix($0, shown: currentPlan) })
    }

    private func title(_ leaving: Bool) -> String {
        leaving ? String(localized: "Ending song", bundle: .app) : String(localized: "Next song", bundle: .app)
    }

    // MARK: Position

    /// Both whole songs, and one table: how long they play together, where each one is, and how fast the next one plays there. For
    /// both Flows. Without a plan the stage says why there is nothing to place.
    @ViewBuilder
    private func position(_ plan: FlowPlan?) -> some View {
        if let plan {
            VStack(spacing: EditorGrid.group) {
                // (As far apart as the rows: the strips are lower than what there is to touch.)
                VStack(spacing: EditorGrid.row - 6) {
                    overview(plan, leaving: true)
                    overview(plan, leaving: false)
                }
                VStack(spacing: EditorGrid.row) {
                    line(Text("Step in beats").foregroundStyle(.secondaryText)) {
                        Segments(label: "Step in beats", values: PlaceStep.allCases, selected: step) { Text(verbatim: Self.sign($0)) } name: { Self.name($0) } pick: { step = $0 }
                    }
                    // One shape for all rows: the widest one says which.
                    ViewThatFits(in: .horizontal) {
                        rows(plan, .line)
                        rows(plan, .named)
                        rows(plan, .stacked)
                    }
                }
            }
        }
    }

    /// How the table's rows stand: each in one line; the name above its value, where that is too narrow for the words or the text too
    /// large; and at last the buttons below both.
    private enum RowShape { case line, named, stacked }

    private func rows(_ plan: FlowPlan, _ shape: RowShape) -> some View {
        VStack(spacing: EditorGrid.row) {
            lengthRow(plan, shape)
            placeRow(plan, shape, leaving: true)
            placeRow(plan, shape, leaving: false)
            tempoRow(plan, shape)
        }
    }

    /// The next song's tempo in the transition, as the row shows it and steps through it.
    private func tempo(_ plan: FlowPlan?) -> TempoRow? {
        asked.map { TempoRow($0.choice, shown: plan, a: $0.a, b: $0.b, rateA: $0.rateA, rateB: $0.rateB) }
    }

    /// The next song's tempo as it is heard in the transition, and its own one where that is another. By the beat where it comes in,
    /// else by the one known of the song (its end's), bent as much.
    private func heardNext(_ plan: FlowPlan?) -> (bpm: Double?, from: Double?) {
        let row = tempo(plan)
        if let row, row.own != nil { return (row.value, row.from) }
        guard let own = FlowLab.shared.bpm(b).map({ $0 * rates.b }) else { return (nil, nil) }
        let shown = (own * 10).rounded() / 10, heard = (own * (row?.rate ?? 1) * 10).rounded() / 10
        return (heard, heard == shown ? nil : shown)
    }

    private func setTempo(_ pick: TempoPick) { change { draft.tempo(pick, shown: currentPlan) } }

    private func stepTempo(up: Bool) {
        if let tempo = tempo(currentPlan) { setTempo(tempo.step(up: up)) }
    }

    /// How fast the next song plays in the transition: its beat, or by how much it is bent where none is known.
    @ViewBuilder
    private func tempoRow(_ plan: FlowPlan, _ shape: RowShape) -> some View {
        if let tempo = tempo(plan) {
            let fast = tempo.isPercent
                ? Text(verbatim: tempo.value.formatted(.number.precision(.fractionLength(0...1)).sign(strategy: .always(includingZero: false)).locale(AppLanguage.locale)) + " %")
                : Text("\(SmartText.number(tempo.value)) BPM")
            let how: Text? = switch tempo.mode {
            case .automatic: Text("Automatic")
            case .match: Text("Match the Beat")
            case .own: Text("Own Tempo")
            case .set: nil
            }
            let said = how.map { Text("\($0) · \(fast)") } ?? fast
            // (Automatic says so beside it.)
            let longest = Text("\(Text("Automatic")) · \(tempo.isPercent ? Text(verbatim: "+00 %") : Text("\(SmartText.number(188)) BPM"))")
            // Held down, minus and plus stop where the beats meet and at the song's own tempo: from there on with a new press.
            let stops = {
                let mode = self.tempo(currentPlan)?.mode
                return mode == .match || mode == .own
            }
            row(shape, Text("Tempo"), Menu {
                option(Text("Automatic"), isOn: tempo.mode == .automatic) { setTempo(.automatic) }
                option(Text("Match the Beat"), isOn: tempo.mode == .match) { setTempo(.onBeat) }.disabled(tempo.match == nil)
                option(Text("Own Tempo"), isOn: tempo.mode == .own) { setTempo(.own) }
            } label: {
                value(tempo.mode == .automatic ? said : fast, longest: longest, opens: true).touchable()
            }
            .buttonStyle(.plain)
            .disabled(!tempo.canChange)
            .accessibilityLabel(Text("Tempo"))
            .accessibilityValue(said)
            .accessibilityAdjustableAction { direction in
                switch direction {
                case .increment: stepTempo(up: true)
                case .decrement: stepTempo(up: false)
                @unknown default: break
                }
            }) {
                NudgeButton(symbol: "minus", name: "\(String(localized: "Tempo", bundle: .app)): \(String(localized: "Slower", bundle: .app))") { stepTempo(up: false) } stops: { stops() }
                    .disabled(!tempo.canLower)
                NudgeButton(symbol: "plus", name: "\(String(localized: "Tempo", bundle: .app)): \(String(localized: "Faster", bundle: .app))") { stepTempo(up: true) } stops: { stops() }
                    .disabled(!tempo.canRaise)
            }
        }
    }

    /// A row of the table: what it is, its value, and minus and plus at the right edge.
    private func row(_ shape: RowShape, _ name: Text, _ value: some View, @ViewBuilder _ buttons: () -> some View) -> some View {
        let name = name.font(.subheadline).accessibilityHidden(true), buttons = HStack(spacing: 8) { buttons() }
        return Group {
            switch shape {
            case .line:
                HStack(spacing: EditorGrid.row) {
                    HStack(spacing: 8) { name.lineLimit(1).fixedSize(); value.lineLimit(1) }
                    buttons
                }
            case .named:
                VStack(alignment: .leading, spacing: 0) {
                    name.lineLimit(1)
                    HStack(spacing: EditorGrid.row) { value.lineLimit(1); buttons }
                }
            case .stacked:
                VStack(alignment: .leading, spacing: 4) {
                    name
                    value
                    buttons.frame(maxWidth: .infinity, alignment: .trailing)
                }
            }
        }
        .frame(maxWidth: .infinity, minHeight: EditorGrid.control, alignment: .leading)
    }

    /// Its value, ending on one edge in every row; `opens`: a tap on it opens a menu, whose sign has its room in every row (`waits`: a
    /// spinner stands there). `longest`: the most there could be to read, which the row is laid out for: it keeps its shape, and minus
    /// and plus stay under the finger, whatever is picked. (A little too narrow, the value is drawn smaller.)
    private func value(_ text: Text, longest: Text, opens: Bool = false, waits: Bool = false) -> some View {
        HStack(spacing: 6) {
            longest.font(.footnote.weight(.medium)).monospacedDigit().hidden()
                .frame(maxWidth: .infinity, minHeight: EditorGrid.control, alignment: .trailing)
                .overlay(alignment: .trailing) { text.font(.subheadline.weight(.medium)).monospacedDigit().multilineTextAlignment(.trailing).minimumScaleFactor(0.5) }
            Image(systemName: "chevron.up.chevron.down").font(.caption2.weight(.semibold)).foregroundStyle(.secondaryText).opacity(opens ? 1 : 0)
                .overlay { if waits { ProgressView().controlSize(.mini) } }
        }
    }

    /// Whether the songs go by time where they were moved to; nil: not known yet, or a finger still moves them.
    private var isWithoutBeat: Bool? {
        guard let edges, isSure, !isMeasuring, !isHeld else { return nil }
        let held = draft.current.fitted(edges)
        return held.outAt != nil && grid(true)?.isTrusted != true || held.inAt != nil && grid(false)?.isTrusted != true
    }

    private func lengthRow(_ plan: FlowPlan, _ shape: RowShape) -> some View {
        let isCut = plan.style == .cut, isFixed = isCut || !takesLength, isAutomatic = draft.current.isAutomaticLength, noBeat = hasNoBeat
        // What plays, also where less fits than was picked. (How many seconds the beats take stands over the box.)
        let long = noBeat ? Text("\(String(format: "%.1f", plan.length / rates.a)) s") : Text("\(plan.beats) beats")
        let shown = isCut ? Text("Automatic") : isAutomatic ? Text("\(Text("Automatic")) · \(long)") : long
        let longest = Text("\(Text("Automatic")) · \(noBeat ? Text("\(String(format: "%.1f", 16.0)) s") : Text("\(TransitionChoice.mostBeats) beats"))")
        return row(shape, Text("Length"), Menu {
            lengthOption(TransitionChoice.automaticBeats, plan, noBeat: noBeat)
            ForEach(Self.lengths, id: \.self) { lengthOption($0, plan, noBeat: noBeat).disabled($0 > most && $0 != draft.current.beats) }
        } label: {
            value(shown, longest: longest, opens: true).touchable()
        }
        .buttonStyle(.plain)
        .disabled(!takesLength)
        .accessibilityLabel(Text("Length"))
        .accessibilityValue(Self.lengthLine(draft.current, plan: plan, noBeat: noBeat, rateA: rates.a))) {
            NudgeButton(symbol: "minus", name: String(localized: "Shorter", bundle: .app)) { lengthen(by: -1) }.disabled(isFixed || plan.beats <= 1)
            NudgeButton(symbol: "plus", name: String(localized: "Longer", bundle: .app)) { lengthen(by: 1) }.disabled(isFixed || plan.beats >= most)
        }
    }

    private var most: Int { plans?.most ?? 1 }

    /// The lengths in the menu; any other one goes by minus and plus.
    private static let lengths = [4, 8, 12, 16, 20, 24, 28, 32]

    private func lengthOption(_ beats: Int, _ plan: FlowPlan, noBeat: Bool) -> some View {
        let isAutomatic = beats == TransitionChoice.automaticBeats, automatic = plans?.automatic
        let on = isAutomatic ? draft.current.isAutomaticLength : draft.current.beats == beats
        let seconds = String(format: "%.1f", Double(beats) * plan.beat / rates.a)
        return option(isAutomatic ? Self.lengthLine(TransitionChoice(), plan: automatic?.style == .cut ? nil : automatic, noBeat: noBeat, rateA: rates.a)
            : noBeat ? Text("\(seconds) s") : Text("\(beats) beats · \(seconds) s"), isOn: on) { setLength(beats) }
    }

    /// A line of a value's menu, the one in use checked.
    private func option(_ title: Text, isOn: Bool, _ act: @escaping () -> Void) -> some View {
        Button(action: act) {
            if isOn { Label { title } icon: { Image(systemName: "checkmark") } } else { title }
        }
    }

    private static func sign(_ step: PlaceStep) -> String {
        switch step {
        case .bar: "4"
        case .beat: "1"
        case .quarter: "¼"
        case .fine: "10 ms"
        }
    }

    private static func name(_ step: PlaceStep) -> Text {
        switch step {
        case .bar: Text("\(4) beats")
        case .beat: Text("\(1) beats")
        case .quarter: Text("¼ beat")
        case .fine: Text(verbatim: "10 ms")
        }
    }

    /// Where one of the songs is left or comes in.
    private func placeRow(_ plan: FlowPlan, _ shape: RowShape, leaving: Bool) -> some View {
        let at = leaving ? plan.outStart : plan.inStart, range = range(leaving), place = TransitionPlaces.ms(at), waits = missing(leaving) != nil
        let length = (leaving ? infos?.a.length : infos?.b.length) ?? at
        return row(shape, Text(title(leaving)), value(Text(verbatim: Self.exact(at)), longest: Text(verbatim: Self.exact(max(at, length))), waits: waits)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text(title(leaving)))
        .accessibilityValue(waits ? Text("Measuring the beat…") : Text(verbatim: Self.exact(at)))) {
            NudgeButton(symbol: "minus", name: "\(title(leaving)): \(String(localized: "Earlier", bundle: .app))") { move(leaving, by: step, -1) }
                .disabled(range.map { place <= $0.lowerBound } ?? true)
            NudgeButton(symbol: "plus", name: "\(title(leaving)): \(String(localized: "Later", bundle: .app))") { move(leaving, by: step, 1) }
                .disabled(range.map { place >= $0.upperBound } ?? true)
        }
    }
}

/// The editor's one grid: where everything in the panel begins and ends, how far rows and groups are apart, and how high its small
/// controls are drawn (a finger has 44: `touchable`).
nonisolated private enum EditorGrid {
    static let edge: CGFloat = 18, row: CGFloat = 12, group: CGFloat = 20
    static let control: CGFloat = 36, chip: CGFloat = 44, corner: CGFloat = 10
    static let fill = Color.white.opacity(0.1)
}

private extension View {
    /// A finger's height to touch, without taking more room than is drawn.
    func touchable() -> some View {
        let more = (44 - EditorGrid.control) / 2
        return padding(.vertical, more).contentShape(.rect).padding(.vertical, -more)
    }
}

/// The editor's one segmented control: the tabs over the whole width, others as wide as their words.
private struct Segments<Value: Hashable>: View {
    let label: LocalizedStringKey
    let values: [Value]
    let selected: Value
    var isWide = false
    let title: (Value) -> Text
    /// As VoiceOver says it, where that isn't the title.
    var name: ((Value) -> Text)?
    /// The color of each, as in the deck.
    var dot: ((Value) -> Color)?
    let pick: (Value) -> Void

    var body: some View {
        ViewThatFits(in: .horizontal) {
            row(isWhole: true)
            // (Too narrow for the words, or the text too large: drawn smaller.)
            row(isWhole: false)
        }
        .padding(2)
        .background(Color.white.opacity(0.08), in: .rect(cornerRadius: EditorGrid.corner))
        .dynamicTypeSize(...DynamicTypeSize.accessibility1)
        .sensoryFeedback(.selection, trigger: selected)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(Text(label))
    }

    private func row(isWhole: Bool) -> some View {
        HStack(spacing: 0) {
            ForEach(values, id: \.self) { value in
                let on = value == selected
                Button { pick(value) } label: {
                    HStack(spacing: 6) {
                        if let dot { Circle().fill(dot(value)).frame(width: 7, height: 7) }
                        title(value).font(.subheadline.weight(.medium)).lineLimit(1).minimumScaleFactor(0.5).fixedSize(horizontal: isWhole, vertical: false)
                    }
                    .foregroundStyle(on ? Color.white : .secondaryText)
                    .padding(.horizontal, isWide ? 6 : 12)
                    .frame(maxWidth: isWide || !isWhole ? .infinity : nil, minHeight: EditorGrid.control - 4)
                    .background(Color.white.opacity(on ? 0.2 : 0), in: .rect(cornerRadius: EditorGrid.corner - 2))
                    .animation(.easeInOut(duration: 0.2), value: on)
                    .touchable()
                }
                .buttonStyle(.plain)
                .accessibilityLabel(name?(value) ?? title(value))
                .accessibilityAddTraits(on ? .isSelected : [])
            }
        }
    }
}

/// One of several ways to pick, or the way to one's own.
private struct Chip: View {
    static let edge: CGFloat = 10
    let title: Text
    var symbol: String?
    let isOn: Bool
    let act: () -> Void

    var body: some View {
        Button(action: act) {
            HStack(spacing: 8) {
                if let symbol { Image(systemName: symbol).font(.footnote.weight(.semibold)).frame(width: 18) }
                title.font(.subheadline.weight(.medium)).multilineTextAlignment(.leading).fixedSize(horizontal: false, vertical: true)
            }
            .padding(.horizontal, Self.edge)
            .padding(.vertical, 3)
            .frame(maxWidth: .infinity, minHeight: EditorGrid.chip, maxHeight: .infinity, alignment: .leading)
            .background(isOn ? Color.songless.opacity(0.16) : EditorGrid.fill, in: .rect(cornerRadius: EditorGrid.corner))
            .overlay { if isOn { RoundedRectangle(cornerRadius: EditorGrid.corner).strokeBorder(Color.songless, lineWidth: 1.5) } }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isOn ? .isSelected : [])
    }
}

/// Chips in two columns of one width, those in a row equally high; in one where the longest words wouldn't fit any more.
private struct ChipGrid<Content: View>: View {
    @ViewBuilder let content: Content
    /// About the longest word of a way in the three languages: none is broken.
    @ScaledMetric(relativeTo: .subheadline) private var word: CGFloat = 132

    var body: some View { ChipLayout(least: word + 2 * Chip.edge) { content } }
}

/// Stands at the end of the first row, whatever comes after it.
nonisolated private struct IsInCorner: LayoutValueKey { static let defaultValue = false }

private struct ChipLayout: Layout {
    /// How wide a column is at least.
    let least: CGFloat

    private func columns(_ all: CGFloat) -> Int { all >= 2 * least + EditorGrid.row ? 2 : 1 }
    private func width(_ all: CGFloat) -> CGFloat { max(0, columns(all) == 2 ? (all - EditorGrid.row) / 2 : all) }

    private func rows(_ all: CGFloat, _ subviews: Subviews) -> [(chips: [LayoutSubview], height: CGFloat)] {
        let count = columns(all), width = width(all)
        var chips = subviews.filter { !$0[IsInCorner.self] }
        if let corner = subviews.first(where: { $0[IsInCorner.self] }) { chips.insert(corner, at: min(count - 1, chips.count)) }
        return stride(from: 0, to: chips.count, by: count).map { first in
            let row = Array(chips[first..<min(first + count, chips.count)])
            return (row, row.map { $0.sizeThatFits(ProposedViewSize(width: width, height: nil)).height }.max() ?? 0)
        }
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let all = proposal.replacingUnspecifiedDimensions(by: CGSize(width: 340, height: 0)).width, rows = rows(all, subviews)
        return CGSize(width: all, height: rows.reduce(0) { $0 + $1.height } + CGFloat(max(0, rows.count - 1)) * EditorGrid.row)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        let width = width(bounds.width)
        var y = bounds.minY
        for row in rows(bounds.width, subviews) {
            for (column, chip) in row.chips.enumerated() {
                chip.place(at: CGPoint(x: bounds.minX + CGFloat(column) * (width + EditorGrid.row), y: y), anchor: .topLeading,
                           proposal: ProposedViewSize(width: width, height: row.height))
            }
            y += row.height + EditorGrid.row
        }
    }
}

/// A small button that steps: held down it goes on, and each step can be felt.
private struct NudgeButton: View {
    let symbol: String
    let name: String
    let act: () -> Void
    /// Asked after each step: held down, it goes no further until it is pressed anew.
    var stops: () -> Bool = { false }
    @State private var steps = 0
    @State private var isPressed = false
    @State private var isStopped = false
    @Environment(\.isEnabled) private var isEnabled

    var body: some View {
        Button {
            guard !isStopped else { return }
            steps += 1
            act()
            if isPressed, stops() { isStopped = true }
        } label: {
            Image(systemName: symbol).font(.system(size: 15, weight: .bold))
                .frame(width: 44, height: EditorGrid.control)
                .background(EditorGrid.fill, in: .rect(cornerRadius: EditorGrid.corner))
                .opacity(isEnabled ? 1 : 0.35)
                .touchable()
        }
        .buttonStyle(Pressed { pressed in
            isPressed = pressed
            guard !pressed, isStopped else { return }
            Task {
                // (A step that comes with the finger's lifting is still this press.)
                try? await Task.sleep(for: .milliseconds(100))
                isStopped = false
            }
        })
        .buttonRepeatBehavior(.enabled)
        .sensoryFeedback(.selection, trigger: steps)
        .accessibilityLabel(Text(verbatim: name))
    }

    /// As it is, and tells when a finger is on it.
    private struct Pressed: ButtonStyle {
        let changed: (Bool) -> Void

        func makeBody(configuration: Configuration) -> some View {
            configuration.label
                .opacity(configuration.isPressed ? 0.6 : 1)
                .onChange(of: configuration.isPressed) { _, pressed in changed(pressed) }
        }
    }
}

/// Tells once the page it lies in is really gone. SwiftUI's `onDisappear` also runs when another page only covers it.
private struct ClosedWatch: UIViewControllerRepresentable {
    let closed: () -> Void

    func makeUIViewController(context: Context) -> Watcher { Watcher(closed) }
    func updateUIViewController(_ watcher: Watcher, context: Context) {}
    /// Closed while something covered it.
    static func dismantleUIViewController(_ watcher: Watcher, coordinator: ()) { watcher.closed() }

    final class Watcher: UIViewController {
        let closed: () -> Void

        init(_ closed: @escaping () -> Void) {
            self.closed = closed
            super.init(nibName: nil, bundle: nil)
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) { fatalError() }

        override func loadView() {
            view = UIView()
            view.backgroundColor = .clear
            view.isUserInteractionEnabled = false
        }

        override func viewDidDisappear(_ animated: Bool) {
            super.viewDidDisappear(animated)
            if isGone { closed() }
        }

        /// The sheet, or a page below it, is being dismissed or was; covered, it still has the page that presents it.
        private var isGone: Bool {
            var sheet: UIViewController = self
            while let parent = sheet.parent { sheet = parent }
            guard sheet.presentingViewController != nil else { return true }
            var page: UIViewController? = sheet
            while let one = page {
                if one.isBeingDismissed { return true }
                page = one.presentingViewController
            }
            return false
        }
    }
}

/// What is heard of each song during the transition: both volumes, and who has the bass, the middle and the highs. All of it
/// asked of the plan itself (`atA`, `atB`), as playback does.
private struct WayLines: View {
    let plan: FlowPlan
    let a: Track
    let b: Track
    let rateA: Double

    // The deck's colors; the first one lighter, since these are lines on a dark card.
    private static let colorA = Color(red: 0.47, green: 0.58, blue: 1), colorB = TransitionDeck.colorsB.full
    private static let steps = 100

    /// What is heard of a song at one moment, each 0...1.
    private struct Heard { var volume = 0.0, bass = 0.0, middle = 0.0, highs = 0.0 }

    var body: some View {
        // From a little before to a little after it.
        let edge = 0.08
        let moments = (0...Self.steps).map { i in
            let t = (Double(i) / Double(Self.steps) * (1 + 2 * edge) - edge) * plan.length
            return (a: Self.heard(plan.atA(plan.outStart + t)), b: Self.heard(plan.atB(plan.inStart + t / rateA * plan.rate, rateA: rateA)))
        }
        VStack(alignment: .leading, spacing: 14) {
            VStack(alignment: .leading, spacing: 4) {
                legend(a, Self.colorA)
                legend(b, Self.colorB)
            }
            .accessibilityHidden(true)
            part(Text("Volume")) {
                Canvas { context, size in
                    Self.drawSpan(in: &context, size: size, edge: edge)
                    Self.drawLine(moments.map(\.a.volume), color: Self.colorA, in: &context, size: size)
                    Self.drawLine(moments.map(\.b.volume), color: Self.colorB, in: &context, size: size)
                }
                .frame(height: 64)
            }
            .accessibilityHidden(true)
            strip(Text("Bass Handover"), moments.map { ($0.a.bass, $0.b.bass) }, edge: edge)
            strip(Text("Middle"), moments.map { ($0.a.middle, $0.b.middle) }, edge: edge)
            strip(Text("Highs"), moments.map { ($0.a.highs, $0.b.highs) }, edge: edge)
            // What no strip shows, where the plan does it.
            if let score = plan.score, score.narrows || score.leavesIntoRoom {
                space(score).font(.footnote).foregroundStyle(.secondaryText).fixedSize(horizontal: false, vertical: true)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func legend(_ track: Track, _ color: Color) -> some View {
        HStack(spacing: 8) {
            Capsule().fill(color).frame(width: 14, height: 4)
            Text(track.displayTitle).font(.caption).foregroundStyle(.secondaryText).lineLimit(1)
        }
    }

    /// Who has a band; VoiceOver hears when the next song takes it over.
    private func strip(_ title: Text, _ shares: [(a: Double, b: Double)], edge: Double) -> some View {
        part(title) {
            Canvas { context, size in
                Self.drawSpan(in: &context, size: size, edge: edge)
                Self.drawShares(shares, in: &context, size: size)
            }
            .frame(height: 22)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
        .accessibilityValue(handover(shares, edge: edge))
    }

    /// Its width and its room, in one line.
    private func space(_ score: FlowScore) -> Text {
        let narrow = Text("This song gets narrower as it leaves."), room = Text("This song leaves into a short room.")
        guard score.narrows, score.leavesIntoRoom else { return score.narrows ? narrow : room }
        return Text("\(narrow) \(room)")
    }

    private func part(_ title: Text, @ViewBuilder _ drawing: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            title.font(.caption.weight(.semibold)).foregroundStyle(.secondaryText)
            drawing()
        }
    }

    /// When the next song has more of a band than this one, counted from the transition's start.
    private func handover(_ shares: [(a: Double, b: Double)], edge: Double) -> Text {
        guard let i = shares.firstIndex(where: { $0.b > $0.a }) else { return Text(verbatim: "") }
        let p = max(0, Double(i) / Double(Self.steps) * (1 + 2 * edge) - edge)
        return Text("\(String(format: "%.1f", p * plan.length / rateA)) s")
    }

    private static func heard(_ fx: FlowFX) -> Heard {
        let volume = Double(fx.gain * fx.body * fx.dry.squareRoot())
        var low = FlowFX(), high = FlowFX()
        low.highPass = fx.highPass
        high.lowPass = fx.lowPass
        return Heard(volume: volume, bass: volume * Double(fx.tone.bass * TransitionDeck.eqLevel(low)), middle: volume * fx.middle,
                     highs: volume * Double(fx.tone.air * TransitionDeck.eqLevel(high)))
    }

    /// Where the two play together, behind the lines.
    private static func drawSpan(in context: inout GraphicsContext, size: CGSize, edge: Double) {
        let left = size.width * edge / (1 + 2 * edge)
        context.fill(Path(roundedRect: CGRect(x: left, y: 0, width: size.width - 2 * left, height: size.height), cornerRadius: 5),
                     with: .color(.white.opacity(0.06)))
    }

    private static func drawLine(_ values: [Double], color: Color, in context: inout GraphicsContext, size: CGSize) {
        var path = Path()
        for (i, v) in values.enumerated() {
            let at = CGPoint(x: size.width * CGFloat(i) / CGFloat(steps), y: 2 + (size.height - 4) * CGFloat(1 - max(0, min(1, v))))
            if i == 0 { path.move(to: at) } else { path.addLine(to: at) }
        }
        context.stroke(path, with: .color(color), style: StrokeStyle(lineWidth: 2.5, lineCap: .round, lineJoin: .round))
    }

    /// Who has it: this song's part from the top, the next one's from the bottom, paler where little of it is left.
    private static func drawShares(_ values: [(a: Double, b: Double)], in context: inout GraphicsContext, size: CGSize) {
        let width = size.width / CGFloat(values.count)
        for (i, v) in values.enumerated() {
            let all = v.a * v.a + v.b * v.b
            guard all > 0.0001 else { continue }
            let x = width * CGFloat(i), split = size.height * CGFloat(v.a * v.a / all)
            context.fill(Path(CGRect(x: x, y: 0, width: width + 0.5, height: split)), with: .color(colorA.opacity(min(1, v.a))))
            context.fill(Path(CGRect(x: x, y: split, width: width + 0.5, height: size.height - split)), with: .color(colorB.opacity(min(1, v.b))))
        }
    }
}

/// One of the two songs on the stage, in one line, with its tempo as it is heard: "90 → 126 BPM" where it is bent.
private struct SongLine: View {
    let track: Track
    let bpm: Double?
    var from: Double?

    var body: some View {
        HStack(spacing: 10) {
            ArtworkView(artwork: track.artwork, points: 28)
                .frame(width: 28, height: 28)
                .clipShape(.rect(cornerRadius: 5))
            Text(track.displayTitle).font(.subheadline.weight(.medium)).lineLimit(1)
                .frame(maxWidth: .infinity, alignment: .leading)
            if let bpm {
                let fast = SmartText.number((bpm * 10).rounded() / 10)
                Text("\(from.map { "\(SmartText.number($0)) → \(fast)" } ?? fast) BPM")
                    .font(.footnote.weight(.medium)).monospacedDigit().foregroundStyle(.secondaryText).fixedSize()
            }
        }
        // (The stage's room is the deck's.)
        .dynamicTypeSize(...DynamicTypeSize.accessibility1)
        .padding(.horizontal, EditorGrid.edge)
        .padding(.vertical, 5)
        .accessibilityElement(children: .combine)
    }
}

extension TransitionEditor {
    /// The length as Position shows it: "16 beats · 7.5 s", with an automatic length the one Flow picked
    /// ("Automatic · 8 beats · 3.8 s"). Without a trusted beat at A's end (`noBeat`, as Windows' `NoBeat`) the songs
    /// just crossfade and its plan counts half seconds, so only the seconds: "8.0 s", "Automatic · 8.0 s".
    static func lengthLine(_ choice: TransitionChoice, plan: FlowPlan?, noBeat: Bool, rateA: Double = 1) -> Text {
        let seconds = plan.map { String(format: "%.1f", $0.length / rateA) }
        if choice.isAutomaticLength {
            guard let plan, let seconds, choice.style != .cut else { return Text("Automatic") }
            return noBeat ? Text("Automatic · \(seconds) s") : Text("Automatic · \(plan.beats) beats · \(seconds) s")
        }
        guard let plan, let seconds, choice.style != .cut else { return Text("\(choice.beats) beats") }
        // What plays, also where less fits than was picked.
        return noBeat ? Text("\(seconds) s") : Text("\(plan.beats) beats · \(seconds) s")
    }

    /// "1:23.45".
    static func exact(_ t: TimeInterval) -> String {
        let hundredths = max(0, Int((t * 100).rounded()))
        return String(format: "%d:%02d.%02d", hundredths / 6000, hundredths / 100 % 60, hundredths % 100)
    }

    static func time(_ t: TimeInterval) -> String {
        let s = max(0, Int(t.rounded()))
        return String(format: "%d:%02d", s / 60, s % 60)
    }
}

/// The two songs around the transition on one time line, centered on the box where they play together.
struct TransitionDeck: View, Animatable {
    let plan: FlowPlan
    let waveA: SongWaveform
    let waveB: SongWaveform
    /// The beat of the first song where it is left, and of the next one where it comes in.
    let gridA: BeatGrid?
    let gridB: BeatGrid?
    let lengthA: TimeInterval?
    let lengthB: TimeInterval?
    let choice: TransitionChoice
    /// Which part's curves are drawn over the box.
    let layer: TransitionPart
    /// Its curves as points that can be dragged (Customize); nil: the songs are moved instead.
    let points: CurvePair?
    /// 0...1: how far it is opened for that. The box takes nearly all of the width then: the points of a short transition would lie
    /// too close together for a finger.
    var opened: Double
    /// The beat where a song was moved to isn't known yet.
    let isMeasuring: Bool
    let preview: FlowPreview
    /// The tempos the songs play at (the plan is in their own time).
    let rates: (a: Double, b: Double)
    /// The most beats that fit.
    let most: Int
    /// Where the songs are still drawn after they were moved, against where they are now (s of each).
    let glide: (a: Double, b: Double)
    /// A finger holds a song, the edge or a point.
    @Binding var isHeld: Bool
    /// Where a song may go (ms); `true`: the first one.
    let range: (Bool) -> ClosedRange<Int>?
    /// A song so many beats later (negative: earlier).
    let move: (Bool, Int) -> Void
    /// The box's edge can be dragged.
    let hasLength: Bool
    let lengthen: (Int) -> Void
    /// The parts, with the curves as they are drawn by hand.
    let draw: (TransitionMix) -> Void
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var drag: Drag?
    /// The curve point under the finger while customizing: which song's curve (0 the first, 1 the next) and which
    /// point; song -1 when the drag started away from every point.
    @State private var handle: (song: Int, index: Int)?
    /// How far each song has slid while dragged (points), on whole beats.
    @State private var slide: (a: CGFloat, b: CGFloat) = (0, 0)
    /// The beats the dragged song has moved by so far.
    @State private var snapped = 0

    var animatableData: Double {
        get { opened }
        set { opened = newValue }
    }

    /// How far the next song gets while the first one plays a second of its own.
    private var pace: Double { plan.rate / rates.a }

    static let colorsA = (full: Color(red: 0.17, green: 0.29, blue: 0.95), low: Color(red: 0.55, green: 0.33, blue: 0.16))
    static let colorsB = (full: Color(red: 0.89, green: 0.58, blue: 0.24), low: Color(red: 0.55, green: 0.33, blue: 0.13))

    private struct Drag {
        enum Kind { case a, b, length }
        var kind: Kind
        var scale: CGFloat
        var length: TimeInterval
    }

    var body: some View {
        GeometryReader { geo in
            let w = geo.size.width, h = geo.size.height
            let scale = drag?.scale ?? Self.scale(width: w, plan: plan, opened: opened)
            let mid = w / 2
            // x of a time in the first song.
            let x = { (t: TimeInterval) -> CGFloat in mid + CGFloat(t - plan.outStart - plan.length / 2) * scale }
            let boxLeft = x(plan.outStart), boxRight = max(x(plan.outEnd), boxLeft + 6)
            let edge = h * 0.09
            let laneA = CGRect(x: 0, y: edge, width: w, height: h * 0.36)
            let laneB = CGRect(x: 0, y: h - edge - h * 0.36, width: w, height: h * 0.36)
            let box = CGRect(x: boxLeft, y: 0, width: boxRight - boxLeft, height: h)
            // Each song is drawn a deck's width further on both sides, so that it can slide while dragged without showing an edge.
            let pad = w
            ZStack(alignment: .topLeading) {
                RoundedRectangle(cornerRadius: 14).fill(Color.white.opacity(0.085))
                    .frame(width: box.width, height: box.height).offset(x: box.minX)
                // The first song: full before and in the box, faint after it, its beats behind it.
                Canvas { context, _ in
                    context.translateBy(x: pad, y: 0)
                    // (where the song is)
                    let range = max(-pad, min(w, x(0)))...max(0, min(w + pad, lengthA.map(x) ?? w + pad))
                    if let grid = gridA, grid.isTrusted {
                        drawBeatLines(grid, in: &context, lane: laneA, range: range, x: { x(grid.time(ofBeat: $0)) })
                    }
                    if !waveA.pieces.isEmpty {
                        drawWave(waveA, in: &context, lane: laneA, colors: Self.colorsA, range: range,
                                 time: { px in plan.outStart + plan.length / 2 + Double((px - mid) / scale) },
                                 faint: { $0 > boxRight })
                    } else if let grid = gridA {
                        drawBeats(grid, in: &context, lane: laneA, color: Self.colorsA.full, x: { x(grid.time(ofBeat: $0)) }, range: range, faint: { $0 > boxRight })
                    }
                }
                .frame(width: w + 2 * pad, height: h)
                .offset(x: -pad + slide.a + CGFloat(glide.a) * scale)
                .allowsHitTesting(false)
                // The next song, placed where the plan starts it, at its bent tempo while in the box.
                Canvas { context, _ in
                    context.translateBy(x: pad, y: 0)
                    let xB = { (t: TimeInterval) -> CGFloat in x(plan.outStart + (t - plan.inStart) / pace) }
                    let range = max(-pad, min(w, xB(0)))...max(0, min(w + pad, lengthB.map(xB) ?? w + pad))
                    if let grid = gridB, grid.isTrusted {
                        drawBeatLines(grid, in: &context, lane: laneB, range: range, x: { xB(grid.time(ofBeat: $0)) })
                    }
                    if !waveB.pieces.isEmpty {
                        drawWave(waveB, in: &context, lane: laneB, colors: Self.colorsB, range: range,
                                 time: { px in plan.inStart + Double((px - boxLeft) / scale) * pace },
                                 faint: { $0 < boxLeft })
                    } else if let grid = gridB {
                        drawBeats(grid, in: &context, lane: laneB, color: Self.colorsB.full, x: { xB(grid.time(ofBeat: $0)) }, range: range,
                                  faint: { $0 < boxLeft })
                    }
                }
                .frame(width: w + 2 * pad, height: h)
                .offset(x: -pad + slide.b + CGFloat(glide.b / pace) * scale)
                .allowsHitTesting(false)
                Canvas { context, _ in
                    drawCurves(in: &context, box: box)
                    drawHandles(in: &context, box: box)
                }
                .allowsHitTesting(false)
                Playhead(preview: preview, start: boxLeft, scale: scale)
                    .allowsHitTesting(false)
                // Over the box: how long it is, the length Flow picked when it picks (the wand). On its right edge the handle for
                // it, which is a slider for VoiceOver.
                if hasLength {
                    Capsule().fill(Color.white.opacity(drag?.kind == .length ? 0.9 : 0.35))
                        .frame(width: 5, height: 44)
                        .frame(width: 44, height: 60)
                        .offset(x: box.maxX - 22, y: h / 2 - 30)
                        .opacity(points == nil ? 1 : 0)
                        .allowsHitTesting(false)
                        .accessibilityElement()
                        .accessibilityLabel(Text("Length"))
                        .accessibilityValue(TransitionEditor.lengthLine(choice, plan: plan, noBeat: hasNoBeat, rateA: rates.a))
                        .accessibilityAdjustableAction { direction in
                            switch direction {
                            case .increment: lengthen(min(most, plan.beats + 1))
                            case .decrement: lengthen(max(1, plan.beats - 1))
                            @unknown default: break
                            }
                        }
                }
                // (A cut has no length, but its beat is measured too.)
                if plan.style != .cut || isMeasuring {
                    let labelWidth = max(box.width, 160)
                    lengthLabel
                        .frame(width: labelWidth)
                        .offset(x: box.midX - labelWidth / 2, y: 4)
                        .allowsHitTesting(false)
                        .accessibilityHidden(true)
                }
            }
            // Top-leading: the songs are drawn wider than the deck, and a centered frame would shift everything left by
            // their overhang, the box with it.
            .frame(width: w, height: h, alignment: .topLeading)
            .clipped()
            .contentShape(.rect)
            // Customize: the finger moves the points, from where it goes down.
            .gesture(PointDrag(isEnabled: points != nil) { start, at in
                isHeld = true
                moveHandle(from: start, to: at, box: box)
            } ended: { start, at in
                // A tap, not a drag: a point where there is none, or the point tapped taken away.
                if let at, hypot(at.x - start.x, at.y - start.y) < 5 { tapPoint(at: at, on: handle, box: box) }
                handle = nil
                isHeld = false
            })
            .gesture(SidewaysPan(isEnabled: points == nil) { start, dx in
                if drag == nil {
                    let isEdge = hasLength && abs(start.x - box.maxX) < 26
                    drag = Drag(kind: isEdge ? .length : start.y < h / 2 ? .a : .b, scale: scale, length: plan.length)
                    isHeld = true
                }
                if let drag { follow(drag, dx) }
            } ended: { letGo in
                guard let drag else { return }
                // The beats moved become the choice; the plan then draws the song where it already slid to.
                var quiet = Transaction()
                quiet.disablesAnimations = true
                withTransaction(quiet) {
                    let beats = snapped
                    slide = (0, 0)
                    snapped = 0
                    self.drag = nil
                    // (to the right it comes earlier)
                    if letGo, beats != 0, drag.kind != .length { move(drag.kind == .a, -beats) }
                    isHeld = false
                }
            })
            .onChange(of: points == nil) { handle = nil; isHeld = false }
            .onDisappear { isHeld = false }
            .sensoryFeedback(.selection, trigger: snapped)
            .sensoryFeedback(.selection, trigger: choice.beats)
            .accessibilityElement(children: .contain)
            .accessibilityHint(Text("Drag the upper song to move where the transition starts in it, the lower one to move where the next song comes in."))
        }
    }

    /// Over the box: that the beat there is being measured, else the length: "16 beats · 7.5 s", after the wand when Flow picked
    /// it; only the seconds when the songs just crossfade without a beat (its plan counts half seconds then, as on Windows).
    private var lengthLabel: some View {
        let seconds = String(format: "%.1f", plan.length / rates.a)
        return HStack(spacing: 4) {
            if isMeasuring {
                Text("Measuring the beat…")
            } else {
                if choice.isAutomaticLength { Image(systemName: "wand.and.stars") }
                (hasNoBeat ? Text("\(seconds) s") : Text("\(plan.beats) beats · \(seconds) s")).monospacedDigit()
            }
        }
        .font(.caption2.weight(.semibold))
        .foregroundStyle(Color.white.opacity(drag?.kind == .length ? 0.9 : 0.7))
        .dynamicTypeSize(...DynamicTypeSize.xxxLarge)
        .lineLimit(1)
        .minimumScaleFactor(0.4)
    }

    /// The first song has no beat where it is left: the plan counts half seconds.
    private var hasNoBeat: Bool { gridA?.isTrusted != true }

    /// What is dragged goes with the finger: a song clicks onto the nearest beat of its own, gliding there, the box's edge onto
    /// bars (single beats are for minus and plus below).
    private func follow(_ drag: Drag, _ dx: CGFloat) {
        if drag.kind == .length {
            let wanted = (drag.length + Double(dx / drag.scale)) / max(0.05, plan.beat)
            let beats = max(1, min(most, max(4, Int((wanted / 4).rounded()) * 4)))
            if beats != plan.beats { lengthen(beats) }
            return
        }
        let isA = drag.kind == .a
        // A beat of the song (half a second as heard where none is known), and how wide it is drawn: the next one at its bent tempo.
        let beat = (isA ? gridA : gridB).flatMap { $0.isTrusted ? $0.period : nil } ?? 0.5 * (isA ? rates.a : rates.b)
        let width = max(1, CGFloat(isA ? beat : beat / pace) * drag.scale)
        var beats = Int((dx / width).rounded())
        // No further than it may go; to the right it comes earlier.
        if let range = range(isA) {
            let at = isA ? plan.outStart : plan.inStart
            let first = (at - Double(range.lowerBound) / 1000) / beat, last = (Double(range.upperBound) / 1000 - at) / beat
            beats = min(max(0, Int(first.rounded(.up))), max(-max(0, Int(last.rounded(.up))), beats))
        }
        guard beats != snapped else { return }
        snapped = beats
        withAnimation(reduceMotion ? nil : .spring(response: 0.24, dampingFraction: 0.78)) {
            if isA { slide.a = CGFloat(beats) * width } else { slide.b = CGFloat(beats) * width }
        }
    }

    /// Seconds of each song shown beside the box: the preview plays them, no more.
    static func margin(_ plan: FlowPlan) -> TimeInterval {
        (max(plan.length / 0.6, plan.length + 6) - plan.length) / 2
    }

    /// Points per second: the box takes about 60 % of the width, at least 3 s of each song shows beside it; opened, 76 %.
    static func scale(width: CGFloat, plan: FlowPlan, opened: Double) -> CGFloat {
        let shown = max(plan.length / 0.6, plan.length + 6)
        return width * CGFloat(0.76 * opened / max(0.1, plan.length) + (1 - opened) / max(1, shown))
    }

    /// One song's waveform as mirrored layers: everything in its color, the bass darker inside it, the highs as a thin
    /// bright core. `time` gives the song time under a pixel column.
    private func drawWave(_ wave: SongWaveform, in context: inout GraphicsContext, lane: CGRect,
                          colors: (full: Color, low: Color), range: ClosedRange<CGFloat>,
                          time: (CGFloat) -> TimeInterval, faint: (CGFloat) -> Bool) {
        let step: CGFloat = 2
        let half = lane.height / 2, center = lane.midY
        var columns: [(x: CGFloat, full: CGFloat, low: CGFloat, high: CGFloat, faint: Bool)] = []
        var px = range.lowerBound
        while px <= range.upperBound {
            let t0 = time(px), t1 = time(px + step)
            let a = min(t0, t1), b = max(t0, t1)
            // (a quiet line where it isn't known)
            columns.append((px, CGFloat(wave.peak(\.full, from: a, to: b) ?? 0), CGFloat(wave.peak(\.low, from: a, to: b) ?? 0),
                            CGFloat(wave.peak(\.high, from: a, to: b) ?? 0), faint(px)))
            px += step
        }
        func layer(_ value: (Int) -> CGFloat, color: Color, faintOpacity: Double) {
            // Split into runs of the same faintness so each run gets its opacity.
            var start = 0
            while start < columns.count {
                var end = start
                while end + 1 < columns.count, columns[end + 1].faint == columns[start].faint { end += 1 }
                var path = Path()
                path.move(to: CGPoint(x: columns[start].x, y: center))
                for i in start...end { path.addLine(to: CGPoint(x: columns[i].x, y: center - max(0.5, value(i) * half))) }
                for i in stride(from: end, through: start, by: -1) { path.addLine(to: CGPoint(x: columns[i].x, y: center + max(0.5, value(i) * half))) }
                path.closeSubpath()
                context.fill(path, with: .color(color.opacity(columns[start].faint ? faintOpacity : 1)))
                start = end + 1
            }
        }
        layer({ columns[$0].full }, color: colors.full, faintOpacity: 0.28)
        layer({ columns[$0].low * 0.8 }, color: colors.low, faintOpacity: 0.3)
        layer({ min(columns[$0].high * 1.4, columns[$0].full) * 0.35 }, color: Color.white.opacity(0.85), faintOpacity: 0.25)
    }

    /// The song's beats as thin lines behind it, the first beat of each bar brighter and taller.
    private func drawBeatLines(_ grid: BeatGrid, in context: inout GraphicsContext, lane: CGRect,
                               range: ClosedRange<CGFloat>, x: (Int) -> CGFloat) {
        let x0 = x(0), x1 = x(1)
        let step = x1 - x0
        guard step.isFinite, abs(step) >= 3 else { return }
        let first = Int(((range.lowerBound - x0) / step).rounded(.down)) - 1
        let last = Int(((range.upperBound - x0) / step).rounded(.up)) + 1
        guard last - first < 2000 else { return }
        var beats = Path(), bars = Path()
        for k in min(first, last)...max(first, last) {
            let px = x(k)
            guard range.contains(px) else { continue }
            if ((k - grid.barPhase) % 4 + 4) % 4 == 0 {
                bars.addRect(CGRect(x: px - 0.75, y: lane.minY - 8, width: 1.5, height: lane.height + 16))
            } else {
                beats.addRect(CGRect(x: px - 0.5, y: lane.minY + 4, width: 1, height: lane.height - 8))
            }
        }
        context.fill(beats, with: .color(.white.opacity(0.09)))
        context.fill(bars, with: .color(.white.opacity(0.22)))
    }

    /// Before the waveform has loaded: the measured beats as bars.
    private func drawBeats(_ grid: BeatGrid, in context: inout GraphicsContext, lane: CGRect, color: Color,
                           x: (Int) -> CGFloat, range: ClosedRange<CGFloat>, faint: (CGFloat) -> Bool) {
        let loudest = max(0.0001, grid.energy.max() ?? 1)
        for (k, e) in grid.energy.enumerated() {
            let px = x(k)
            guard range.contains(px) else { continue }
            let bar = max(2, CGFloat(e / loudest) * lane.height)
            context.fill(Path(roundedRect: CGRect(x: px - 1.5, y: lane.midY - bar / 2, width: 3, height: bar), cornerRadius: 1.5),
                         with: .color(color.opacity(faint(px) ? 0.25 : 0.6)))
        }
    }

    /// The part's curves over the box: the first song's from the top down, the next one's from the bottom up. Volume
    /// (blue), EQ (yellow), filter (pink) or the echo (purple: the song itself solid, its echo dashed).
    private func drawCurves(in context: inout GraphicsContext, box: CGRect) {
        guard box.width > 8, plan.style != .cut else { return }
        let (top, bottom, reach) = Self.lanes(box)
        var curveA = Path(), curveB = Path()
        let steps = 90
        for i in 0...steps {
            let p = Double(i) / Double(steps)
            let l = plan.layers(at: p * plan.length)
            let px = box.minX + CGFloat(p) * box.width
            let (a, b): (Float, Float) = switch layer {
            case .volume: (l.volumeA * l.effectA.dry.squareRoot(), l.volumeB)
            case .eq: (Self.eqLevel(l.eqA), Self.eqLevel(l.eqB))
            case .filter: (Self.eqLevel(l.filterA), Self.eqLevel(l.filterB))
            case .effect: (l.volumeA * l.effectA.dry.squareRoot(), l.effectA.echoDelay > 0 ? l.volumeA : 0)
            }
            let pa = CGPoint(x: px, y: top + (1 - CGFloat(a)) * reach)
            // For the effect the second line is the first song's echo, drawn from the top as well.
            let pb = layer == .effect ? CGPoint(x: px, y: top + (1 - CGFloat(b)) * reach) : CGPoint(x: px, y: bottom - CGFloat(b) * reach)
            if i == 0 { curveA.move(to: pa); curveB.move(to: pb) } else { curveA.addLine(to: pa); curveB.addLine(to: pb) }
        }
        let color = layer.color
        let style = StrokeStyle(lineWidth: 2.5, lineCap: .round, lineJoin: .round)
        context.stroke(curveA, with: .color(color), style: style)
        if layer == .effect {
            guard plan.mix.effect != .none else { return }
            context.stroke(curveB, with: .color(color), style: StrokeStyle(lineWidth: 2.5, lineCap: .round, dash: [5, 6]))
        } else {
            context.stroke(curveB, with: .color(color), style: style)
        }
    }

    /// Where a part's hand-drawn curves are kept.
    static func curveKey(_ part: TransitionPart) -> WritableKeyPath<TransitionMix, CurvePair?>? {
        switch part {
        case .volume: \.customVolume
        case .eq: \.customEQ
        case .filter: \.customFilter
        case .effect: nil
        }
    }

    /// The box's drawing area: the first song's curve hangs from `top`, under the line that says how long it is, the next one's
    /// rises from `bottom`.
    private static func lanes(_ box: CGRect) -> (top: CGFloat, bottom: CGFloat, reach: CGFloat) {
        let top = box.minY + 24, bottom = box.maxY - 12
        return (top, bottom, (bottom - top) * 0.47)
    }

    private static func point(_ p: TransitionCurve.Point, song: Int, box: CGRect) -> CGPoint {
        let l = lanes(box)
        let x = box.minX + CGFloat(p.x) * box.width
        return song == 0 ? CGPoint(x: x, y: l.top + (1 - CGFloat(p.y)) * l.reach) : CGPoint(x: x, y: l.bottom - CGFloat(p.y) * l.reach)
    }

    /// The points of the curves being customized.
    private func drawHandles(in context: inout GraphicsContext, box: CGRect) {
        guard let pair = points else { return }
        for (song, curve) in [pair.a, pair.b].enumerated() {
            for (i, p) in curve.points.enumerated() {
                let c = Self.point(p, song: song, box: box)
                let active = handle?.song == song && handle?.index == i
                let r: CGFloat = active ? 10 : 7.5
                let dot = Path(ellipseIn: CGRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r))
                context.fill(dot, with: .color(.white))
                context.stroke(dot, with: .color(layer.color), lineWidth: 3)
            }
        }
    }

    /// Drags the curve point nearest to where the finger went down: up and down sets its level, sideways its moment
    /// (between its neighbors; the first and last stay at the ends).
    private func moveHandle(from start: CGPoint, to loc: CGPoint, box: CGRect) {
        guard let key = Self.curveKey(layer), var mix = choice.mix, var pair = points else { return }
        if handle == nil {
            var best: (song: Int, index: Int, distance: CGFloat) = (-1, -1, 34)
            for (song, curve) in [pair.a, pair.b].enumerated() {
                for (i, p) in curve.points.enumerated() {
                    let c = Self.point(p, song: song, box: box)
                    let d = hypot(c.x - start.x, c.y - start.y)
                    if d < best.distance { best = (song, i, d) }
                }
            }
            handle = (best.song, best.index)
        }
        guard let handle, handle.song >= 0 else { return }
        var curve = handle.song == 0 ? pair.a : pair.b
        let l = Self.lanes(box)
        let y = handle.song == 0 ? 1 - (loc.y - l.top) / l.reach : (l.bottom - loc.y) / l.reach
        curve.points[handle.index].y = Double(max(0, min(1, y)))
        let last = curve.points.count - 1
        if handle.index > 0, handle.index < last {
            let x = Double((loc.x - box.minX) / max(1, box.width))
            curve.points[handle.index].x = max(curve.points[handle.index - 1].x + 0.03, min(curve.points[handle.index + 1].x - 0.03, x))
        }
        if handle.song == 0 { pair.a = curve } else { pair.b = curve }
        mix[keyPath: key] = pair
        draw(mix)
    }

    /// A tap while customizing: on a point between the ends it takes the point away; elsewhere in the box it adds one to
    /// the nearer song's curve (the first song's in the upper half), at the level tapped.
    private func tapPoint(at loc: CGPoint, on tapped: (song: Int, index: Int)?, box: CGRect) {
        guard let key = Self.curveKey(layer), var mix = choice.mix, var pair = points else { return }
        if let tapped, tapped.song >= 0 {
            var curve = tapped.song == 0 ? pair.a : pair.b
            guard tapped.index > 0, tapped.index < curve.points.count - 1 else { return }
            curve.points.remove(at: tapped.index)
            if tapped.song == 0 { pair.a = curve } else { pair.b = curve }
        } else {
            guard box.contains(loc) else { return }
            let song = loc.y < box.midY ? 0 : 1
            var curve = song == 0 ? pair.a : pair.b
            let l = Self.lanes(box)
            let x = Double((loc.x - box.minX) / max(1, box.width))
            let y = song == 0 ? 1 - (loc.y - l.top) / l.reach : (l.bottom - loc.y) / l.reach
            guard x > 0.03, x < 0.97, !curve.points.contains(where: { abs($0.x - x) < 0.03 }) else { return }
            curve.points.append(TransitionCurve.Point(x: x, y: Double(max(0, min(1, y)))))
            curve.points.sort { $0.x < $1.x }
            if song == 0 { pair.a = curve } else { pair.b = curve }
        }
        mix[keyPath: key] = pair
        withAnimation(reduceMotion ? nil : .snappy) { draw(mix) }
    }

    /// How much of the song's own sound passes its filters, 0...1: a high-pass at 220 Hz holds back all the bass, a
    /// low-pass falling to 200 Hz all the rest.
    static func eqLevel(_ fx: FlowFX) -> Float {
        var level: Float = 1
        if fx.highPass >= 20 { level = min(level, max(0, 1 - log(fx.highPass / 20) / log(11))) }
        if fx.lowPass >= 20, fx.lowPass <= 19000 { level = min(level, max(0, log(fx.lowPass / 200) / log(90))) }
        return level
    }
}

/// Where the preview is. A view of its own: it moves 60 times a second, and only this line is drawn that often, not the
/// songs behind it.
private struct Playhead: View {
    let preview: FlowPreview
    /// Where the transition starts in the deck.
    let start: CGFloat
    /// Points per second.
    let scale: CGFloat

    var body: some View {
        let position = preview.position
        Canvas { context, size in
            guard let position else { return }
            context.fill(Path(CGRect(x: start + CGFloat(position) * scale - 1.5, y: 4, width: 3, height: size.height - 8)), with: .color(.songless))
        }
    }
}

/// What the panel under the stage shows.
private enum EditorTab: Int, CaseIterable {
    case style, position, sound

    var title: LocalizedStringKey {
        switch self {
        case .style: "Style"
        case .position: "Position"
        case .sound: "Sound"
        }
    }
}

/// The parts of a transition, each with its color in the deck.
enum TransitionPart: Hashable, CaseIterable {
    case volume, eq, filter, effect

    var title: LocalizedStringKey {
        switch self {
        case .volume: "Volume"
        case .eq: "EQ"
        case .filter: "Filter"
        case .effect: "Effect"
        }
    }

    var color: Color {
        switch self {
        case .volume: Color(red: 0.25, green: 0.71, blue: 0.91)
        case .eq: Color(red: 0.95, green: 0.76, blue: 0.19)
        case .filter: Color(red: 0.93, green: 0.5, blue: 0.88)
        case .effect: Color(red: 0.62, green: 0.5, blue: 1)
        }
    }
}

/// The editor under its top bar: the ending song's line, the deck, the next song's line, the notice, the panel with its tabs and,
/// instead of that, the bar of Customize; in this order. The deck gets what the panel can spare, and while a curve is drawn all
/// but the bar: its points are in sight on every screen and at every text size. In landscape the panel stands beside the songs.
private struct StageLayout: Layout {
    /// 0...1: how far the stage has grown into the panel's room.
    var grown: Double
    let isWide: Bool

    /// How high the deck is over the panel, and what the panel has at least: under its tabs the room Position takes, so that on most
    /// iPhones nothing there has to be scrolled to.
    private static let least: CGFloat = 160, most: CGFloat = 300, panelLeast: CGFloat = 64 + 362
    private static let barMost: CGFloat = 200

    var animatableData: Double {
        get { grown }
        set { grown = newValue }
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        proposal.replacingUnspecifiedDimensions(by: CGSize(width: 375, height: 560))
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        guard subviews.count == 6 else { return }
        let (ending, deck, next, notice, panel, bar) = (subviews[0], subviews[1], subviews[2], subviews[3], subviews[4], subviews[5])
        func height(_ view: LayoutSubview, _ width: CGFloat) -> CGFloat { view.sizeThatFits(ProposedViewSize(width: width, height: nil)).height }
        func place(_ view: LayoutSubview, x: CGFloat = 0, y: CGFloat, width: CGFloat, height: CGFloat) {
            view.place(at: CGPoint(x: bounds.minX + x, y: bounds.minY + y), anchor: .topLeading, proposal: ProposedViewSize(width: max(0, width), height: max(0, height)))
        }
        let all = bounds.size
        if isWide {
            let side = min(440, max(280, all.width * 0.5)), barSide = min(320, max(220, all.width * 0.36))
            let songs = all.width - side + (side - barSide) * grown
            let above = height(ending, songs), below = height(next, songs), said = height(notice, barSide)
            place(ending, y: 0, width: songs, height: above)
            place(deck, y: above, width: songs, height: all.height - above - below)
            place(next, y: all.height - below, width: songs, height: below)
            place(notice, x: songs, y: 0, width: all.width - songs, height: said)
            place(panel, x: songs, y: said, width: side, height: all.height - said)
            place(bar, x: all.width - barSide, y: said, width: barSide, height: min(height(bar, barSide), all.height - said))
            return
        }
        let above = height(ending, all.width), below = height(next, all.width), said = height(notice, all.width)
        let rest = max(0, all.height - above - below), usual = min(Self.most, max(Self.least, rest - Self.panelLeast))
        // (With large text its words scroll: the deck still grows.)
        let barHeight = min(height(bar, all.width), Self.barMost, max(0, rest - usual - said))
        let stage = usual + (rest - said - barHeight - usual) * grown, under = above + stage + below
        place(ending, y: 0, width: all.width, height: above)
        place(deck, y: above, width: all.width, height: stage)
        place(next, y: above + stage, width: all.width, height: below)
        place(notice, y: under, width: all.width, height: said)
        // It keeps its height as it gives way.
        place(panel, y: under + said, width: all.width, height: rest - usual - said)
        place(bar, y: all.height - barHeight, width: all.width, height: barHeight)
    }
}
