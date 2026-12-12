import OpenMusicCore
import SwiftUI

/// Which service the playing song really plays from. A Spotify or SoundCloud song that plays from YouTube Music
/// instead (a stand-in, `extra["substituteFor"]`, see `CrossServiceMatch`) counts as YouTube Music.
struct PlayingService: Equatable {
    /// The service that plays it.
    let provider: ProviderID
    /// For a stand-in: the service it was chosen from (`extra["substituteFrom"]`), if known.
    let standInFor: ProviderID?
    /// Plays a downloaded copy from the phone.
    let downloaded: Bool

    init(_ track: Track) {
        provider = track.provider
        downloaded = track.extra["downloaded"] == "1"
        if track.extra["substituteFor"] != nil, let from = track.extra["substituteFrom"].flatMap(ProviderID.init(rawValue:)),
           from != track.provider {
            standInFor = from
        } else {
            standInFor = nil
        }
    }

    var accessibilityLabel: Text {
        if downloaded, standInFor != nil {
            Text(provider == .soundcloud ? LocalizedStringKey("Downloaded from SoundCloud") : "Downloaded from YouTube Music")
        } else if let standInFor {
            Text("Playing from \(provider.displayName) instead of \(standInFor.displayName)")
        } else {
            Text("From \(provider.displayName)")
        }
    }
}

/// "Shuffle +": the playing song isn't from the playlist, Shuffle & Discover put it in. A small light pill before the
/// artist (Windows: `DiscoveryBadge`).
struct DiscoveryBadge: View {
    var body: some View {
        HStack(spacing: 3) {
            Image(systemName: "shuffle").imageScale(.small)
            Text("Shuffle +").lineLimit(1)
        }
        .font(.caption2.weight(.semibold))
        .padding(.horizontal, 6)
        .padding(.vertical, 2)
        .background(.primary.opacity(0.14), in: .capsule)
        .fixedSize()
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Discovered for you")
    }
}

/// A quiet mark of the playing song's service: its symbol, and in Now Playing its short name. Takes the color of
/// the text around it, so it reads as part of the artist line rather than a badge.
struct PlayingServiceMark: View {
    let track: Track
    var showsName = false

    var body: some View {
        let service = PlayingService(track)
        HStack(spacing: 3) {
            Image(systemName: service.provider.markSymbol)
                .imageScale(.small)
            if showsName {
                Text(verbatim: service.provider.tagName)
                    .lineLimit(1)
            }
            if service.downloaded {
                Image(systemName: "arrow.down.circle.fill").imageScale(.small)
            }
        }
        .fixedSize()
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(service.accessibilityLabel)
    }
}

extension PlaybackContext {
    /// Where the music plays from, under "Playing from": the album, playlist or artist, "<artist> Radio", or
    /// Autoplay. Built here rather than from `label`, so it follows the app's language.
    var sourceName: Text {
        switch kind {
        case .autoplay: Text("Autoplay")
        case .radio: Self.radioName(TitleNoise.display(title))
        default: Text(verbatim: title)
        }
    }

    /// A song's radio is named after the song, so its name is the title as the listener reads it (`TitleNoise`).
    private static func radioName(_ name: String) -> Text {
        name.hasSuffix("Radio") ? Text(verbatim: name) : Text("\(name) Radio")
    }
}
