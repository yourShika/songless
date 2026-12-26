import AVFoundation
import OpenMusicCore
import SwiftUI
import UIKit
import YouTubeMusicKit

// MARK: Choose Canvas…

/// Choose Canvas… in Now Playing's menu: YouTube videos for the song (the search can be refined with AMV, Edit, MV
/// or Live), then the editor for the chosen one. Searches only when asked (Search, a chip), each query once.
struct CanvasChooser: View {
    let song: Track
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var query = ""
    @State private var chip: String?
    @State private var results: [Track] = []
    @State private var state: LoadState = .idle
    @State private var cache: [String: [Track]] = [:]
    @State private var isClosed = false

    enum LoadState: Equatable { case idle, loading, empty, failed(String), blocked }

    /// Search words, not translated: they refine a YouTube search.
    static let chips = ["AMV", "Edit", "MV", "Live"]

    var body: some View {
        NavigationStack {
            List {
                Section {
                    ScrollView(.horizontal) {
                        HStack(spacing: 8) {
                            ForEach(Self.chips, id: \.self) { word in
                                Button { toggle(word) } label: {
                                    Text(verbatim: word)
                                        .font(.subheadline.weight(.semibold))
                                        .padding(.horizontal, 14)
                                        .padding(.vertical, 7)
                                        .background(chip == word ? Color.songless : Color.secondary.opacity(0.18), in: .capsule)
                                        .foregroundStyle(chip == word ? Color.onAccent : Color.primary)
                                }
                                .buttonStyle(.plain)
                                .accessibilityAddTraits(chip == word ? .isSelected : [])
                            }
                        }
                    }
                    .scrollIndicators(.hidden)
                    .listRowInsets(EdgeInsets(top: 8, leading: 16, bottom: 8, trailing: 16))
                } footer: {
                    Text("Adds a word to the search: AMV and Edit find fan-made clips, MV the official music video, Live a concert.")
                }
                switch state {
                case .loading:
                    ProgressView().frame(maxWidth: .infinity)
                case .empty:
                    Text("No videos found").foregroundStyle(.secondary)
                case .failed(let why):
                    Text(verbatim: why).foregroundStyle(.secondary)
                case .blocked:
                    Text("YouTube is blocking this network for a while (too many requests). Try again later or switch between Wi-Fi and mobile data.")
                        .foregroundStyle(.secondary)
                case .idle:
                    EmptyView()
                }
                if !results.isEmpty {
                    Section {
                        ForEach(results) { video in
                            NavigationLink(value: video) { CanvasVideoRow(video: video) }
                        }
                    }
                }
            }
            .searchable(text: $query, placement: .navigationBarDrawer(displayMode: .always), prompt: Text("Search YouTube"))
            .onSubmit(of: .search) { search() }
            .navigationTitle("Choose Canvas")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel") { dismiss() }
                }
            }
            .navigationDestination(for: Track.self) { video in
                CanvasEditor(song: song, video: video) { dismiss() }
            }
        }
        .task {
            guard query.isEmpty else { return }
            // Without "(feat. …)" and the like, which keep YouTube from finding the official video.
            query = CanvasMatching.query(for: song)
            search()
        }
        .onAppear { isClosed = false }
        .onDisappear { isClosed = true }
    }

    private var fullQuery: String {
        ([query.trimmingCharacters(in: .whitespaces)] + [chip].compactMap { $0 }).filter { !$0.isEmpty }.joined(separator: " ")
    }

    private func toggle(_ word: String) {
        chip = chip == word ? nil : word
        search()
    }

    private func search() {
        let wanted = fullQuery
        guard !wanted.isEmpty, let youtube = model.canvasYouTube else { return }
        if let known = cache[wanted] {
            results = known
            state = known.isEmpty ? .empty : .idle
            return
        }
        guard !YouTubeBotCheck.isPaused else {
            state = .blocked
            return
        }
        state = .loading
        Task {
            do {
                // The ones that fit the song first.
                let found = try await CanvasMatching.search(wanted, for: song, isWanted: { !isClosed && wanted == fullQuery }) {
                    try await youtube.searchCanvasVideos($0)
                }
                cache[wanted] = found
                guard wanted == fullQuery else { return }
                results = found
                state = found.isEmpty ? .empty : .idle
                diag("canvas", "chooser: \"\(wanted)\" gave \(found.count) videos")
            } catch {
                guard wanted == fullQuery else { return }
                state = YouTubeBotCheck.isPaused ? .blocked : .failed(error.localizedDescription)
            }
        }
    }
}

