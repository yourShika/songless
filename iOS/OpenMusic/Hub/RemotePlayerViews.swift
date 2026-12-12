import OpenMusicCore
import SonglessHubKit
import SwiftUI

// The parts of another device's Now Playing (`RemoteNowPlayingView`): its title with the heart and the song's menu, what
// plays there next, and the buttons at the bottom.

/// The title and artist (a tap opens the artist), the heart where the device can like the song, and the song's menu.
struct RemoteTitleRow: View {
    let remote: HubSession.Remote
    let large: Bool
    @Environment(AppModel.self) private var model

    var body: some View {
        let track = Track(hub: remote.track)
        HStack(alignment: .center, spacing: 0) {
            VStack(alignment: .leading, spacing: 2) {
                MarqueeText(text: remote.track.displayTitle, font: large ? .title2.weight(.heavy) : .headline)
                Button { if let track { model.goToArtist(track) } } label: {
                    Text(remote.track.artistLine)
                        .font(large ? .body.weight(.medium) : .subheadline)
                        .foregroundStyle(.white.opacity(0.65))
                        .lineLimit(1)
                }
                .buttonStyle(.plain)
                .allowsHitTesting(track != nil)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            if let liked = remote.state.liked, model.hub?.remoteRuns(HubCommandKind.like) == true {
                Button { model.hub?.sendToRemote(.like(remote.track, !liked)) } label: {
                    Image(systemName: liked ? "heart.fill" : "heart")
                        .font(.system(size: 23, weight: .medium))
                        .contentTransition(.symbolEffect(.replace))
                        .symbolEffect(.bounce, value: liked)
                        .foregroundStyle(liked ? AnyShapeStyle(Color.songless) : AnyShapeStyle(.white.opacity(0.85)))
                        .frame(width: 44, height: 44)
                        .contentShape(.rect)
                }
                .buttonStyle(PressScale())
                .sensoryFeedback(.selection, trigger: liked)
                .accessibilityLabel(liked ? "Unlike" : "Like")
            }
            if let track {
                Menu { TrackMenu(track: track) } label: {
                    Image(systemName: "ellipsis")
                        .font(.system(size: 19, weight: .bold))
                        .frame(width: 44, height: 44)
                        .contentShape(.rect)
                }
                .accessibilityLabel(String(localized: "More for \(track.displayTitle)", bundle: .app))
                .padding(.trailing, -10)
            }
        }
    }
}

/// The small cover and the title above the lyrics or Playing Next; the cover leads back to the artwork.
struct RemoteCompactHeader: View {
    let remote: HubSession.Remote
    @Environment(AppModel.self) private var model

    var body: some View {
        HStack(spacing: 12) {
            Button { withAnimation(.smooth(duration: 0.4)) { model.nowPlayingMode = .artwork } } label: {
                ArtworkView(artwork: remote.track.artwork, points: 60)
                    .frame(width: 60, height: 60)
                    .clipShape(.rect(cornerRadius: 6))
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Show Artwork")
            RemoteTitleRow(remote: remote, large: false).id(remote.track.id)
        }
        .padding(.vertical, 12)
    }
}

/// What plays next on the other device. A tap plays a song there, the button behind it takes it out of the queue there;
/// from an older app the songs can only be looked at.
struct RemoteQueuePane: View {
    let remote: HubSession.Remote
    @Environment(AppModel.self) private var model
    @ScaledMetric(relativeTo: .body) private var rowHeight: CGFloat = 58

    /// The song and which one of its kind in the list: the same row while the queue moves on.
    private struct Row: Identifiable {
        let id: String
        let song: HubPlaybackState.Upcoming
    }

    private var rows: [Row] {
        var seen: [String: Int] = [:]
        return remote.state.upcoming.map { song in
            let key = "\(song.track.provider):\(song.track.id)"
            seen[key, default: 0] += 1
            return Row(id: "\(key)#\(seen[key] ?? 0)", song: song)
        }
    }

    var body: some View {
        let rows = rows
        VStack(alignment: .leading, spacing: 10) {
            Text("Playing Next")
                .font(.headline)
                .accessibilityAddTraits(.isHeader)
            if rows.isEmpty {
                Text("Nothing comes after this song.")
                    .font(.subheadline)
                    .foregroundStyle(.white.opacity(0.6))
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            } else {
                ScrollView {
                    LazyVStack(spacing: 0) {
                        ForEach(rows) { item in row(item.song) }
                        if remote.state.upcomingBeyond > 0 {
                            Text("and \(remote.state.upcomingBeyond) more")
                                .font(.subheadline)
                                .foregroundStyle(.white.opacity(0.6))
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(.vertical, 12)
                        }
                    }
                    .animation(.smooth(duration: 0.3), value: rows.map(\.id))
                    .padding(.bottom, 24)
                }
                .scrollIndicators(.hidden)
            }
        }
        .frame(maxHeight: .infinity)
    }

