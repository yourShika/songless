import AppIntents
import SwiftUI
import WidgetKit

/// The Home Screen and Lock Screen widget: the song that plays with its cover, Previous, Play/Pause and Next; with nothing
/// loaded, Your Mix and Continue Listening. The app hands over what to show (`WidgetShelf`, written by
/// `AppModel.followWidget`). The buttons run their songless:// command in the app without opening it (`ControlCenterIntent`,
/// an audio action); a tap anywhere else opens Songless.
struct NowEntry: TimelineEntry {
    let date: Date
    let snapshot: WidgetSnapshot?
    let cover: UIImage?
}

struct NowProvider: TimelineProvider {
    func placeholder(in context: Context) -> NowEntry { NowEntry(date: .now, snapshot: nil, cover: nil) }

    func getSnapshot(in context: Context, completion: @escaping (NowEntry) -> Void) { completion(entry()) }

    func getTimeline(in context: Context, completion: @escaping (Timeline<NowEntry>) -> Void) {
        // Drawn anew when the app says so; a song that should be over by now, with the app silent, shows paused (the app was
        // ended while it played).
        let now = entry()
        var entries = [now]
        if var over = now.snapshot, over.playing, let end = over.endsAt, end > .now {
            over.playing = false
            over.endsAt = nil
            entries.append(NowEntry(date: end, snapshot: over, cover: now.cover))
        }
        completion(Timeline(entries: entries, policy: .never))
    }

    private func entry() -> NowEntry {
        let snapshot = WidgetShelf.read()
        let cover = snapshot?.coverID == nil ? nil : WidgetShelf.coverURL.flatMap { UIImage(contentsOfFile: $0.path) }
        return NowEntry(date: .now, snapshot: snapshot, cover: cover)
    }
}

private extension Color {
    static let songlessBackground = Color(red: 11 / 255, green: 19 / 255, blue: 25 / 255)
    static let songlessAccent = Color(red: 126 / 255, green: 206 / 255, blue: 200 / 255)
}

private func link(_ command: String) -> URL { URL(string: "songless://\(command)")! }

/// A button that does `command` in the background: Songless stays closed.
private func button<Label: View>(_ command: String, @ViewBuilder label: () -> Label) -> some View {
    Button(intent: ControlCenterIntent(command: command), label: label).buttonStyle(.plain)
}

struct NowView: View {
    @Environment(\.widgetFamily) private var family
    let entry: NowEntry

    var body: some View {
        switch family {
        case .accessoryRectangular: lockScreen
        case .systemSmall: small
        // Outside its buttons the widget opens the song playing.
        default: medium.widgetURL(snapshot?.title == nil ? nil : link("nowplaying"))
        }
    }

    private var snapshot: WidgetSnapshot? { entry.snapshot }

    private var cover: some View {
        Group {
            if let image = entry.cover {
                Image(uiImage: image).resizable().aspectRatio(contentMode: .fill)
            } else {
                ZStack {
                    Color.songlessAccent.opacity(0.18)
                    Image(systemName: "music.note").font(.title2).foregroundStyle(Color.songlessAccent)
                }
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
    }

    private var titles: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(snapshot?.title ?? "Songless").font(.headline).foregroundStyle(.white).lineLimit(1)
            Text(snapshot?.title == nil ? (snapshot?.word("Your Mix") ?? "") : (snapshot?.artist ?? ""))
                .font(.subheadline).foregroundStyle(.white.opacity(0.62)).lineLimit(1)
        }
    }

    private var medium: some View {
        HStack(spacing: 14) {
            cover.frame(width: 104, height: 104)
            VStack(alignment: .leading, spacing: 0) {
                titles
                Spacer(minLength: 6)
                if snapshot?.title != nil { transport } else { starts }
            }
        }
    }

    private var transport: some View {
        HStack(spacing: 0) {
            button("previous") { symbol("backward.fill", size: 20) }
                .accessibilityLabel(snapshot?.word("Previous") ?? "Previous")
            Spacer(minLength: 0)
            button("toggle") {
                Image(systemName: snapshot?.playing == true ? "pause.fill" : "play.fill")
                    .font(.system(size: 20, weight: .semibold)).foregroundStyle(Color.songlessBackground)
                    .frame(width: 46, height: 46).background(Circle().fill(Color.songlessAccent))
            }
            .accessibilityLabel(snapshot?.playing == true ? (snapshot?.word("Pause") ?? "Pause") : (snapshot?.word("Play") ?? "Play"))
            Spacer(minLength: 0)
            button("next") { symbol("forward.fill", size: 20) }
                .accessibilityLabel(snapshot?.word("Next") ?? "Next")
        }
    }

    /// Nothing loaded: start something.
    private var starts: some View {
        HStack(spacing: 8) {
            button("yourmix") { pill(snapshot?.word("Your Mix") ?? "Your Mix", filled: true) }
            button("continue") { pill(snapshot?.word("Continue Listening") ?? "Continue Listening", filled: false) }
        }
    }

    private var small: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .top) {
                cover.frame(width: 58, height: 58)
                Spacer(minLength: 0)
                // Whether it plays, not a button: the small widget is one tap, and that opens Songless.
                if snapshot?.playing == true {
                    Image(systemName: "waveform")
                        .font(.system(size: 17, weight: .semibold)).foregroundStyle(Color.songlessAccent)
                        .frame(width: 34, height: 34)
                }
            }
            Spacer(minLength: 0)
            titles
        }
        // The whole small widget is one tap: it opens the song playing (a tap is no Pause), or plays Your Mix with
        // nothing loaded.
        .widgetURL(link(snapshot?.title == nil ? "yourmix" : "nowplaying"))
    }

    private var lockScreen: some View {
        VStack(alignment: .leading, spacing: 1) {
            Label(snapshot?.title ?? "Songless", systemImage: snapshot?.playing == true ? "waveform" : "music.note")
                .font(.headline).lineLimit(1)
            Text(snapshot?.title == nil ? (snapshot?.word("Your Mix") ?? "") : (snapshot?.artist ?? "")).lineLimit(1)
        }
        .widgetURL(link(snapshot?.title == nil ? "yourmix" : "nowplaying"))
    }

    private func symbol(_ name: String, size: CGFloat) -> some View {
        Image(systemName: name).font(.system(size: size, weight: .semibold)).foregroundStyle(.white).frame(width: 40, height: 40)
    }

    private func pill(_ text: String, filled: Bool) -> some View {
        Text(text).font(.footnote.weight(.semibold)).lineLimit(1).minimumScaleFactor(0.8)
            .foregroundStyle(filled ? Color.songlessBackground : .white)
            .padding(.horizontal, 12).padding(.vertical, 8)
            .background(Capsule().fill(filled ? Color.songlessAccent : Color.white.opacity(0.14)))
    }
}

/// The widget and the Control Center buttons (`SonglessControls.swift`).
@main
struct SonglessWidgets: WidgetBundle {
    var body: some Widget {
        SonglessWidget()
        LikeControl()
        SleepTimerControl()
        YourMixControl()
    }
}

struct SonglessWidget: Widget {
    var body: some WidgetConfiguration {
        StaticConfiguration(kind: WidgetShelf.kind, provider: NowProvider()) { entry in
            NowView(entry: entry).containerBackground(Color.songlessBackground, for: .widget)
        }
        .configurationDisplayName("Songless")
        .description("The song that plays, with Play and Pause.")
        .supportedFamilies([.systemSmall, .systemMedium, .accessoryRectangular])
    }
}