/// A video in the chooser: thumbnail, title, channel and length, and a mark on official music videos.
private struct CanvasVideoRow: View {
    let video: Track

    var body: some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: video.artwork, points: 112, placeholder: "film")
                .frame(width: 112, height: 63)
                .clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 4) {
                Text(verbatim: video.title)
                    .font(.subheadline.weight(.medium))
                    .lineLimit(2)
                HStack(spacing: 6) {
                    if video.extra["musicVideoType"] == "MUSIC_VIDEO_TYPE_OMV" {
                        Text("Official")
                            .font(.caption2.weight(.bold))
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2)
                            .background(Color.songless.opacity(0.3), in: .capsule)
                    }
                    Text(verbatim: [video.artistLine, video.duration.map(canvasClock) ?? ""].filter { !$0.isEmpty }.joined(separator: " · "))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }
        }
        .padding(.vertical, 2)
    }
}

func canvasClock(_ seconds: TimeInterval) -> String {
    let s = max(0, Int(seconds.rounded(.down)))
    return String(format: "%d:%02d", s / 60, s % 60)
}

// MARK: Editor

/// Picks the stretch of a video that becomes the Canvas: the preview loops it live, the filmstrip below shows the
/// whole video with a frame to drag, the length goes from 5 to 15 seconds, and a sideways drag on the preview moves
/// the portrait slice across a landscape picture. Use as Canvas cuts exactly that.
struct CanvasEditor: View {
    let song: Track
    let video: Track
    let done: () -> Void
    @Environment(AppModel.self) private var model
    @State private var source: CanvasSource?
    @State private var failure: String?
    @State private var start: TimeInterval = 0
    @State private var length: TimeInterval = YouTubeMusicProvider.canvasLength
    @State private var pan: Double = 0
    @State private var aspect: CGFloat = 16 / 9
    @State private var thumbs: [UIImage?] = []
    @State private var cutting = false
    @State private var dragFrom: TimeInterval?
    @State private var panFrom: Double?

    static let thumbCount = 12
    static let stripHeight: CGFloat = 50

    var body: some View {
        Group {
            if let source {
                editor(source)
            } else if let failure {
                ContentUnavailableView {
                    Label("Couldn't load this video", systemImage: "exclamationmark.triangle")
                } description: {
                    Text(verbatim: failure)
                }
            } else {
                ProgressView()
            }
        }
        .navigationTitle(Text(verbatim: video.title))
        .navigationBarTitleDisplayMode(.inline)
        .task { await load() }
    }

    /// A portrait slice of a landscape video can move sideways; a portrait video fills the frame as it is.
    private var canPan: Bool { aspect > 9.0 / 16.0 + 0.02 }

    private func load() async {
        guard source == nil, let youtube = model.canvasYouTube else { return }
        do {
            let found = try await youtube.canvasSource(videoID: video.providerID)
            // Where the listener left it, when this is the video they chose before; else where the automatic Canvas starts.
            if case .video(let id, let chosenStart, let chosenLength, let chosenPan)? = CanvasChoices.choice(for: YouTubeMusicProvider.canvasKey(song)),
               id == video.providerID {
                start = chosenStart
                length = chosenLength
                pan = chosenPan
            } else {
                length = min(length, max(1, found.length))
                start = max(0, min(found.length * 0.35, found.length - length - 5))
            }
            source = found
            thumbs = await CanvasFilmstrip.thumbnails(found, count: Self.thumbCount)
        } catch {
            failure = YouTubeBotCheck.isPaused
                ? String(localized: "YouTube is blocking this network for a while (too many requests). Try again later or switch between Wi-Fi and mobile data.", bundle: .app)
                : error.localizedDescription
        }
    }

