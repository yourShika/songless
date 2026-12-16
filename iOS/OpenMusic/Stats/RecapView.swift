import OpenMusicCore
import SwiftUI

/// The Recap of a year: its listening from every service as a story of full-screen pages that play on their own, with
/// snippets of the songs it names behind them. Each time a little different (`RecapMix`): another order, other words,
/// colors and songs. Tap right for the next page, left for the last one, hold to pause, or stop it with the button at
/// the top. With VoiceOver nothing turns on its own.
struct RecapView: View {
    let numbers: RecapNumbers
    @State private var mix: RecapMix
    /// Snippets behind the pages; off with the speaker button.
    @AppStorage("recap.sound") private var sound = true
    @State private var preview: PreviewPlayer?
    @Environment(\.dismiss) private var dismiss
    @Environment(AppModel.self) private var model
    @State private var index = 0
    @State private var progress: Double = 0
    /// A finger rests on the page.
    @State private var held = false
    /// Stopped with the button, or by playing something from here.
    @State private var stopped = false
    @State private var shareImage: Image?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver

    init(numbers: RecapNumbers) {
        self.numbers = numbers
        _mix = State(initialValue: RecapMix(numbers, seed: .random(in: 1...UInt64.max), paletteCount: Self.palettes.count) { !$0.isImportedName })
    }

    /// Each page's colors, top left first (a 3 × 3 mesh).
    static let palettes: [[Color]] = [
        [.indigo, .purple, .pink, .blue, .purple, .pink, .cyan, .indigo, .purple],
        [.teal, .cyan, .blue, .mint, .teal, .indigo, .green, .teal, .blue],
        [.orange, .red, .pink, .yellow, .orange, .red, .orange, .pink, .purple],
        [.pink, .purple, .indigo, .red, .pink, .purple, .orange, .red, .pink],
        [.blue, .indigo, .purple, .cyan, .blue, .indigo, .teal, .blue, .purple],
        [.green, .mint, .teal, .green, .teal, .cyan, .mint, .green, .blue],
        [.red, .orange, .yellow, .pink, .red, .orange, .purple, .pink, .red],
        [.cyan, .blue, .indigo, .teal, .cyan, .purple, .blue, .indigo, .pink],
    ]

    private var span: RecapSpan { numbers.span }
    private var stats: ListeningStats { numbers.stats }
    private var pages: [RecapPage] { mix.pages }
    /// Which wording and move the page shows.
    private var variant: Int { mix.variants[min(index, mix.variants.count - 1)] }
    private func pick<T>(_ options: T...) -> T { options[variant % options.count] }
    private var page: RecapPage { pages[min(index, pages.count - 1)] }

    /// Not only songs an import names without an id.
    private var hasPlayableSongs: Bool { stats.topSongs.contains { !$0.track.isImportedName } }
    private static let length: Double = 7

    var body: some View {
        ZStack {
            RecapMesh(colors: Self.palettes[mix.palettes[index % mix.palettes.count] % Self.palettes.count], moving: !reduceMotion)
                .animation(.easeInOut(duration: 1.2), value: index)
            RecapOrbs(seed: variant, moving: !reduceMotion)
                .animation(.easeInOut(duration: 1.6), value: index)
            Color.black.opacity(0.18).ignoresSafeArea()
            if page == .summary, !reduceMotion { RecapConfetti(seed: variant).id(index) }
            content(page)
                .id(index)
                .transition(pageTransition)
                .padding(.horizontal, 28)
                .padding(.top, 70)
                .padding(.bottom, 40)
            VStack(spacing: 12) {
                progressBars
                HStack {
                    Text(verbatim: "Songless · \(span.title)").font(.footnote.weight(.bold)).opacity(0.8)
                    Spacer()
                    if hasPlayableSongs {
                        Button { toggleSound() } label: {
                            Image(systemName: sound ? "speaker.wave.2.fill" : "speaker.slash.fill").font(.headline).frame(width: 40, height: 40)
                                .background(.ultraThinMaterial, in: .circle)
                                .frame(width: 44, height: 44)
                                .contentShape(.circle)
                        }
                        .accessibilityLabel(sound ? "Snippets Off" : "Snippets On")
                    }
                    if !voiceOver {
                        Button { stopped.toggle() } label: {
                            Image(systemName: stopped ? "play.fill" : "pause.fill").font(.headline).frame(width: 40, height: 40)
                                .background(.ultraThinMaterial, in: .circle)
                                .frame(width: 44, height: 44)
                                .contentShape(.circle)
                        }
                        .accessibilityLabel(stopped ? "Continue" : "Pause")
                    }
                    Button { dismiss() } label: {
                        Image(systemName: "xmark").font(.headline).frame(width: 40, height: 40)
                            .background(.ultraThinMaterial, in: .circle)
                            .frame(width: 44, height: 44)
                            .contentShape(.circle)
                    }
                    .accessibilityLabel("Close")
                }
                Spacer()
            }
            .padding(.horizontal, 16)
            .padding(.top, 8)
        }
        .foregroundStyle(.white)
        .contentShape(.rect)
        .onTapGesture(coordinateSpace: .local) { location in
            let width = UIScreen.main.bounds.width
            if location.x < width * 0.3 { go(-1) } else { go(1) }
        }
        .onLongPressGesture(minimumDuration: 0.25, perform: {}, onPressingChanged: { held = $0 })
        .task(id: index) {
            progress = 0
            let tick = 1.0 / 30
            while progress < 1 {
                try? await Task.sleep(for: .seconds(tick))
                guard !Task.isCancelled else { return }
                if !held, !stopped, !voiceOver { progress += tick / Self.length }
            }
            if index < pages.count - 1 { go(1) }
        }
        .onChange(of: index, initial: true) { playSnippet() }
        .onDisappear { preview?.close() }
        .accessibilityAction(named: Text("Next Page")) { go(1) }
        .accessibilityAction(named: Text("Previous Page")) { go(-1) }
        .statusBarHidden()
        .sensoryFeedback(.selection, trigger: index)
    }

