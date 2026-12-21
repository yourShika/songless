import OpenMusicCore
import SwiftUI

// MARK: Lyrics Style

/// Settings › Now Playing › Lyrics Style: how the full lyrics move from line to line.
enum LyricsStyle: String, CaseIterable, Identifiable {
    case classic, glow, focus, bounce, wave

    var id: String { rawValue }

    var title: LocalizedStringKey {
        switch self {
        case .classic: "Classic"
        case .glow: "Glow"
        case .focus: "Focus"
        case .bounce: "Bounce"
        case .wave: "Wave"
        }
    }

    var detail: LocalizedStringKey {
        switch self {
        case .classic: "The sung line lights up, the others dim."
        case .glow: "The sung line glows in the song's color."
        case .focus: "The sung line grows, the others blur the further away they are."
        case .bounce: "Each new line springs up."
        case .wave: "The words of each new line rise one after another."
        }
    }

    /// With Reduce Motion: fades and color, nothing that moves.
    func calmed(_ reduceMotion: Bool) -> LyricsStyle {
        reduceMotion && (self == .bounce || self == .wave) ? .classic : self
    }
}

/// Words in lines that wrap like text: left-aligned for the lyrics, centered for karaoke. Each word is its own view,
/// so it can move (Wave) or fill (karaoke) on its own.
struct FlowLayout: Layout {
    var centered = false
    var spacing: CGFloat
    var lineSpacing: CGFloat = 0

    private struct Row {
        var indices: [Int] = []
        var width: CGFloat = 0
        var height: CGFloat = 0
    }

    private func rows(_ maxWidth: CGFloat, _ subviews: Subviews) -> [Row] {
        var rows: [Row] = []
        var row = Row()
        for i in subviews.indices {
            let size = subviews[i].sizeThatFits(.unspecified)
            let width = min(size.width, maxWidth)
            let needed = row.indices.isEmpty ? width : row.width + spacing + width
            if needed > maxWidth, !row.indices.isEmpty {
                rows.append(row)
                row = Row()
            }
            row.width = row.indices.isEmpty ? width : row.width + spacing + width
            row.height = max(row.height, size.height)
            row.indices.append(i)
        }
        if !row.indices.isEmpty { rows.append(row) }
        return rows
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let maxWidth = proposal.width ?? .infinity
        let rows = rows(maxWidth, subviews)
        let height = rows.map(\.height).reduce(0, +) + lineSpacing * CGFloat(max(0, rows.count - 1))
        let widest = rows.map(\.width).max() ?? 0
        return CGSize(width: maxWidth.isFinite ? maxWidth : widest, height: height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var y = bounds.minY
        for row in rows(bounds.width, subviews) {
            var x = centered ? bounds.minX + (bounds.width - row.width) / 2 : bounds.minX
            for i in row.indices {
                let size = subviews[i].sizeThatFits(.unspecified)
                let width = min(size.width, bounds.width)
                subviews[i].place(at: CGPoint(x: x, y: y + (row.height - size.height) / 2), anchor: .topLeading,
                                  proposal: ProposedViewSize(width: width, height: size.height))
                x += width + spacing
            }
            y += row.height + lineSpacing
        }
    }
}

/// Settings › Now Playing › Lyrics Size and Lyrics Alignment: the same choices as on Windows and Android.
enum LyricsLook {
    static let sizeKey = "lyrics.size"
    static let alignKey = "lyrics.align"
    static let sizes = ["small", "medium", "large", "huge"]

    /// The size against Medium, the size the lyrics always had.
    static func scale(_ choice: String) -> CGFloat {
        switch choice {
        case "small": 0.82
        case "large": 1.18
        case "huge": 1.36
        default: 1
        }
    }
}

/// Wave: the line's words, which rise one after another when it becomes the sung line.
struct WaveWords: View {
    let text: String
    let risen: Bool
    let spacing: CGFloat
    var centered = false

