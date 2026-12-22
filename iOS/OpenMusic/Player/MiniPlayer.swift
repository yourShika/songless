import OpenMusicCore
import SwiftUI

/// The tab bar's bottom accessory: artwork, title, play/pause and next. Tapping it opens Now Playing.
/// When the tab bar minimizes on scroll it shows inline, and Next drops out to make room.
/// While another device on the hub plays, it shows that device's song and its buttons control that device.
struct MiniPlayer: View {
    let namespace: Namespace.ID
    @Environment(AppModel.self) private var model
    @Environment(\.tabViewBottomAccessoryPlacement) private var placement

    var body: some View {
        if let remote = model.hub?.remote {
            remoteBody(remote)
        } else {
            localBody
        }
    }

    private func remoteBody(_ remote: HubSession.Remote) -> some View {
        // Loading its next song it plays.
        let playing = remote.plays
        return HStack(spacing: 10) {
            ArtworkView(artwork: remote.track.artwork, points: 34)
                .frame(width: 34, height: 34)
                .clipShape(.rect(cornerRadius: 6))
                .matchedTransitionSource(id: "nowplaying", in: namespace)
            VStack(alignment: .leading, spacing: 0) {
                // The banner above says which device plays (with Play Here); this is its song.
                Text(verbatim: remote.track.displayTitle)
                    .font(.subheadline.weight(.medium))
                    .lineLimit(1)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            // 44 pt each, side by side; the symbols sit where they did.
            HStack(spacing: 2) {
                Button {
                    model.hub?.sendToRemote(playing ? .pause : .play)
                } label: {
                    Image(systemName: playing ? "pause.fill" : "play.fill")
                        .font(.title3)
                        .contentTransition(.symbolEffect(.replace))
                        .frame(width: 44, height: 44)
                        .contentShape(.rect)
                }
                .accessibilityLabel(playing ? "Pause" : "Play")
                if placement != .inline {
                    Button {
                        model.hub?.sendToRemote(.next)
                    } label: {
                        Image(systemName: "forward.fill")
                            .font(.title3)
                            .frame(width: 44, height: 44)
                            .contentShape(.rect)
                    }
                    .accessibilityLabel("Next")
                }
            }
            .padding(.leading, -4)
        }
        .buttonStyle(.plain)
        .padding(.leading, 10)
        .padding(.trailing, 4)
        .contentShape(.rect)
        .onTapGesture { model.presentNowPlaying() }
        .sensoryFeedback(.impact(weight: .light), trigger: playing)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(remote.plays ? Text("Playing on \(remote.device.name)") : Text("Paused on \(remote.device.name)"))
        .accessibilityAction(named: "Open Now Playing") { model.presentNowPlaying() }
    }

    private var localBody: some View {
        let player = model.player
        let track = player.current
        return HStack(spacing: 10) {
            ArtworkView(artwork: track?.artwork, points: 34)
                .frame(width: 34, height: 34)
                .clipShape(.rect(cornerRadius: 6))
                .matchedTransitionSource(id: "nowplaying", in: namespace)
            VStack(alignment: .leading, spacing: 0) {
                // Before anything played (the first launch): a hint, without buttons that can't do anything.
                (track.map { Text(verbatim: $0.displayTitle) } ?? Text("Pick a song to start"))
                    .font(.subheadline.weight(.medium))
                    .foregroundStyle(track == nil ? AnyShapeStyle(.secondaryText) : AnyShapeStyle(.primary))
                    .lineLimit(1)
                if player.isWaitingForConnection, placement != .inline {
                    WaitingForConnection().font(.caption).foregroundStyle(.secondaryText)
                } else if let track, placement != .inline {
                    // A tiny mark of the service it plays from, then the artist.
                    HStack(alignment: .firstTextBaseline, spacing: 4) {
                        PlayingServiceMark(track: track).font(.caption2.weight(.semibold))
                        if player.currentEntry?.isDiscovery == true { DiscoveryBadge() }
                        Text(track.artistLine).font(.caption).lineLimit(1)
                    }
                    .foregroundStyle(.secondaryText)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            // 44 pt each, side by side; the symbols sit where they did.
            HStack(spacing: 2) {
                Button {
                    player.togglePlayPause()
                } label: {
                    Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                        .font(.title3)
                        .contentTransition(.symbolEffect(.replace))
                        .frame(width: 44, height: 44)
                        .contentShape(.rect)
                }
                .accessibilityLabel(player.isPlaying ? "Pause" : "Play")
                .opacity(track == nil ? 0 : 1)
                .disabled(track == nil)
                if placement != .inline, track != nil {
                    Button {
                        player.next()
                    } label: {
                        Image(systemName: "forward.fill")
                            .font(.title3)
                            .frame(width: 44, height: 44)
                            .contentShape(.rect)
                    }
                    .accessibilityLabel("Next")
                    .disabled(track == nil)
                }
            }
            .padding(.leading, -4)
        }
        .buttonStyle(.plain)
        .padding(.leading, 10)
        .padding(.trailing, 4)
        .contentShape(.rect)
        .onTapGesture { model.presentNowPlaying() }
        // Touch and hold: what you'd otherwise open Now Playing for.
        .contextMenu {
            if let track {
                if model.canLike(track) {
                    let liked = model.isLiked(track)
                    Button(liked ? "Unlike" : "Like", systemImage: liked ? "heart.slash" : "heart") { model.toggleLike(track) }
                }
                AddToMixMenu(item: .track(track))
                DownloadMenuItem(track: track)
                Divider()
                Button("Go to Album", systemImage: "square.stack") { model.goToAlbum(track) }
                Button("Go to Artist", systemImage: "music.mic") { model.goToArtist(track) }
                ShareItems(url: track.webURL, title: track.displayTitle + (track.artists.isEmpty ? "" : " – " + track.artistLine), item: .track(track))
            }
        }
        .sensoryFeedback(.impact(weight: .light), trigger: player.isPlaying)
        .accessibilityElement(children: .contain)
        .accessibilityAction(named: "Open Now Playing") { model.presentNowPlaying() }
    }
}

/// In place of the artist while the song waits for the network (`PlayerController.isWaitingForConnection`).
struct WaitingForConnection: View {
    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 4) {
            Image(systemName: "wifi.slash").imageScale(.small).accessibilityHidden(true)
            Text("Waiting for connection").lineLimit(1)
        }
    }
}
