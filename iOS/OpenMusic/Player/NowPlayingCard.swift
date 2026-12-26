import OpenMusicCore
import SwiftUI
import UIKit

/// Share as Picture: a card with the song's cover, title, artist and colors, upright for stories or square, to share or
/// save. Windows: NowPlayingCardDialog.cs.
struct NowPlayingCardSheet: View {
    let track: Track
    @Environment(\.dismiss) private var dismiss
    @State private var format = NowPlayingCard.Format.story
    @State private var look = NowPlayingCard.Look.colors
    @State private var cover: UIImage?
    @State private var palette = ArtworkPalette.neutral
    @State private var picture: Image?

    private var card: NowPlayingCard { NowPlayingCard(track: track, cover: cover, palette: palette, format: format, look: look) }

    var body: some View {
        NavigationStack {
            VStack(spacing: 14) {
                // The card at its own size, made to fit.
                GeometryReader { geo in
                    let size = format.size
                    let scale = min(geo.size.width / size.width, geo.size.height / size.height, 1)
                    card
                        .clipShape(.rect(cornerRadius: 24))
                        .scaleEffect(scale)
                        .frame(width: geo.size.width, height: geo.size.height)
                }
                .accessibilityElement(children: .ignore)
                .accessibilityLabel(String(localized: "Picture of \(track.displayTitle)", bundle: .app))
                Picker("Format", selection: $format) {
                    Text("Story").tag(NowPlayingCard.Format.story)
                    Text("Square").tag(NowPlayingCard.Format.square)
                }
                .pickerStyle(.segmented)
                Picker("Background", selection: $look) {
                    Text("Song Colors").tag(NowPlayingCard.Look.colors)
                    Text("Dark").tag(NowPlayingCard.Look.dark)
                    Text("Light").tag(NowPlayingCard.Look.light)
                }
                .pickerStyle(.segmented)
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 12)
            .navigationTitle("Share as Picture")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    if let picture {
                        ShareLink(item: picture, preview: SharePreview(Text(verbatim: track.displayTitle), image: picture)) { Text("Share") }
                    } else {
                        Button("Share") {}.disabled(true)
                    }
                }
            }
        }
        .task {
            if let known = ArtworkPalette.cached(track.artwork) { palette = known }
            cover = await Self.cover(of: track)
            if let sampled = await ArtworkPalette.load(track.artwork) { palette = sampled }
            render()
        }
        .onChange(of: format) { render() }
        .onChange(of: look) { render() }
    }

    /// The large cover, or without a connection the largest one on this iPhone.
    private static func cover(of track: Track) async -> UIImage? {
        guard let url = track.artwork?.shownURL(minPixels: 900) else { return nil }
        if let image = await ArtworkPipeline.shared.load(url, pixels: 900, of: track.artwork) { return UIImage(cgImage: image.cgImage) }
        return await ArtworkPipeline.shared.onPhone(track.artwork, pixels: 900).map { UIImage(cgImage: $0.cgImage) }
    }

    /// 1080 points wide, the size the networks use.
    private func render() {
        let renderer = ImageRenderer(content: card)
        renderer.scale = 3
        renderer.isOpaque = true
        picture = renderer.uiImage.map(Image.init(uiImage:))
    }
}

struct NowPlayingCard: View {
    enum Format: Hashable {
        case story, square

        var size: CGSize { self == .story ? CGSize(width: 360, height: 640) : CGSize(width: 360, height: 360) }
    }

    enum Look: Hashable { case colors, dark, light }

    let track: Track
    let cover: UIImage?
    let palette: ArtworkPalette
    let format: Format
    let look: Look

    private var ink: Color { look == .light ? .black : .white }

    var body: some View {
        let story = format == .story
        VStack(spacing: story ? 28 : 14) {
            if story { Spacer(minLength: 0) }
            picture(side: story ? 288 : 208)
            VStack(spacing: story ? 8 : 3) {
                Text(verbatim: track.displayTitle)
                    .font(.system(size: story ? 30 : 22, weight: .bold))
                    .lineLimit(story ? 3 : 1)
                    .minimumScaleFactor(0.7)
                Text(verbatim: track.artistLine)
                    .font(.system(size: story ? 20 : 16, weight: .semibold))
                    .opacity(0.75)
                    .lineLimit(story ? 2 : 1)
                    .minimumScaleFactor(0.8)
            }
            .multilineTextAlignment(.center)
            if story { Spacer(minLength: 0) }
            HStack(spacing: 6) {
                Image(systemName: "waveform").font(.system(size: 13, weight: .bold))
                Text(verbatim: "Songless").font(.system(size: 13, weight: .bold))
            }
            .opacity(0.65)
        }
        .foregroundStyle(ink)
        .padding(.horizontal, 28)
        .padding(.vertical, story ? 40 : 20)
        .frame(width: format.size.width, height: format.size.height)
        .background { background }
        // The picture looks the same whatever the phone's text size.
        .dynamicTypeSize(.large)
        .environment(\.colorScheme, look == .light ? .light : .dark)
    }

    private func picture(side: CGFloat) -> some View {
        Group {
            if let cover {
                Image(uiImage: cover).resizable().scaledToFill()
            } else {
                Image(systemName: "music.note").font(.system(size: side * 0.3)).foregroundStyle(ink.opacity(0.6))
                    .frame(maxWidth: .infinity, maxHeight: .infinity).background(ink.opacity(0.1))
            }
        }
        .frame(width: side, height: side)
        .clipShape(.rect(cornerRadius: 16))
        .shadow(color: .black.opacity(look == .light ? 0.25 : 0.45), radius: 18, y: 8)
    }

    @ViewBuilder private var background: some View {
        switch look {
        case .colors:
            ZStack {
                LinearGradient(colors: [palette.colors[0], palette.colors[4], palette.colors[8]], startPoint: .topLeading, endPoint: .bottomTrailing)
                LinearGradient(colors: [.black.opacity(0.1), .black.opacity(0.5)], startPoint: .top, endPoint: .bottom)
            }
        case .dark: Color(white: 0.06)
        case .light: Color(white: 0.96)
        }
    }
}

/// Share as Picture, on the root and in Now Playing; it shows on the one in front.
private struct NowPlayingCardHost: ViewModifier {
    let inNowPlaying: Bool
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        let active = model.isNowPlayingPresented == inNowPlaying
        content.sheet(item: Binding(get: { active ? model.cardTrack : nil }, set: { model.cardTrack = $0 })) { track in
            NowPlayingCardSheet(track: track)
                .sheetToasts(givesWay: true)
                .environment(\.locale, model.locale)
        }
    }
}

extension View {
    func nowPlayingCardSheet(inNowPlaying: Bool = false) -> some View { modifier(NowPlayingCardHost(inNowPlaying: inNowPlaying)).modifier(ShareLinksHost(inNowPlaying: inNowPlaying)) }
}
