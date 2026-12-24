import OpenMusicCore
import SwiftUI
import UIKit

/// Songless's colors, taken from the app icon: a glass ribbon in sea green on deep blue-black.
extension Color {
    /// The accent: buttons, the selected tab, toggles. The song's color, sea green or your own (Settings › Accent Color,
    /// `AccentStore`); light on dark, deeper on light backgrounds.
    static var songless: Color { AccentStore.shared.color }
    /// Text and symbols on something filled with `songless`.
    static var onAccent: Color { AccentStore.shared.onColor }
    /// The icon's tile: deep blue-black, for backgrounds that should feel like the app.
    static let songlessDeep = Color(red: 0.043, green: 0.075, blue: 0.098)        // #0B1319
    /// The ribbon's glow in the accent's hue, for washes of color behind pages.
    static var songlessGlow: Color { AccentStore.shared.glow }
}

/// Each service's own color and name, for the marks in Settings and the tags in mixed lists.
extension ProviderID {
    var brandColor: Color {
        switch self {
        case .youtubeMusic: Color(red: 1, green: 0, blue: 0.2)
        case .spotify: Color(red: 0.114, green: 0.725, blue: 0.329)
        case .soundcloud: Color(red: 1, green: 0.333, blue: 0)                     // #FF5500
        case .local: Color(red: 0.42, green: 0.45, blue: 0.5)
        }
    }

    /// The tag's text color: a little deeper than the brand, so it reads on the light gray tag.
    var tagColor: Color {
        switch self {
        case .youtubeMusic: Color(red: 0.93, green: 0.2, blue: 0.2)
        case .spotify: Color(red: 0.11, green: 0.73, blue: 0.33)
        case .soundcloud: Color(red: 0.96, green: 0.36, blue: 0.05)
        case .local: .secondaryText
        }
    }

    /// The short name on a tag.
    var tagName: String {
        switch self {
        case .youtubeMusic: "YouTube"
        case .spotify: "Spotify"
        case .soundcloud: "SoundCloud"
        case .local: displayName
        }
    }

    var markSymbol: String {
        switch self {
        case .youtubeMusic: "play.fill"
        case .spotify: "waveform"
        case .soundcloud: "cloud.fill"
        case .local: "folder.fill"
        }
    }
}

/// A page's backdrop: the accent's glow washing down from the top, and over it the playing song's colors.
struct SonglessBackdrop: View {
    let artwork: Artwork?

    var body: some View {
        ZStack(alignment: .top) {
            LinearGradient(colors: [Color.songlessGlow.opacity(0.55), Color.songlessDeep.opacity(0.35), .clear],
                           startPoint: .top, endPoint: .bottom)
                .frame(height: 560)
            ColorGlow(artwork: artwork, fade: 0.75)
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .ignoresSafeArea()
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

extension View {
    /// A list on the Songless backdrop instead of plain black.
    func songlessBackdrop(_ artwork: Artwork?) -> some View {
        scrollContentBackground(.hidden)
            .background { SonglessBackdrop(artwork: artwork) }
    }
}

/// A Library or History row's icon: a filled symbol on a small gradient tile, each kind in its own color.
struct ColorTile: View {
    let symbol: String
    let color: Color
    var size: CGFloat = 40

    var body: some View {
        Image(systemName: symbol)
            .font(.system(size: size * 0.45, weight: .semibold))
            .foregroundStyle(.white)
            .frame(width: size, height: size)
            .background(
                LinearGradient(colors: [color.mix(with: .white, by: 0.15), color.mix(with: .black, by: 0.25)],
                               startPoint: .topLeading, endPoint: .bottomTrailing),
                in: .rect(cornerRadius: size * 0.26))
            .shadow(color: color.opacity(0.35), radius: 6, y: 2)
            // Decoration: the text beside it says what it is.
            .accessibilityHidden(true)
    }
}