    var body: some View {
        let words = text.split(separator: " ").map(String.init)
        FlowLayout(centered: centered, spacing: spacing, lineSpacing: 2) {
            ForEach(words.indices, id: \.self) { i in
                Text(words[i])
                    .opacity(risen ? 1 : 0.7)
                    .offset(y: risen ? 0 : 7)
                    .animation(.spring(response: 0.45, dampingFraction: 0.6).delay(risen ? Double(min(i, 14)) * 0.055 : 0), value: risen)
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text(verbatim: text))
    }
}

/// Bounce: the springy hop of a line that just became the sung one.
struct BounceMotion {
    var scale: CGFloat = 1
    var lift: CGFloat = 0
}

// MARK: Settings › Lyrics Style

struct LyricsStyleSettingsPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Form {
            Section {
                LyricsStylePreview(style: model.lyricsStyle)
                    .listRowInsets(EdgeInsets())
            }
            Section {
                ForEach(LyricsStyle.allCases) { style in
                    Button {
                        withAnimation(.smooth(duration: 0.3)) { model.lyricsStyle = style }
                    } label: {
                        HStack(spacing: 14) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(style.title).foregroundStyle(.primary)
                                Text(style.detail).font(.footnote).foregroundStyle(.secondaryText)
                            }
                            Spacer()
                            if model.lyricsStyle == style {
                                Image(systemName: "checkmark").font(.body.weight(.semibold)).foregroundStyle(.tint)
                            }
                        }
                        .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                    .accessibilityAddTraits(model.lyricsStyle == style ? .isSelected : [])
                }
            } footer: {
                Text("With Reduce Motion on, Bounce and Wave fade like Classic. Karaoke, in the full lyrics, fills each line word by word in any style.")
            }
        }
        .navigationTitle("Lyrics Style")
    }
}

/// A few made-up lines on a dark card, sung over and over in the chosen style.
private struct LyricsStylePreview: View {
    let style: LyricsStyle
    @State private var active = 0
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private static let accent = Color(red: 1.0, green: 0.56, blue: 0.38)

    private var lines: [String] {
        [String(localized: "City lights are calling", bundle: .app),
         String(localized: "We run until the morning", bundle: .app),
         String(localized: "Every word a little louder", bundle: .app),
         String(localized: "Sing it back to me", bundle: .app)]
    }

    var body: some View {
        let lines = lines
        let shown = style.calmed(reduceMotion)
        VStack(alignment: .leading, spacing: 14) {
            ForEach(lines.indices, id: \.self) { i in
                LyricRow(text: lines[i], emphasis: LyricRow.Emphasis(i, active: active),
                         blur: LyricRow.blur(distance: abs(i - active), style: shown), style: shown,
                         accent: Self.accent, compact: true) {}
                    .allowsHitTesting(false)
            }
        }
        .padding(.horizontal, 22)
        .padding(.vertical, 24)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background {
            LinearGradient(colors: [Color(red: 0.22, green: 0.12, blue: 0.20), Color(red: 0.07, green: 0.09, blue: 0.16)],
                           startPoint: .topLeading, endPoint: .bottomTrailing)
        }
        .environment(\.colorScheme, .dark)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text("Preview"))
        .task {
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(1.8))
                if Task.isCancelled { return }
                active = (active + 1) % lines.count
            }
        }
    }
}

// MARK: Karaoke

/// When each word of a line fills, from the lyrics' own word times (enhanced LRC) or, without them, spread over
/// the line by syllables and ending a little before the next line.
enum KaraokeTiming {
    struct Piece: Equatable {
        let start: TimeInterval
        let end: TimeInterval
        /// The piece's part of its word's letters.
        let share: Double
    }

    struct Word: Equatable {
        let text: String
        let pieces: [Piece]

        /// 0 before the word, 1 once sung.
        func progress(at time: TimeInterval) -> Double {
            pieces.reduce(0) { sum, piece in
                let span = max(0.01, piece.end - piece.start)
                return sum + piece.share * min(1, max(0, (time - piece.start) / span))
            }
        }
    }

    struct Line: Equatable {
        let words: [Word]
        /// From the lyrics' word times, not estimated.
        let timed: Bool
    }