    private func row(_ song: HubPlaybackState.Upcoming) -> some View {
        let canPlay = song.index != nil && model.hub?.remoteRuns(HubCommandKind.playIndex) == true
        let canRemove = song.index != nil && model.hub?.remoteRuns(HubCommandKind.queueRemove) == true
        return HStack(spacing: 0) {
            Button { play(song) } label: {
                HStack(spacing: 12) {
                    ArtworkView(artwork: song.track.artwork, points: 44)
                        .frame(width: 44, height: 44)
                        .clipShape(.rect(cornerRadius: 5))
                    VStack(alignment: .leading, spacing: 1) {
                        Text(song.track.displayTitle).foregroundStyle(.white).lineLimit(1)
                        Text(song.track.artistLine).font(.footnote).foregroundStyle(.white.opacity(0.6)).lineLimit(1)
                    }
                    Spacer(minLength: 0)
                }
                .frame(maxHeight: .infinity)
                .contentShape(.rect)
                .accessibilityElement(children: .combine)
            }
            .buttonStyle(.plain)
            .contextMenu {
                if canPlay { Button("Play Now", systemImage: "play") { play(song) } }
                if canRemove { Button("Remove from Queue", systemImage: "minus.circle", role: .destructive) { remove(song) } }
                if let track = Track(hub: song.track) {
                    Divider()
                    TrackMenu(track: track)
                }
            }
            if canRemove {
                Button { remove(song) } label: {
                    Image(systemName: "minus.circle")
                        .font(.body)
                        .foregroundStyle(.white.opacity(0.6))
                        .frame(width: 44, height: 44)
                        .contentShape(.rect)
                }
                .buttonStyle(PressScale())
                .accessibilityLabel("Remove \(song.track.displayTitle) from the Queue")
                .padding(.trailing, -10)
            }
        }
        .frame(height: rowHeight)
        .transition(.opacity)
    }

    private func play(_ song: HubPlaybackState.Upcoming) {
        guard let index = song.index, model.hub?.remoteRuns(HubCommandKind.playIndex) == true else { return }
        model.hub?.sendToRemote(.playIndex(index, song.track))
    }

    private func remove(_ song: HubPlaybackState.Upcoming) {
        guard let index = song.index else { return }
        model.hub?.sendToRemote(.queueRemove(index, song.track))
    }
}

/// Devices and the display on the left, Lyrics and Playing Next on the right, as in this iPhone's own player.
struct RemoteBottomBar: View {
    let song: Track?
    let mode: NowPlayingMode
    let showDisplay: () -> Void
    @Environment(AppModel.self) private var model

    var body: some View {
        HStack(spacing: 6) {
            HubDevicesButton()
            Button(action: showDisplay) {
                Image(systemName: "sparkles.tv").font(.title3).frame(width: 44, height: 44)
            }
            .buttonStyle(.plain)
            .foregroundStyle(.white.opacity(0.7))
            .accessibilityLabel("Lyrics and Canvas Display")
            Spacer()
            lyricsButton
            modeButton(.queue, symbol: "list.bullet", label: "Playing Next")
        }
    }

    /// Dimmed when the song has no lyrics: a tap then says so instead of opening an empty page.
    @ViewBuilder private var lyricsButton: some View {
        if let song, model.hasNoLyrics(song), mode != .lyrics {
            Button {
                model.show(AppModel.Toast(text: String(localized: "No lyrics for this song", bundle: .app), symbol: "quote.bubble"))
            } label: {
                Image(systemName: "quote.bubble").font(.title3).frame(width: 44, height: 44)
            }
            .buttonStyle(.plain)
            .foregroundStyle(.white.opacity(0.35))
            .accessibilityLabel("Lyrics")
            .accessibilityValue("Not available")
        } else {
            modeButton(.lyrics, symbol: mode == .lyrics ? "quote.bubble.fill" : "quote.bubble", label: "Lyrics")
                .disabled(!(song.map { model.can(.lyrics, $0.provider) } ?? false))
        }
    }

    private func modeButton(_ wanted: NowPlayingMode, symbol: String, label: LocalizedStringKey) -> some View {
        let active = mode == wanted
        return Button {
            withAnimation(.smooth(duration: 0.4)) { model.nowPlayingMode = active ? .artwork : wanted }
        } label: {
            Image(systemName: symbol)
                .font(.title3)
                .frame(width: 44, height: 44)
                .background(active ? AnyShapeStyle(.white.opacity(0.18)) : AnyShapeStyle(.clear), in: .circle)
        }
        .buttonStyle(.plain)
        .foregroundStyle(.white.opacity(active ? 1 : 0.7))
        .accessibilityLabel(label)
        .accessibilityAddTraits(active ? .isSelected : [])
        .sensoryFeedback(.selection, trigger: active)
    }
}

/// Above the mini player: a device that was locked offers its music.
struct HubOfferBanner: View {
    let offer: HubSession.Remote
    @Environment(AppModel.self) private var model

    var body: some View {
        let busy = model.hub?.client.map { model.hub?.busyDevice == $0.deviceId } ?? false
        HStack(spacing: 8) {
            Image(systemName: HubDeviceRow.symbol(offer.device.kind))
                .font(.subheadline.weight(.semibold))
            VStack(alignment: .leading, spacing: 0) {
                Text("Continue from \(offer.device.name)").font(.subheadline.weight(.semibold))
                Text(verbatim: offer.track.displayTitle).font(.caption).foregroundStyle(.secondaryText)
            }
            .lineLimit(1)
            .accessibilityElement(children: .combine)
            Spacer(minLength: 4)
            Button { Task { await model.hub?.take(offer) } } label: {
                Group {
                    if busy { ProgressView() } else { Text("Play Here") }
                }
                .font(.subheadline.weight(.semibold))
                .foregroundStyle(Color.onAccent)
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .background(Color.songless.gradient, in: .capsule)
                .frame(minHeight: 44)
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .disabled(busy)
            Button { withAnimation { model.hub?.dismissOffer(offer) } } label: {
                Image(systemName: "xmark")
                    .font(.footnote.weight(.bold))
                    .foregroundStyle(.secondaryText)
                    .frame(width: 44, height: 44)
                    .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Dismiss")
        }
        .padding(.leading, 14)
        .glassEffect(.regular, in: .capsule)
        .accessibilityElement(children: .contain)
    }
}
