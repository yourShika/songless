import OpenMusicCore
import SwiftUI
import UIKit

/// Songless's colors, taken from the app icon: a glass ribbon in sea green on deep blue-black.
extension Color {
    /// The accent: buttons, the selected tab, toggles. Light sea green on dark, deeper on light backgrounds.
    static let songless = Color(UIColor { traits in
        traits.userInterfaceStyle == .dark
            ? UIColor(red: 0.494, green: 0.808, blue: 0.784, alpha: 1)   // #7ECEC8
            : UIColor(red: 0.125, green: 0.471, blue: 0.463, alpha: 1)   // #207876
    })
    /// The icon's tile: deep blue-black, for backgrounds that should feel like the app.
    static let songlessDeep = Color(red: 0.043, green: 0.075, blue: 0.098)        // #0B1319
    /// The ribbon's glow, for washes of color behind pages.
    static let songlessGlow = Color(red: 0.247, green: 0.420, blue: 0.435)        // #3F6B6F
}

/// Each service's own color and name, for the marks in Settings and the tags in mixed lists.
extension ProviderID {
    var brandColor: Color {
        switch self {
        case .youtubeMusic: Color(red: 1, green: 0, blue: 0.2)
        case .spotify: Color(red: 0.114, green: 0.725, blue: 0.329)
        case .soundcloud: Color(red: 1, green: 0.333, blue: 0)                     // #FF5500
        }
    }

    /// The tag's text color: a little deeper than the brand, so it reads on the light gray tag.
    var tagColor: Color {
        switch self {
        case .youtubeMusic: Color(red: 0.93, green: 0.2, blue: 0.2)
        case .spotify: Color(red: 0.11, green: 0.73, blue: 0.33)
        case .soundcloud: Color(red: 0.96, green: 0.36, blue: 0.05)
        }
    }

    /// The short name on a tag.
    var tagName: String {
        switch self {
        case .youtubeMusic: "YouTube"
        case .spotify: "Spotify"
        case .soundcloud: "SoundCloud"
        }
    }

    var markSymbol: String {
        switch self {
        case .youtubeMusic: "play.fill"
        case .spotify: "waveform"
        case .soundcloud: "cloud.fill"
        }
    }
}