    /// One entry per lyric line; nil for lines without a time.
    static func lines(_ lyrics: Lyrics) -> [Line?] {
        let lines = lyrics.lines
        return lines.indices.map { i in
            guard let start = lines[i].time else { return nil }
            let next = lines[(i + 1)...].lazy.compactMap(\.time).first { $0 > start }
            return line(lines[i], start: start, next: next)
        }
    }

    static func line(_ line: LyricLine, start: TimeInterval, next: TimeInterval?) -> Line {
        if let words = line.words, !words.isEmpty {
            return timed(words, end: line.end, next: next)
        }
        return estimated(line.text, start: start, next: next)
    }

    /// Without word times: each word gets a share of the line's time by its syllables (and a little by its length).
    static func estimated(_ text: String, start: TimeInterval, next: TimeInterval?) -> Line {
        let words = text.split(separator: " ").map(String.init)
        guard !words.isEmpty else { return Line(words: [], timed: false) }
        let syllables = words.map(Self.syllables)
        let weights = zip(words, syllables).map { Double($1) + 0.15 * Double($0.count) }
        let total = weights.reduce(0, +)
        // About as fast as a line is sung; never past a moment before the next line.
        let natural = Double(syllables.reduce(0, +)) * 0.42 + 0.3
        var duration = natural
        if let next {
            let available = next - start
            duration = max(0.25, min(available - min(0.6, available * 0.15), natural))
        }
        var time = start
        let pieces: [Word] = zip(words, weights).map { word, weight in
            let length = duration * weight / total
            defer { time += length }
            return Word(text: word, pieces: [Piece(start: time, end: time + length, share: 1)])
        }
        return Line(words: pieces, timed: false)
    }

    /// From word (or syllable) times: pieces up to a space make one word on screen.
    static func timed(_ pieces: [LyricWord], end: TimeInterval?, next: TimeInterval?) -> Line {
        var words: [Word] = []
        var current: [(text: String, start: TimeInterval, end: TimeInterval)] = []
        for (i, piece) in pieces.enumerated() {
            let pieceEnd: TimeInterval
            if i + 1 < pieces.count {
                pieceEnd = pieces[i + 1].time
            } else if let end {
                pieceEnd = end
            } else {
                let guess = piece.time + Double(syllables(piece.text)) * 0.42 + 0.2
                pieceEnd = next.map { min(guess, $0 - 0.1) } ?? guess
            }
            current.append((piece.text, piece.time, max(piece.time + 0.05, pieceEnd)))
            let breaks = piece.text.last?.isWhitespace ?? false
            if breaks || i + 1 == pieces.count {
                let text = current.map(\.text).joined().trimmingCharacters(in: .whitespaces)
                if !text.isEmpty {
                    let letters = Double(max(1, current.map { $0.text.trimmingCharacters(in: .whitespaces).count }.reduce(0, +)))
                    words.append(Word(text: text, pieces: current.map {
                        Piece(start: $0.start, end: $0.end, share: Double($0.text.trimmingCharacters(in: .whitespaces).count) / letters)
                    }))
                }
                current = []
            }
        }
        return Line(words: words, timed: true)
    }

    /// A rough syllable count: groups of vowels in Latin-script words, each character in Chinese, Japanese or Korean.
    static func syllables(_ word: String) -> Int {
        let cjk = word.unicodeScalars.filter {
            (0x3040...0x30FF).contains($0.value) || (0x4E00...0x9FFF).contains($0.value) || (0xAC00...0xD7AF).contains($0.value)
        }.count
        if cjk > 0 { return cjk }
        let vowels = Set("aeiouyäöüàáâãåæèéêëìíîïòóôõøùúûýąęœ")
        var count = 0
        var inVowel = false
        for c in word.lowercased() {
            let v = vowels.contains(c)
            if v && !inVowel { count += 1 }
            inVowel = v
        }
        let lower = word.lowercased().filter(\.isLetter)
        if count > 1, lower.hasSuffix("e"), !lower.hasSuffix("le"), !lower.hasSuffix("ee") { count -= 1 }
        return max(1, count)
    }
}