    private func editor(_ source: CanvasSource) -> some View {
        VStack(spacing: 16) {
            GeometryReader { geo in
                CanvasPreview(source: source, start: start, length: length, pan: canPan ? pan : 0, aspect: $aspect)
                    .clipShape(.rect(cornerRadius: 14))
                    .overlay(alignment: .bottom) {
                        if canPan {
                            Label("Drag sideways to move the picture", systemImage: "arrow.left.and.right")
                                .font(.caption.weight(.medium))
                                .padding(.horizontal, 10)
                                .padding(.vertical, 6)
                                .background(.ultraThinMaterial, in: .capsule)
                                .padding(10)
                        }
                    }
                    .contentShape(.rect)
                    .gesture(DragGesture(minimumDistance: 4)
                        .onChanged { value in
                            guard canPan else { return }
                            if panFrom == nil { panFrom = pan }
                            // At this size the picture reaches this far past each side of the frame.
                            let reach = max(1, (geo.size.height * aspect - geo.size.width) / 2)
                            pan = min(1, max(-1, (panFrom ?? 0) - Double(value.translation.width / reach)))
                        }
                        .onEnded { _ in panFrom = nil })
            }
            .aspectRatio(9.0 / 16.0, contentMode: .fit)
            .frame(maxWidth: .infinity)
            .accessibilityElement()
            .accessibilityLabel("Canvas preview")
            .accessibilityAdjustableAction { direction in
                guard canPan else { return }
                pan = min(1, max(-1, pan + (direction == .increment ? 0.2 : -0.2)))
            }
            filmstrip(source)
            HStack {
                Text(verbatim: "\(canvasClock(start)) – \(canvasClock(start + length))")
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                Spacer()
                Stepper(value: $length, in: 5...15, step: 1) {
                    Text("Length: \(Int(length)) s")
                }
                .fixedSize()
                .onChange(of: length) { _, new in start = min(start, max(0, source.length - new)) }
            }
            .font(.subheadline)
            Button {
                use(source)
            } label: {
                Group {
                    if cutting {
                        ProgressView()
                    } else {
                        Text("Use as Canvas")
                    }
                }
                .frame(maxWidth: .infinity)
                .padding(.vertical, 6)
                .onAccentLabel()
            }
            .buttonStyle(.borderedProminent)
            .tint(Color.songless)
            .disabled(cutting)
        }
        .padding()
    }

    /// The whole video as a strip of thumbnails, and the stretch as a frame on it: drag the frame, or touch elsewhere
    /// to move it there.
    private func filmstrip(_ source: CanvasSource) -> some View {
        GeometryReader { geo in
            let w = geo.size.width
            let total = max(source.length, length)
            let frameW = max(18, w * length / total)
            let x = min(w * start / total, w - frameW)
            ZStack(alignment: .leading) {
                HStack(spacing: 0) {
                    ForEach(0..<Self.thumbCount, id: \.self) { i in
                        Group {
                            if i < thumbs.count, let thumb = thumbs[i] {
                                Image(uiImage: thumb).resizable().scaledToFill()
                            } else {
                                Color.secondary.opacity(0.2)
                            }
                        }
                        .frame(width: w / CGFloat(Self.thumbCount), height: Self.stripHeight)
                        .clipped()
                    }
                }
                HStack(spacing: 0) {
                    Color.black.opacity(0.5).frame(width: max(0, x))
                    Color.clear.frame(width: frameW)
                    Color.black.opacity(0.5)
                }
                RoundedRectangle(cornerRadius: 6)
                    .strokeBorder(Color.songless, lineWidth: 3)
                    .frame(width: frameW, height: Self.stripHeight)
                    .offset(x: x)
            }
            .clipShape(.rect(cornerRadius: 6))
            .contentShape(.rect)
            .gesture(DragGesture(minimumDistance: 0)
                .onChanged { value in
                    if dragFrom == nil {
                        let touched = Double(value.startLocation.x / w) * total
                        dragFrom = touched >= start && touched <= start + length ? start : touched - length / 2
                    }
                    let moved = (dragFrom ?? start) + Double(value.translation.width / w) * total
                    start = min(max(0, moved), max(0, source.length - length))
                }
                .onEnded { _ in
                    dragFrom = nil
                    start = (start * 10).rounded() / 10
                })
        }
        .frame(height: Self.stripHeight)
        .accessibilityElement()
        .accessibilityLabel("Canvas start")
        .accessibilityValue(Text(verbatim: "\(canvasClock(start)) – \(canvasClock(start + length))"))
        .accessibilityAdjustableAction { direction in
            start = min(max(0, start + (direction == .increment ? 1 : -1)), max(0, source.length - length))
        }
    }