    /// Pages come in a little differently each time.
    private var pageTransition: AnyTransition {
        if reduceMotion { return .opacity }
        return switch variant % 3 {
        case 0: .asymmetric(insertion: .opacity.combined(with: .scale(scale: 1.06)), removal: .opacity.combined(with: .scale(scale: 0.94)))
        case 1: .asymmetric(insertion: .opacity.combined(with: .move(edge: .trailing)), removal: .opacity.combined(with: .move(edge: .leading)))
        default: .asymmetric(insertion: .opacity.combined(with: .offset(y: 80)).combined(with: .scale(scale: 0.92)),
                             removal: .opacity.combined(with: .offset(y: -80)))
        }
    }

    /// The page's song, unless it plays already.
    private func playSnippet() {
        guard sound, mix.songs.indices.contains(index), let song = mix.songs[index] else { return }
        let preview = preview ?? {
            let made = PreviewPlayer(model: model)
            made.holdsMain = true
            self.preview = made
            return made
        }()
        guard preview.playing != song.id, preview.loading != song.id else { return }
        preview.start(song)
    }

    private func toggleSound() {
        sound.toggle()
        if sound { playSnippet() } else { preview?.close() }
    }

    /// Playing something from here: the snippets stop, and the music they paused stays paused.
    private func play(_ tracks: [Track], title: String) {
        stopped = true
        preview?.release()
        model.play(tracks, from: PlaybackContext(kind: .other, id: "recap", title: title))
    }

    private func go(_ step: Int) {
        let next = index + step
        guard next >= 0, next < pages.count else {
            if next < 0 { progress = 0 }
            return
        }
        withAnimation(.smooth(duration: 0.5)) { index = next }
    }

    private var progressBars: some View {
        HStack(spacing: 4) {
            ForEach(pages.indices, id: \.self) { i in
                GeometryReader { geo in
                    Capsule().fill(.white.opacity(0.3))
                        .overlay(alignment: .leading) {
                            Capsule().fill(.white)
                                .frame(width: geo.size.width * (i < index ? 1 : i == index ? progress : 0))
                        }
                }
                .frame(height: 3)
            }
        }
        .accessibilityHidden(true)
    }

    @ViewBuilder
    private func content(_ page: RecapPage) -> some View {
        switch page {
        case .intro: intro
        case .minutes: minutes
        case .services: services
        case .topArtist: topArtist
        case .artists: artists
        case .topSong: topSong
        case .songs: songs
        case .clock: clock
        case .discoveries: discoveries
        case .months: months
        case .days: days
        case .summary: summary
        case .firstSong: firstSong
        case .onRepeat: onRepeat
        }
    }

    // MARK: Pages

    private var intro: some View {
        VStack(spacing: 18) {
            Spacer()
            Rise(0) { pick(Text("Your"), Text("Press play on")).font(.title.weight(.bold)) }
            Rise(0.15) {
                Text(verbatim: span.bigTitle)
                    .font(.system(size: span.kind == .year ? 110 : 76, weight: .black, design: .rounded))
                    .minimumScaleFactor(0.5)
                    .lineLimit(1)
            }
            Rise(0.35) { pick(Text("in music"), Text("one more time")).font(.title.weight(.bold)) }
            Spacer()
            Rise(0.7) {
                Text("Everything you played in Songless, from YouTube Music, Spotify and SoundCloud together.")
                    .font(.headline)
                    .multilineTextAlignment(.center)
                    .opacity(0.85)
            }
        }
    }