/// Karaoke: the sung line large and centered, filling word by word from left to right in the song's color, the next
/// line below it. Follows the playback time smoothly between the player's half-second ticks.
struct KaraokeLyrics: View {
    let lyrics: Lyrics
    /// The translation of each line.
    let below: [String?]?
    let track: Track
    let accent: Color
    private let timing: [KaraokeTiming.Line?]
    private let cues: [(index: Int, time: TimeInterval)]
    @Environment(AppModel.self) private var model
    /// Another device's song: its clock, and no Reduce Vocals (the sound is there).
    @Environment(\.remoteClock) private var remote
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    /// The last time the player reported, and when.
    @State private var anchorTime: TimeInterval = 0
    @State private var anchorDate = Date()
    @ScaledMetric(relativeTo: .largeTitle) private var size: CGFloat = 36

    init(lyrics: Lyrics, below: [String?]? = nil, track: Track, accent: Color) {
        self.lyrics = lyrics
        self.below = below
        self.track = track
        self.accent = accent
        timing = KaraokeTiming.lines(lyrics)
        cues = lyrics.lines.enumerated().compactMap { i, line in line.time.map { (i, $0) } }
    }

    var body: some View {
        let playing = remote?.isPlaying ?? (model.player.state == .playing)
        VStack(spacing: 0) {
            TimelineView(.animation(minimumInterval: 1.0 / 30, paused: !playing)) { context in
                let now = estimate(at: context.date, playing: playing)
                stage(at: now)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            if remote == nil {
                ReduceVocalsControl(track: track)
                    .padding(.bottom, 10)
            }
        }
        .onAppear { anchor(time) }
        .onChange(of: time) { _, time in anchor(time) }
        .onChange(of: playing) { _, _ in anchor(time) }
    }

    private var time: TimeInterval { remote?.currentTime ?? model.player.currentTime }

    private func anchor(_ time: TimeInterval) {
        anchorTime = time
        anchorDate = Date()
    }

    /// The player's time moves in half-second steps; between them, the clock carries it on (at most a second).
    private func estimate(at date: Date, playing: Bool) -> TimeInterval {
        guard playing else { return anchorTime }
        return anchorTime + min(1, max(0, date.timeIntervalSince(anchorDate))) * (remote?.rate ?? model.player.heardRate)
    }

    /// The line sung at `time`: a tenth of a second early, so its first word starts filling on the beat.
    private func line(at time: TimeInterval) -> Int? {
        let now = time + 0.1
        var low = 0, high = cues.count
        while low < high {
            let mid = (low + high) / 2
            if cues[mid].time <= now { low = mid + 1 } else { high = mid }
        }
        return low > 0 ? cues[low - 1].index : nil
    }

    private func stage(at now: TimeInterval) -> some View {
        let index = line(at: now)
        let nextIndex = lyrics.lines.indices.dropFirst((index ?? -1) + 1).first { !lyrics.lines[$0].text.isEmpty }
        return VStack(spacing: 30) {
            ZStack {
                if let index, let line = timing[index], !line.words.isEmpty {
                    VStack(spacing: 10) {
                        KaraokeLine(line: line, now: now, accent: accent, size: size)
                        if let text = below?[index] {
                            Text(verbatim: text)
                                .font(.system(size: size * 0.55, weight: .semibold))
                                .multilineTextAlignment(.center)
                                .foregroundStyle(.white.opacity(0.8))
                        }
                    }
                        .id(index)
                        .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 24)))
                } else {
                    Text(verbatim: "♪")
                        .font(.system(size: size, weight: .heavy))
                        .foregroundStyle(.white.opacity(0.6))
                        .id(-1 - (index ?? -1))
                        .transition(.opacity)
                }
            }
            .frame(maxWidth: .infinity)
            ZStack {
                if let nextIndex {
                    Text(lyrics.lines[nextIndex].text)
                        .font(.system(size: size * 0.6, weight: .bold))
                        .multilineTextAlignment(.center)
                        .foregroundStyle(.white.opacity(0.5))
                        .id(nextIndex)
                        .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 16)))
                }
            }
            .frame(maxWidth: .infinity)
        }
        .padding(.horizontal, 4)
        .animation(.smooth(duration: 0.35), value: index)
    }
}