    private func use(_ source: CanvasSource) {
        guard let youtube = model.canvasYouTube else { return }
        cutting = true
        let choice = (id: source.videoID, start: (start * 10).rounded() / 10, length: length, pan: canPan ? (pan * 100).rounded() / 100 : 0)
        Task {
            do {
                let file = try await youtube.cutChosenCanvas(id: choice.id, start: choice.start, length: choice.length, pan: choice.pan, source: source)
                model.setCanvasChoice(.video(id: choice.id, start: choice.start, length: choice.length, pan: choice.pan), for: song, clip: file)
                done()
            } catch {
                cutting = false
                diag("canvas", "cutting the chosen Canvas failed: \(error.localizedDescription)")
                model.show(AppModel.Toast(text: String(localized: "Couldn't cut the Canvas: \(error.localizedDescription)", bundle: .app),
                                          symbol: "exclamationmark.triangle.fill"))
            }
        }
    }
}

/// Thumbnails across a whole video for the editor's filmstrip: from its storyboard (a few small sprite sheets),
/// else from frames of the preview stream.
enum CanvasFilmstrip {
    static func thumbnails(_ source: CanvasSource, count: Int) async -> [UIImage?] {
        let times = (0..<count).map { source.length * (Double($0) + 0.5) / Double(count) }
        if let board = source.storyboard {
            var sheets: [Int: CGImage] = [:]
            var out: [UIImage?] = []
            for t in times {
                let (sheet, rect) = board.cell(at: t)
                if sheets[sheet] == nil, sheet < board.sheets.count {
                    var request = URLRequest(url: board.sheets[sheet], timeoutInterval: 15)
                    request.setValue(source.userAgent, forHTTPHeaderField: "User-Agent")
                    if let (data, _) = try? await URLSession.shared.data(for: request), let image = UIImage(data: data)?.cgImage {
                        sheets[sheet] = image
                    }
                }
                out.append(sheets[sheet]?.cropping(to: rect).map { UIImage(cgImage: $0) })
            }
            if out.contains(where: { $0 != nil }) { return out }
        }
        return await frames(source, at: times)
    }

    private nonisolated static func frames(_ source: CanvasSource, at times: [Double]) async -> [UIImage?] {
        let asset = AVURLAsset(url: source.previewURL, options: [AVURLAssetHTTPUserAgentKey: source.userAgent])
        // Used by this one task only, one frame at a time.
        nonisolated(unsafe) let generator = AVAssetImageGenerator(asset: asset)
        generator.maximumSize = CGSize(width: 160, height: 160)
        generator.requestedTimeToleranceBefore = CMTime(seconds: 2, preferredTimescale: 600)
        generator.requestedTimeToleranceAfter = CMTime(seconds: 2, preferredTimescale: 600)
        var out: [UIImage?] = []
        for t in times {
            let image = try? await generator.image(at: CMTime(seconds: t, preferredTimescale: 600)).image
            out.append(image.map { UIImage(cgImage: $0) })
        }
        return out
    }
}

// MARK: Preview

/// The editor's live preview: the chosen stretch of the video, looped and muted, in a portrait frame like the Canvas
/// (black bars zoomed away, the slice moved by `pan`).
private struct CanvasPreview: UIViewRepresentable {
    let source: CanvasSource
    let start: TimeInterval
    let length: TimeInterval
    let pan: Double
    @Binding var aspect: CGFloat

    func makeUIView(context: Context) -> CanvasPreviewView {
        let view = CanvasPreviewView()
        let aspect = $aspect
        view.onAspect = { aspect.wrappedValue = $0 }
        view.load(source, start: start, length: length)
        return view
    }

    func updateUIView(_ view: CanvasPreviewView, context: Context) {
        view.setWindow(start: start, length: length)
        view.pan = pan
    }

    static func dismantleUIView(_ view: CanvasPreviewView, coordinator: ()) {
        view.unload()
    }
}

/// Like `CanvasPlayerView`, the picture is a sublayer that is sized and transformed; the view itself never is (that
/// would change the frame SwiftUI lays out, and start a layout loop).
final class CanvasPreviewView: UIView {
    private let playerLayer = AVPlayerLayer()
    private let player = AVPlayer()
    private var timeObserver: Any?
    private var start: TimeInterval = 0
    private var length: TimeInterval = 8
    private var videoSize = CGSize(width: 16, height: 9)
    private var letterbox: CanvasLetterbox.Box?
    private var setupTask: Task<Void, Never>?
    var onAspect: (CGFloat) -> Void = { _ in }
    var pan: Double = 0 {
        didSet { if pan != oldValue { setNeedsLayout() } }
    }

