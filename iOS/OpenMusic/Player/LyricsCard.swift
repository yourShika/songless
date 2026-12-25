import OpenMusicCore
import SwiftUI

/// The lyrics card under the player: scroll down in Now Playing to see the lines around the one being sung,
/// without leaving the artwork. The expand button (or a tap on the card) opens the full lyrics view.
struct LyricsCard: View {
    let track: Track
    let tint: Color
    let open: () -> Void
    @Environment(AppModel.self) private var model
    /// nil while loading; .some(nil) when the song has none.
    @State private var loaded: Lyrics??

    /// What is known goes first: it moves with the timing the listener sets.
    private var lyrics: Lyrics?? {
        // Read in any case: it tells the view when the answer came for lyrics that only stood in.
        let loaded = loaded
        guard let known = model.cachedLyrics(track) else { return loaded }
        return .some(known?.lines.isEmpty == false ? known : nil)
    }

    /// Lines shown at a time.
    private static let window = 7

    var body: some View {
        // The card only once lyrics are found: while they load, and for a song without any, nothing (it no longer
        // flashes up "loading" and vanishes again). The lookup runs either way, so the next song's lyrics show too.
        Group {
            if case .some(.some) = lyrics {
                // Its room below goes with it: without a card nothing is left to scroll to.
                card.padding(.bottom, 40).transition(.opacity.combined(with: .offset(y: 24)))
            } else {
                Color.clear.frame(height: 0)
            }
        }
        .animation(.smooth(duration: 0.4), value: lyrics == nil)
        .task(id: model.lyricsLoadID(track)) { await load() }
    }

    private var card: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                Text("Lyrics").font(.headline.weight(.heavy))
                Spacer()
                Button(action: open) {
                    Image(systemName: "arrow.up.left.and.arrow.down.right")
                        .font(.system(size: 14, weight: .bold))
                        .frame(width: 34, height: 34)
                        .background(.black.opacity(0.28), in: .circle)
                        .frame(width: 44, height: 44)
                        .contentShape(.rect)
                }
                .padding(-5)
                .buttonStyle(PressScale())
                .accessibilityLabel("Open Lyrics")
            }
            content
                .frame(maxWidth: .infinity, minHeight: 230, alignment: .topLeading)
        }
        .padding(18)
        .background {
            // The cover's color, deepened, with a soft light from the top left: its own card, not a flat panel.
            RoundedRectangle(cornerRadius: 18, style: .continuous)
                .fill(tint)
                .overlay {
                    RoundedRectangle(cornerRadius: 18, style: .continuous)
                        .fill(LinearGradient(colors: [.white.opacity(0.12), .black.opacity(0.25)], startPoint: .topLeading, endPoint: .bottomTrailing))
                }
        }
        .contentShape(.rect(cornerRadius: 18))
        .onTapGesture(perform: open)
        .accessibilityElement(children: .contain)
    }

    @ViewBuilder
    private var content: some View {
        switch lyrics {
        case .some(.some(let lyrics)) where lyrics.isSynced:
            SyncedWindow(lyrics: lyrics, window: Self.window)
        case .some(.some(let lyrics)):
            VStack(alignment: .leading, spacing: 10) {
                ForEach(Array(lyrics.lines.prefix(Self.window).enumerated()), id: \.offset) { _, line in
                    Text(line.text).font(.title3.weight(.bold)).lineLimit(2)
                }
            }
        default:
            ProgressView().tint(.white).frame(maxWidth: .infinity, minHeight: 230)
        }
    }

    private func load() async {
        if model.knowsLyrics(track) { return }
        loaded = nil
        do {
            let found = try await model.lyrics(for: track)
            loaded = .some(found?.lines.isEmpty == false ? found : nil)
        } catch is CancellationError {
        } catch {
            loaded = .some(nil)
        }
    }
}

/// The sung line and the ones around it: white, the ones to come at 58 %, the ones sung at 38 %, as in the full lyrics.
/// Follows the playback time. Only to read: a tap anywhere on the card opens the full lyrics, where a line jumps there.
private struct SyncedWindow: View {
    let lyrics: Lyrics
    let window: Int
    @Environment(AppModel.self) private var model

    var body: some View {
        let active = Self.activeLine(lyrics, at: model.player.currentTime)
        // One line of what came before, then what is coming.
        let first = max(0, min((active ?? 0) - 1, lyrics.lines.count - window))
        let shown = Array(lyrics.lines.indices.dropFirst(first).prefix(window))
        VStack(alignment: .leading, spacing: 10) {
            ForEach(shown, id: \.self) { i in
                let line = lyrics.lines[i]
                Text(line.text.isEmpty ? "♪" : line.text)
                    .font(.title3.weight(.bold))
                    .lineLimit(2)
                    .foregroundStyle(.white.opacity(i == active ? 1 : (active.map { i < $0 } ?? false) ? 0.38 : 0.58))
            }
        }
        .animation(.easeInOut(duration: 0.35), value: active)
    }

    static func activeLine(_ lyrics: Lyrics, at time: TimeInterval) -> Int? {
        let now = time + 0.25
        return lyrics.lines.indices.last { i in (lyrics.lines[i].time ?? .infinity) <= now }
    }
}