/// The sung line: each word white until it's sung, then filled with the song's color from its left edge.
private struct KaraokeLine: View {
    let line: KaraokeTiming.Line
    let now: TimeInterval
    let accent: Color
    let size: CGFloat

    var body: some View {
        FlowLayout(centered: true, spacing: size * 0.27, lineSpacing: size * 0.1) {
            ForEach(line.words.indices, id: \.self) { i in
                let word = line.words[i]
                let progress = word.progress(at: now)
                Text(word.text)
                    .foregroundStyle(.white.opacity(0.55))
                    .overlay {
                        if progress > 0 {
                            Text(word.text)
                                .foregroundStyle(accent)
                                .mask { Self.sweep(progress) }
                        }
                    }
            }
        }
        .font(.system(size: size, weight: .heavy))
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text(verbatim: line.words.map(\.text).joined(separator: " ")))
    }

    /// Opaque up to the sung part, then a short soft edge.
    private static func sweep(_ progress: Double) -> LinearGradient {
        let edge = 0.14
        let to = min(1, progress * (1 + edge))
        let from = max(0, to - edge)
        return LinearGradient(stops: [.init(color: .black, location: from), .init(color: .clear, location: progress >= 1 ? 1 : to)],
                              startPoint: .leading, endPoint: .trailing)
    }
}

/// Karaoke's experimental Reduce Vocals slider (`VocalReduction`): only for songs Songless plays itself.
private struct ReduceVocalsControl: View {
    let track: Track

    var body: some View {
        let vocals = VocalReduction.shared
        let status = vocals.status(for: track.id)
        let blocked = blockReason(status)
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                Image(systemName: "mic.slash")
                Text("Reduce Vocals").font(.subheadline.weight(.semibold))
                Text("Experimental")
                    .font(.caption2.weight(.bold))
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(.white.opacity(0.16), in: .capsule)
                Spacer()
                if blocked == nil {
                    Text(verbatim: "\(Int((vocals.amount * 100).rounded())) %")
                        .font(.subheadline.monospacedDigit())
                        .foregroundStyle(.white.opacity(0.7))
                }
            }
            Slider(value: Binding(get: { vocals.amount }, set: { vocals.amount = $0 }), in: 0...1)
                .disabled(blocked != nil)
                .accessibilityLabel(Text("Reduce Vocals"))
            if let blocked {
                Text(blocked).font(.caption).foregroundStyle(.white.opacity(0.65))
            } else if status == .switching {
                Text("Preparing the song…").font(.caption).foregroundStyle(.white.opacity(0.65))
            } else if vocals.amount > 0 {
                Text("Lowers what's sung in the middle of the mix. Works best on studio recordings.")
                    .font(.caption).foregroundStyle(.white.opacity(0.65))
            }
        }
        .opacity(blocked == nil ? 1 : 0.7)
    }

    private func blockReason(_ status: VocalReduction.Status) -> LocalizedStringKey? {
        if track.provider == .spotify { return "Spotify plays in the Spotify app, where Songless can't change the sound." }
        if track.provider == .soundcloud, DownloadStore.shared.playableStream(for: track) == nil {
            return "SoundCloud only streams in a format the filter can't reach. Download the song to use it."
        }
        if status == .unavailable { return "Reduce Vocals doesn't work with this song." }
        return nil
    }
}

/// The karaoke switch at the top of the full lyrics.
struct KaraokeButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Button {
            withAnimation(.smooth(duration: 0.35)) { model.karaoke.toggle() }
        } label: {
            Image(systemName: model.karaoke ? "music.mic.circle.fill" : "music.mic.circle")
                .font(.system(size: 26, weight: .semibold))
                .symbolRenderingMode(.hierarchical)
                .frame(width: 44, height: 44)
                .contentShape(.rect)
        }
        .buttonStyle(PressScale())
        .accessibilityLabel(Text("Karaoke"))
        .accessibilityAddTraits(model.karaoke ? .isSelected : [])
    }
}