    private var minutes: some View {
        VStack(alignment: .leading, spacing: 16) {
            Spacer()
            Rise(0) { pick(Text("This year you listened for"), Text("All together you listened for")).font(.title2.weight(.bold)) }
            Rise(0.2) {
                CountUp(target: stats.minutes, duration: 2.2, delay: 0.3)
                    .font(.system(size: 84, weight: .black, design: .rounded))
                    .minimumScaleFactor(0.4)
                    .lineLimit(1)
            }
            Rise(0.4) { Text("[label] \(stats.minutes) minutes").font(.largeTitle.weight(.heavy)) }
            if span.kind == .year {
                Rise(1.6) {
                    let days = Double(stats.minutes) / 1440
                    (days >= 1 ? Text("That's \(days.formatted(.number.precision(.fractionLength(1)).locale(AppLanguage.locale))) days of music.")
                               : Text("That's \(stats.minutes / 60) hours of music."))
                        .font(.title3.weight(.semibold))
                        .opacity(0.85)
                }
            } else if let compared = numbers.compared {
                Rise(1.6) { Text(verbatim: compared).font(.title3.weight(.semibold)).opacity(0.85) }
            }
            Rise(2.0) {
                Text("\(stats.plays) plays · \(stats.songs) different songs").font(.headline).opacity(0.75)
            }
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var services: some View {
        VStack(alignment: .leading, spacing: 22) {
            Spacer()
            Rise(0) { Text("One app, every service").font(.largeTitle.weight(.heavy)) }
            if let first = stats.services.first {
                Rise(0.2) {
                    Text("Most of your music came from \(first.0.displayName).").font(.title3.weight(.semibold)).opacity(0.85)
                }
            }
            Rise(0.4) {
                ServiceBars(services: stats.services, onDark: true, delay: 0.6)
                    .padding(18)
                    .background(.ultraThinMaterial.opacity(0.7), in: .rect(cornerRadius: 20))
                    .environment(\.colorScheme, .dark)
            }
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var topArtist: some View {
        let artist = stats.topArtists[0]
        return VStack(spacing: 20) {
            Spacer()
            Rise(0) { pick(Text("Your top artist"), Text("The artist you came back to most")).font(.title2.weight(.bold)).opacity(0.9)
                .multilineTextAlignment(.center) }
            Spin(delay: 0.2) {
                ArtworkView(artwork: artist.artwork, points: 230, placeholder: "music.mic")
                    .frame(width: 230, height: 230)
                    .clipShape(.circle)
                    .shadow(color: .black.opacity(0.35), radius: 30, y: 14)
            }
            Rise(0.7) {
                Text(artist.name)
                    .font(.system(size: 40, weight: .black, design: .rounded))
                    .multilineTextAlignment(.center)
                    .minimumScaleFactor(0.5)
                    .lineLimit(2)
            }
            Rise(1.0) {
                Text("\(artist.plays) plays · \(artist.minutes) minutes").font(.headline).opacity(0.85)
            }
            Spacer()
        }
    }

    private var artists: some View {
        VStack(alignment: .leading, spacing: 14) {
            Spacer()
            Rise(0) { pick(Text("Your top artists"), Text("Who you listened to most")).font(.largeTitle.weight(.heavy)) }
            ForEach(Array(stats.topArtists.prefix(5).enumerated()), id: \.element.id) { i, artist in
                Rise(0.25 + Double(i) * 0.18, from: variant % 2 == 0 ? .trailing : .leading) {
                    HStack(spacing: 14) {
                        Text("\(i + 1)").font(.title.weight(.black).monospacedDigit()).frame(width: 30)
                        ArtworkView(artwork: artist.artwork, points: 58, placeholder: "music.mic")
                            .frame(width: 58, height: 58)
                            .clipShape(.circle)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(artist.name).font(.title3.weight(.bold)).lineLimit(1)
                            Text("\(artist.plays) plays").font(.subheadline).opacity(0.75)
                        }
                    }
                }
            }
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var topSong: some View {
        let song = stats.topSongs[0]
        return VStack(spacing: 20) {
            Spacer()
            Rise(0) { pick(Text(songTitle), Text("One song stood out")).font(.title2.weight(.bold)).opacity(0.9) }
            Vinyl(artwork: song.track.artwork, delay: 0.2)
            Rise(0.8) {
                VStack(spacing: 6) {
                    Text(song.track.displayTitle)
                        .font(.system(size: 34, weight: .black, design: .rounded))
                        .multilineTextAlignment(.center)
                        .lineLimit(2)
                        .minimumScaleFactor(0.5)
                    Text(song.track.artistLine).font(.title3.weight(.semibold)).opacity(0.85).lineLimit(1)
                }
            }
            Rise(1.1) {
                Text("You played it \(song.plays) times.").font(.headline).opacity(0.85)
            }
            // A song an import only names can't be played.
            if !song.track.isImportedName {
                Rise(1.3) {
                    Button {
                        play([song.track], title: String(localized: "Recap", bundle: .app))
                    } label: {
                        Label("Play", systemImage: "play.fill").font(.headline).padding(.horizontal, 22).padding(.vertical, 12)
                            .background(.white.opacity(0.2), in: .capsule)
                    }
                    .buttonStyle(PressScale())
                }
            }
            Spacer()
        }
    }

    private var songTitle: LocalizedStringKey {
        switch span.kind {
        case .year: "Your song of the year"
        case .month: "Your song of the month"
        case .week: "Your song of the week"
        }
    }

    private var songs: some View {
        VStack(alignment: .leading, spacing: 14) {
            Spacer()
            Rise(0) { pick(Text("Your top songs"), Text("The songs that carried your year")).font(.largeTitle.weight(.heavy)) }
            ForEach(Array(stats.topSongs.prefix(5).enumerated()), id: \.element.id) { i, song in
                Rise(0.25 + Double(i) * 0.18, from: variant % 2 == 0 ? .leading : .trailing) {
                    HStack(spacing: 14) {
                        Text("\(i + 1)").font(.title.weight(.black).monospacedDigit()).frame(width: 30)
                        ArtworkView(artwork: song.track.artwork, points: 58)
                            .frame(width: 58, height: 58)
                            .clipShape(.rect(cornerRadius: 8))
                        VStack(alignment: .leading, spacing: 2) {
                            Text(song.track.displayTitle).font(.title3.weight(.bold)).lineLimit(1)
                            Text(song.track.artistLine).font(.subheadline).opacity(0.75).lineLimit(1)
                        }
                    }
                }
            }
            if hasPlayableSongs {
                Rise(1.4) {
                    Button {
                        play(stats.topSongs.map(\.track), title: String(localized: "Recap \(span.title)", bundle: .app))
                    } label: {
                        Label("Play Your Top Songs", systemImage: "play.fill").font(.headline).padding(.horizontal, 20).padding(.vertical, 12)
                            .background(.white.opacity(0.2), in: .capsule)
                    }
                    .buttonStyle(PressScale())
                }
            }
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var clock: some View {
        let peak = stats.hours.indices.max { stats.hours[$0] < stats.hours[$1] } ?? 0
        return VStack(alignment: .leading, spacing: 20) {
            Spacer()
            Rise(0) { Text(kindTitle(peak)).font(.system(size: 46, weight: .black, design: .rounded)) }
            Rise(0.2) { Text(listenerKind(stats.hours)).font(.title3.weight(.semibold)).opacity(0.85) }
            Rise(0.4) {
                HourChart(hours: stats.hours, color: .white, delay: 0.5)
                    .frame(height: 170)
                    .environment(\.colorScheme, .dark)
            }
            Rise(1.5) {
                Text("Most played at \(hourText(peak))").font(.headline).opacity(0.8)
            }
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var discoveries: some View {
        VStack(alignment: .leading, spacing: 26) {
            Spacer()
            Rise(0) { Text("New to you").font(.largeTitle.weight(.heavy)) }
            bigFact(delay: 0.2, value: stats.discoveries, label: "[label] \(stats.discoveries) songs you heard for the first time")
            if span.kind == .year || stats.streak >= 2 { bigFact(delay: 0.5, value: stats.streak, label: "[label] \(stats.streak) days in a row with music, your longest streak") }
            // A week and a month have their own page for the days.
            if span.kind == .year, let day = stats.busiestDay {
                Rise(0.8) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(day.date, format: .dateTime.day().month(.wide).locale(AppLanguage.locale)).font(.system(size: 36, weight: .black, design: .rounded))
                        Text("your biggest day: \(day.minutes) minutes").font(.headline).opacity(0.8)
                    }
                }
            }
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func bigFact(delay: Double, value: Int, label: LocalizedStringKey) -> some View {
        Rise(delay) {
            VStack(alignment: .leading, spacing: 2) {
                CountUp(target: value, duration: 1.2, delay: delay + 0.2)
                    .font(.system(size: 60, weight: .black, design: .rounded))
                Text(label).font(.headline).opacity(0.8)
            }
        }
    }

    private var months: some View {
        let best = stats.months.indices.max { stats.months[$0] < stats.months[$1] } ?? 0
        let most = max(1, stats.months.max() ?? 1)
        return VStack(alignment: .leading, spacing: 20) {
            Spacer()
            Rise(0) { Text("Your year, month by month").font(.largeTitle.weight(.heavy)) }
            Rise(0.2) {
                Text("\(RecapSpan.monthName(best)) was your biggest month.").font(.title3.weight(.semibold)).opacity(0.85)
            }
            MonthBars(values: stats.months, most: most, best: best, symbols: RecapSpan.monthLetters)
                .frame(height: 200)
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var days: some View {
        let best = numbers.bestDay ?? 0
        return VStack(alignment: .leading, spacing: 20) {
            Spacer()
            Rise(0) { (span.kind == .week ? Text("Your week, day by day") : Text("Your month, day by day")).font(.largeTitle.weight(.heavy)) }
            Rise(0.2) {
                Text("\(span.bestDayName(best)) was your biggest day: \(numbers.days[best]) minutes.").font(.title3.weight(.semibold)).opacity(0.85)
            }
            DayBars(values: numbers.days, best: best, label: span.dayLabel)
                .frame(height: 200)
            Spacer()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var summary: some View {
        VStack(spacing: 20) {
            Spacer(minLength: 0)
            Rise(0) {
                RecapCard(span: span, stats: stats)
                    .clipShape(.rect(cornerRadius: 26))
                    .shadow(color: .black.opacity(0.3), radius: 24, y: 12)
            }
            Rise(0.4) {
                HStack(spacing: 12) {
                    if let shareImage {
                        ShareLink(item: shareImage, preview: SharePreview(Text("Recap \(span.title)"), image: shareImage)) {
                            Label("Share", systemImage: "square.and.arrow.up").font(.headline).padding(.horizontal, 20).padding(.vertical, 12)
                                .background(.white, in: .capsule)
                                .foregroundStyle(.black)
                        }
                    }
                    if hasPlayableSongs || stats.topSongs.isEmpty {
                        Button {
                            play(stats.topSongs.map(\.track), title: String(localized: "Recap \(span.title)", bundle: .app))
                        } label: {
                            Label("Play", systemImage: "play.fill").font(.headline).padding(.horizontal, 20).padding(.vertical, 12)
                                .background(.white.opacity(0.2), in: .capsule)
                        }
                        .buttonStyle(PressScale())
                    }
                }
            }
            if hasPlayableSongs {
                Rise(0.5) {
                    Button {
                        model.saveTopSongs(stats, title: "\(String(localized: "Top Songs", bundle: .app)) \(span.title)")
                    } label: {
                        Label("Save as Playlist", systemImage: "text.badge.plus").font(.subheadline.weight(.semibold))
                            .frame(minHeight: 44).padding(.horizontal, 12)
                            .contentShape(.rect)
                    }
                    .buttonStyle(PressScale())
                }
            }
            Spacer(minLength: 0)
        }
        .task {
            let renderer = ImageRenderer(content: RecapCard(span: span, stats: stats).frame(width: 360).environment(\.locale, AppLanguage.locale))
            renderer.scale = 3
            if let image = renderer.uiImage { shareImage = Image(uiImage: image) }
        }
    }

    private var firstSong: some View {
        let song = numbers.firstSong
        return VStack(spacing: 20) {
            Spacer()
            Rise(0) { pick(Text("Your year began with"), Text("It all started with")).font(.title2.weight(.bold)).opacity(0.9) }
            Spin(delay: 0.2) {
                ArtworkView(artwork: song?.artwork, points: 220)
                    .frame(width: 220, height: 220)
                    .clipShape(.rect(cornerRadius: 16))
                    .shadow(color: .black.opacity(0.35), radius: 26, y: 12)
            }
            Rise(0.8) {
                VStack(spacing: 6) {
                    Text(song?.displayTitle ?? "")
                        .font(.system(size: 34, weight: .black, design: .rounded))
                        .multilineTextAlignment(.center)
                        .lineLimit(2)
                        .minimumScaleFactor(0.5)
                    Text(song?.artistLine ?? "").font(.title3.weight(.semibold)).opacity(0.85).lineLimit(1)
                }
            }
            Spacer()
        }
    }

    private var onRepeat: some View {
        let repeated = numbers.onRepeat
        return VStack(spacing: 22) {
            Spacer()
            Rise(0) { Text("On repeat").font(.system(size: 52, weight: .black, design: .rounded)) }
            RepeatStack(artwork: repeated?.track.artwork, copies: min(repeated?.plays ?? 3, 5), delay: 0.25)
            Rise(0.9) {
                VStack(spacing: 6) {
                    Text(repeated?.track.displayTitle ?? "")
                        .font(.system(size: 30, weight: .black, design: .rounded))
                        .multilineTextAlignment(.center)
                        .lineLimit(2)
                        .minimumScaleFactor(0.5)
                    Text(repeated?.track.artistLine ?? "").font(.title3.weight(.semibold)).opacity(0.85).lineLimit(1)
                }
            }
            if let repeated {
                Rise(1.2) {
                    VStack(spacing: 2) {
                        HStack(alignment: .firstTextBaseline, spacing: 2) {
                            CountUp(target: repeated.plays, duration: 0.8, delay: 1.2)
                            Text(verbatim: "×")
                        }
                        .font(.system(size: 54, weight: .black, design: .rounded))
                        Text("played on \(repeated.day.formatted(.dateTime.day().month(.wide).locale(AppLanguage.locale)))")
                            .font(.headline)
                            .opacity(0.85)
                    }
                }
            }
            Spacer()
        }
    }

    private func kindTitle(_ peak: Int) -> LocalizedStringKey {
        switch peak {
        case 5..<10: "Early Bird"
        case 10..<17: "Daytime Listener"
        case 17..<22: "Evening Listener"
        default: "Night Owl"
        }
    }

    private func hourText(_ hour: Int) -> String {
        let date = Calendar.current.date(bySettingHour: hour, minute: 0, second: 0, of: Date()) ?? Date()
        return date.formatted(.dateTime.hour().locale(AppLanguage.locale))
    }
}

// MARK: Pieces

/// The summary to keep and share: the numbers and top fives on the Recap's colors (no covers, so it renders
/// at once into a picture).
struct RecapCard: View {
    let span: RecapSpan
    let stats: ListeningStats

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack(alignment: .firstTextBaseline) {
                Text(verbatim: span.title).font(.system(size: span.kind == .year ? 44 : 30, weight: .black, design: .rounded)).lineLimit(1).minimumScaleFactor(0.6)
                Spacer()
                Text(verbatim: "Songless").font(.headline.weight(.heavy)).opacity(0.8)
            }
            HStack(alignment: .top, spacing: 16) {
                column("Top Artists", stats.topArtists.prefix(5).map(\.name))
                column("Top Songs", stats.topSongs.prefix(5).map(\.track.displayTitle))
            }
            HStack(spacing: 22) {
                fact(stats.minutes, "[label] \(stats.minutes) Minutes")
                fact(stats.songs, "[label] \(stats.songs) Songs")
                fact(stats.artists, "[label] \(stats.artists) Artists")
            }
            if !stats.services.isEmpty {
                HStack(spacing: 8) {
                    ForEach(stats.services, id: \.0) { service, _ in
                        Text(verbatim: service.displayName)
                            .font(.caption.weight(.bold))
                            .padding(.horizontal, 9).padding(.vertical, 4)
                            .background(service.brandColor, in: .capsule)
                    }
                }
            }
        }
        .padding(24)
        .foregroundStyle(.white)
        .background {
            MeshGradient(width: 3, height: 3, points: [
                [0, 0], [0.5, 0], [1, 0], [0, 0.5], [0.6, 0.45], [1, 0.5], [0, 1], [0.5, 1], [1, 1],
            ], colors: RecapView.palettes[0])
            .overlay(Color.black.opacity(0.2))
        }
        .environment(\.colorScheme, .dark)
    }

    private func column(_ title: LocalizedStringKey, _ items: [String]) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            Text(title).font(.caption.weight(.heavy)).textCase(.uppercase).opacity(0.75)
            ForEach(Array(items.enumerated()), id: \.offset) { i, item in
                Text(verbatim: "\(i + 1)  \(item)").font(.subheadline.weight(.semibold)).lineLimit(1)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func fact(_ value: Int, _ label: LocalizedStringKey) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(value, format: .number).font(.title2.weight(.black).monospacedDigit())
            Text(label).font(.caption.weight(.semibold)).opacity(0.75)
        }
    }
}

/// A slowly drifting mesh of the page's colors.
struct RecapMesh: View {
    let colors: [Color]
    var moving = true

    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 30, paused: !moving)) { context in
            let t = moving ? context.date.timeIntervalSinceReferenceDate : 0
            let wobble = { (speed: Double, phase: Double) in Float(sin(t * speed + phase) * 0.12) }
            MeshGradient(width: 3, height: 3, points: [
                [0, 0], [0.5 + wobble(0.5, 0), 0], [1, 0],
                [0, 0.5 + wobble(0.4, 1)], [0.5 + wobble(0.6, 2), 0.5 + wobble(0.5, 3)], [1, 0.5 + wobble(0.45, 4)],
                [0, 1], [0.5 + wobble(0.55, 5), 1], [1, 1],
            ], colors: colors)
        }
        .ignoresSafeArea()
    }
}

/// Soft lights drifting over the colors, in other places each page.
struct RecapOrbs: View {
    let seed: Int
    var moving = true

    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 30, paused: !moving)) { context in
            let t = moving ? context.date.timeIntervalSinceReferenceDate : 0
            GeometryReader { geo in
                ForEach(0..<4, id: \.self) { i in
                    // Each orb's place, size and speed from the seed.
                    let n = Double((seed >> (i * 4)) & 0xF) / 15
                    let x = (0.15 + 0.7 * n) * geo.size.width + sin(t * (0.13 + 0.05 * Double(i)) + Double(i)) * 40
                    let y = (0.12 + 0.76 * Double((i * 37 + seed) % 100) / 100) * geo.size.height + cos(t * 0.11 + Double(i) * 2) * 50
                    Circle()
                        .fill(.white.opacity(0.10 + 0.05 * Double(i % 2)))
                        .frame(width: 180 + 90 * n, height: 180 + 90 * n)
                        .blur(radius: 50)
                        .position(x: x, y: y)
                }
            }
        }
        .ignoresSafeArea()
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

/// A burst of paper falling over the summary, once.
struct RecapConfetti: View {
    let seed: Int
    @State private var start = Date()

    var body: some View {
        TimelineView(.animation) { context in
            let t = context.date.timeIntervalSince(start)
            Canvas { canvas, size in
                guard t < 4.5 else { return }
                var random = UInt64(truncatingIfNeeded: seed) &+ 1
                func next() -> Double {
                    random = random &* 6364136223846793005 &+ 1442695040888963407
                    return Double(random >> 33) / Double(1 << 31)
                }
                let colors: [Color] = [.white, .yellow, .pink, .mint, .orange, .cyan]
                for i in 0..<70 {
                    let x0 = next() * size.width, speed = 160 + next() * 220, drift = (next() - 0.5) * 90, delay = next() * 0.8
                    let time = max(0, t - delay)
                    let y = -20 + time * speed
                    guard time > 0, y < size.height + 20 else { continue }
                    let x = x0 + sin(time * 3 + Double(i)) * 18 + drift * time
                    var piece = canvas
                    piece.translateBy(x: x, y: y)
                    piece.rotate(by: .degrees(time * 220 * (i % 2 == 0 ? 1 : -1) + Double(i * 23)))
                    piece.opacity = min(1, max(0, 4.5 - t))
                    piece.fill(Path(CGRect(x: -4, y: -2.5, width: 8, height: 5)), with: .color(colors[i % colors.count]))
                }
            }
        }
        .ignoresSafeArea()
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

/// The song on repeat: its cover laid out again and again, fanning open.
struct RepeatStack: View {
    let artwork: Artwork?
    let copies: Int
    let delay: Double
    @State private var open = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        ZStack {
            ForEach(0..<max(1, copies), id: \.self) { i in
                let spread = Double(i) - Double(copies - 1) / 2
                ArtworkView(artwork: artwork, points: 170)
                    .frame(width: 170, height: 170)
                    .clipShape(.rect(cornerRadius: 12))
                    .shadow(color: .black.opacity(0.3), radius: 14, y: 8)
                    .rotationEffect(.degrees(open || reduceMotion ? spread * 9 : 0))
                    .offset(x: open || reduceMotion ? spread * 34 : 0, y: open || reduceMotion ? abs(spread) * 10 : 0)
                    .zIndex(-abs(spread))
            }
        }
        .frame(height: 230)
        .scaleEffect(open || reduceMotion ? 1 : 0.7)
        .opacity(open || reduceMotion ? 1 : 0)
        .onAppear { withAnimation(.spring(duration: 1.0, bounce: 0.35).delay(delay)) { open = true } }
        .accessibilityHidden(true)
    }
}

/// Comes up into place (or in from the side) after `delay`.
struct Rise<Content: View>: View {
    let delay: Double
    var edge: Edge? = nil
    @ViewBuilder let content: Content
    @State private var shown = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    init(_ delay: Double, from edge: Edge? = nil, @ViewBuilder content: () -> Content) {
        self.delay = delay
        self.edge = edge
        self.content = content()
    }

    var body: some View {
        let x: CGFloat = edge == .leading ? -60 : edge == .trailing ? 60 : 0
        content
            .opacity(shown ? 1 : 0)
            .offset(x: shown || reduceMotion ? 0 : x, y: shown || reduceMotion || edge != nil ? 0 : 28)
            .blur(radius: shown || reduceMotion ? 0 : 8)
            .onAppear {
                withAnimation(.spring(duration: 0.8, bounce: 0.3).delay(delay)) { shown = true }
            }
    }
}

/// The top artist's picture, turning and growing into place. With Reduce Motion it only fades in.
struct Spin<Content: View>: View {
    let delay: Double
    @ViewBuilder let content: Content
    @State private var shown = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        content
            .scaleEffect(shown || reduceMotion ? 1 : 0.3)
            .rotationEffect(.degrees(shown || reduceMotion ? 0 : -120))
            .opacity(shown ? 1 : 0)
            .onAppear { withAnimation(.spring(duration: 1.1, bounce: 0.35).delay(delay)) { shown = true } }
    }
}

/// The song of the year as a record sliding out of its sleeve and turning.
struct Vinyl: View {
    let artwork: Artwork?
    let delay: Double
    @State private var out = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        ZStack {
            TimelineView(.animation(paused: reduceMotion)) { context in
                let angle = reduceMotion ? 0 : context.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 6) / 6 * 360
                ZStack {
                    Circle().fill(.black)
                    ForEach([0.92, 0.82, 0.72, 0.62], id: \.self) { r in
                        Circle().stroke(.white.opacity(0.08), lineWidth: 1).scaleEffect(r)
                    }
                    ArtworkView(artwork: artwork, points: 90).frame(width: 90, height: 90).clipShape(.circle)
                    Circle().fill(.black).frame(width: 10, height: 10)
                }
                .frame(width: 220, height: 220)
                .rotationEffect(.degrees(angle))
            }
            .offset(x: out ? 70 : 0)
            ArtworkView(artwork: artwork, points: 220)
                .frame(width: 220, height: 220)
                .clipShape(.rect(cornerRadius: 10))
                .shadow(color: .black.opacity(0.35), radius: 20, y: 10)
                .offset(x: out ? -40 : 0)
        }
        .scaleEffect(out ? 1 : 0.8)
        .opacity(out ? 1 : 0)
        .onAppear { withAnimation(.spring(duration: 1.2, bounce: 0.3).delay(delay)) { out = true } }
        .accessibilityHidden(true)
    }
}

/// A week's or a month's days, the biggest in full white.
struct DayBars: View {
    let values: [Int]
    let best: Int
    let label: (Int) -> String
    @State private var grown = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let most = Double(max(1, values.max() ?? 1))
        let isWeek = values.count <= 7
        HStack(alignment: .bottom, spacing: isWeek ? 10 : 3) {
            ForEach(values.indices, id: \.self) { day in
                VStack(spacing: 6) {
                    GeometryReader { geo in
                        RoundedRectangle(cornerRadius: isWeek ? 6 : 2)
                            .fill(.white.opacity(day == best ? 1 : 0.45))
                            .frame(height: max(3, geo.size.height * (grown || reduceMotion ? Double(values[day]) / most : 0)))
                            .frame(maxHeight: .infinity, alignment: .bottom)
                    }
                    // A month's number is wider than its bar; the neighbors' places are empty.
                    Color.clear.frame(height: 16).overlay {
                        Text(verbatim: label(day)).font(.caption.weight(.bold)).opacity(0.8).fixedSize()
                    }
                }
                .animation(reduceMotion ? nil : .spring(duration: 0.9, bounce: 0.3).delay(0.4 + Double(day) * (isWeek ? 0.08 : 0.02)), value: grown)
            }
        }
        .accessibilityHidden(true)
        .onAppear { grown = true }
    }
}

struct MonthBars: View {
    let values: [Int]
    let most: Int
    let best: Int
    let symbols: [String]
    @State private var grown = false

    var body: some View {
        HStack(alignment: .bottom, spacing: 6) {
            ForEach(0..<12, id: \.self) { m in
                VStack(spacing: 6) {
                    GeometryReader { geo in
                        VStack {
                            Spacer(minLength: 0)
                            RoundedRectangle(cornerRadius: 5)
                                .fill(.white.opacity(m == best ? 1 : 0.45))
                                .frame(height: max(4, geo.size.height * (grown ? Double(values[m]) / Double(most) : 0)))
                        }
                    }
                    Text(verbatim: symbols[m]).font(.caption.weight(.bold)).opacity(0.8)
                }
                .animation(.spring(duration: 0.9, bounce: 0.3).delay(0.4 + Double(m) * 0.06), value: grown)
            }
        }
        .accessibilityHidden(true)
        .onAppear { grown = true }
    }
}
