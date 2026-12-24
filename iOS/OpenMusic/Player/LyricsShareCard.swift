import OpenMusicCore
import SwiftUI
import UIKit

/// Share Lyrics: pick up to six lines, see them on a card in the song's colors, and share the card as a picture.
struct LyricsCardSheet: View {
    let track: Track
    let lyrics: Lyrics
    var accent: Color = .songless
    /// The line sung now, chosen at the start.
    var startLine: Int?
    @Environment(\.dismiss) private var dismiss
    @State private var chosen: Set<Int> = []
    @State private var cover: UIImage?
    @State private var dark = true
    @State private var shareImage: Image?

    static let maxLines = 6

    private var lines: [(offset: Int, text: String)] {
        lyrics.lines.enumerated().map { ($0.offset, $0.element.text) }
            .filter { !$0.text.trimmingCharacters(in: .whitespaces).isEmpty }
    }

    private var picked: [String] {
        chosen.sorted().compactMap { i in lyrics.lines.indices.contains(i) ? lyrics.lines[i].text : nil }
    }

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                LyricsShareCard(track: track, lines: picked.isEmpty ? [String(localized: "Pick the lines for your card.", bundle: .app)] : picked,
                           cover: cover, accent: accent, dark: dark)
                    .frame(width: 300)
                    .scaleEffect(0.9)
                    .padding(.vertical, 8)
                    .animation(.snappy, value: chosen)
                Picker("Background", selection: $dark) {
                    Text("Dark").tag(true)
                    Text("Light").tag(false)
                }
                .pickerStyle(.segmented)
                .padding(.horizontal, 24)
                .padding(.bottom, 8)
                List {
                    Section {
                        ForEach(lines, id: \.offset) { line in
                            let on = chosen.contains(line.offset)
                            Button {
                                if on { chosen.remove(line.offset) } else if chosen.count < Self.maxLines { chosen.insert(line.offset) }
                            } label: {
                                HStack {
                                    Text(line.text).foregroundStyle(on ? Color.primary : Color.secondary)
                                    Spacer()
                                    Image(systemName: on ? "checkmark.circle.fill" : "circle")
                                        .foregroundStyle(on ? accent : Color.secondary)
                                }
                            }
                            .buttonStyle(.plain)
                            .accessibilityAddTraits(on ? .isSelected : [])
                        }
                    } footer: {
                        Text("Up to \(Self.maxLines) lines.")
                    }
                }
                .listStyle(.insetGrouped)
            }
            .navigationTitle("Share Lyrics")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    if let shareImage, !picked.isEmpty {
                        ShareLink(item: shareImage, preview: SharePreview(Text(verbatim: track.displayTitle), image: shareImage)) {
                            Text("Share")
                        }
                    } else {
                        Button("Share") {}.disabled(true)
                    }
                }
            }
        }
        .task {
            if let start = startLine, lyrics.lines.indices.contains(start), !lyrics.lines[start].text.isEmpty {
                chosen = [start]
            }
            guard let url = track.artwork?.shownURL(minPixels: 600) else { render(); return }
            if url.isFileURL {
                cover = await ArtworkPipeline.shared.image(url, pixels: 600).map { UIImage(cgImage: $0.cgImage) }
            } else if let (data, _) = try? await URLSession.shared.data(from: url) {
                cover = UIImage(data: data)
            }
            render()
        }
        .onChange(of: chosen) { render() }
        .onChange(of: dark) { render() }
    }

    /// The card as a picture, three times the size it shows.
    private func render() {
        guard !picked.isEmpty else { shareImage = nil; return }
        let renderer = ImageRenderer(content: LyricsShareCard(track: track, lines: picked, cover: cover, accent: accent, dark: dark).frame(width: 360))
        renderer.scale = 3
        if let image = renderer.uiImage { shareImage = Image(uiImage: image) }
    }
}

/// The card: the lines large, the song under them, the song's color behind.
struct LyricsShareCard: View {
    let track: Track
    let lines: [String]
    let cover: UIImage?
    let accent: Color
    var dark = true

    var body: some View {
        let ink: Color = dark ? .white : .black
        VStack(alignment: .leading, spacing: 18) {
            HStack(spacing: 12) {
                Group {
                    if let cover {
                        Image(uiImage: cover).resizable().scaledToFill()
                    } else {
                        Image(systemName: "music.note").font(.title2).foregroundStyle(ink.opacity(0.6))
                            .frame(maxWidth: .infinity, maxHeight: .infinity).background(ink.opacity(0.1))
                    }
                }
                .frame(width: 48, height: 48)
                .clipShape(.rect(cornerRadius: 8))
                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: track.displayTitle).font(.headline).lineLimit(1)
                    Text(verbatim: track.artistLine).font(.subheadline).opacity(0.7).lineLimit(1)
                }
            }
            VStack(alignment: .leading, spacing: 6) {
                ForEach(Array(lines.enumerated()), id: \.offset) { _, line in
                    Text(verbatim: line)
                        .font(.system(size: 24, weight: .bold, design: .rounded))
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            HStack(spacing: 6) {
                Image(systemName: "waveform").font(.caption.weight(.bold))
                Text(verbatim: "Songless").font(.caption.weight(.bold))
            }
            .opacity(0.6)
        }
        .foregroundStyle(ink)
        .padding(24)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background {
            ZStack {
                (dark ? Color.black : Color.white)
                LinearGradient(colors: [accent.opacity(dark ? 0.85 : 0.45), accent.opacity(dark ? 0.35 : 0.15)],
                               startPoint: .topLeading, endPoint: .bottomTrailing)
            }
        }
        .clipShape(.rect(cornerRadius: 24))
    }
}

/// The button over the lyrics that opens Share Lyrics.
struct ShareLyricsButton: View {
    let track: Track
    let lyrics: Lyrics
    var accent: Color
    @Environment(AppModel.self) private var model
    @State private var sharing = false

    var body: some View {
        Button {
            sharing = true
        } label: {
            Image(systemName: "square.and.arrow.up.circle")
                .font(.system(size: 26, weight: .semibold))
                .symbolRenderingMode(.hierarchical)
                .frame(width: 44, height: 44)
                .contentShape(.rect)
        }
        .buttonStyle(PressScale())
        .accessibilityLabel(Text("Share Lyrics"))
        .sheet(isPresented: $sharing) {
            LyricsCardSheet(track: track, lyrics: lyrics, accent: accent, startLine: currentLine)
                .sheetToasts()
        }
    }

    /// The line being sung, for synced lyrics.
    private var currentLine: Int? {
        guard lyrics.isSynced else { return nil }
        let time = model.player.currentTime
        return lyrics.lines.lastIndex { ($0.time ?? .infinity) <= time }
    }
}