    override init(frame: CGRect) {
        super.init(frame: frame)
        player.isMuted = true
        player.allowsExternalPlayback = false
        player.preventsDisplaySleepDuringVideoPlayback = false
        playerLayer.player = player
        playerLayer.videoGravity = .resizeAspectFill
        layer.addSublayer(playerLayer)
        clipsToBounds = true
        backgroundColor = .black
        isUserInteractionEnabled = false
    }

    required init?(coder: NSCoder) { fatalError() }

    func load(_ source: CanvasSource, start: TimeInterval, length: TimeInterval) {
        self.start = start
        self.length = length
        let asset = AVURLAsset(url: source.previewURL, options: [AVURLAssetHTTPUserAgentKey: source.userAgent])
        player.replaceCurrentItem(with: AVPlayerItem(asset: asset))
        player.seek(to: CMTime(seconds: start, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
        player.play()
        timeObserver = player.addPeriodicTimeObserver(forInterval: CMTime(value: 1, timescale: 20), queue: .main) { [weak self] time in
            MainActor.assumeIsolated { self?.tick(time.seconds) }
        }
        let key = "preview:" + source.videoID
        setupTask = Task { [weak self] in
            if let track = try? await asset.loadTracks(withMediaType: .video).first,
               let (natural, turn) = try? await track.load(.naturalSize, .preferredTransform) {
                let r = CGRect(origin: .zero, size: natural).applying(turn)
                guard let self, r.width != 0, r.height != 0 else { return }
                self.videoSize = CGSize(width: abs(r.width), height: abs(r.height))
                self.onAspect(self.videoSize.width / self.videoSize.height)
                self.setNeedsLayout()
            }
            let box: CanvasLetterbox.Box?
            if let known = CanvasLetterbox.cached(key) {
                box = known
            } else {
                box = await CanvasLetterbox.detect(asset, at: [start + 0.5, start + length / 2, start + length - 0.5])
                guard !Task.isCancelled else { return }
                CanvasLetterbox.remember(box, for: key)
            }
            guard let self, !Task.isCancelled else { return }
            self.letterbox = box
            self.setNeedsLayout()
        }
    }

    /// Loops the stretch: back to its start when playback leaves it.
    private func tick(_ time: TimeInterval) {
        guard time.isFinite else { return }
        if time >= start + length || time < start - 0.5 { seekToStart() }
    }

    func setWindow(start: TimeInterval, length: TimeInterval) {
        guard start != self.start || length != self.length else { return }
        let moved = start != self.start
        self.start = start
        self.length = length
        if moved { seekToStart() }
    }

    private func seekToStart() {
        let tolerance = CMTime(seconds: 0.15, preferredTimescale: 600)
        player.seek(to: CMTime(seconds: start, preferredTimescale: 600), toleranceBefore: tolerance, toleranceAfter: tolerance)
        if player.rate == 0 { player.play() }
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        let size = bounds.size
        guard size.width > 0, size.height > 0 else { return }
        var t = letterbox.map { CanvasLetterbox.transform(box: $0, video: videoSize, view: size) } ?? .identity
        // The slice's middle moves across the picture as in the cut: `pan` of the part that doesn't fit.
        let fill = max(size.width / videoSize.width, size.height / videoSize.height)
        let scale = max(1, t.a)
        let shown = videoSize.width * fill * scale
        let reach = max(0, shown - size.width) / 2
        let dx = -CGFloat(pan) * max(0, videoSize.width * fill - size.width) / 2 * scale
        t.tx = min(reach, max(-reach, t.tx + dx))
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        playerLayer.bounds = CGRect(origin: .zero, size: size)
        playerLayer.position = CGPoint(x: size.width / 2, y: size.height / 2)
        playerLayer.setAffineTransform(t)
        CATransaction.commit()
    }

    func unload() {
        setupTask?.cancel()
        if let timeObserver { player.removeTimeObserver(timeObserver) }
        timeObserver = nil
        player.pause()
        player.replaceCurrentItem(with: nil)
    }
}
