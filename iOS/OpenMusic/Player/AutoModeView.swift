import OpenMusicCore
import SwiftUI

/// Auto Mode on screen: the cover, the song in large letters and few, very large buttons. No lyrics, no queue, no
/// progress bar to aim for. Upright and sideways.
struct AutoModeView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.verticalSizeClass) private var verticalSizeClass
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var palette: ArtworkPalette?

    var body: some View {
        let track = model.player.current
        ZStack {
            if model.autoMode.plainBackground {
                Color.black.ignoresSafeArea()
            } else {
                Backdrop(palette: palette ?? ArtworkPalette.cached(track?.artwork) ?? .neutral, dimmed: true)
            }
            GeometryReader { geo in
                if verticalSizeClass == .compact { sideways(track, in: geo.size) } else { upright(track, in: geo.size) }
            }
            .padding(.horizontal, 20)
            .padding(.vertical, 8)
        }
        .foregroundStyle(.white)
        .environment(\.colorScheme, .dark)
        .statusBarHidden(false)
        .persistentSystemOverlays(.hidden)
        .onAppear { PlayerOrientation.allowLandscape(true) }
        .onDisappear { PlayerOrientation.allowLandscape(false) }
        .task(id: track?.id) {
            guard let sampled = await ArtworkPalette.load(track?.artwork) else { return }
            withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.6)) { palette = sampled }
            ArtworkPalette.remember(sampled, for: track?.artwork)
        }
        .accessibilityAction(.escape, close)
    }

    private func upright(_ track: Track?, in size: CGSize) -> some View {
        // The cover takes what the words and buttons leave.
        let side = max(120, min(size.width, size.height - (hasBottomRow ? 400 : 300)))
        return VStack(spacing: 18) {
            cover(track, side: side)
                .frame(maxWidth: .infinity)
                .overlay(alignment: .topTrailing) { closeButton.padding(.top, 8).padding(.trailing, 8) }
            Spacer(minLength: 0)
            title(track, alignment: .center)
            Spacer(minLength: 0)
            transport
            if hasBottomRow { bottomRow(track) }
        }
        .frame(width: size.width, height: size.height)
    }

    private func sideways(_ track: Track?, in size: CGSize) -> some View {
        let side = max(100, min(size.height, size.width * 0.4))
        return HStack(spacing: 24) {
            cover(track, side: side)
            VStack(spacing: 12) {
                HStack(alignment: .top, spacing: 12) {
                    title(track, alignment: .leading)
                    closeButton
                }
                Spacer(minLength: 0)
                transport
                if hasBottomRow { bottomRow(track) }
            }
        }
        .frame(width: size.width, height: size.height)
    }

    // MARK: Parts

    private func close() {
        model.autoMode.changedByHand()
        model.autoMode.isPresented = false
    }

    private var closeButton: some View {
        Button(action: close) {
            Image(systemName: "xmark")
                .font(.system(size: 24, weight: .bold))
                .frame(width: 60, height: 60)
                .background(.black.opacity(0.45), in: .circle)
                .contentShape(.circle)
        }
        .buttonStyle(PressScale())
        .accessibilityLabel("Close Auto Mode")
    }

    private func cover(_ track: Track?, side: CGFloat) -> some View {
        ArtworkView(artwork: track?.artwork, points: side)
            .frame(width: side, height: side)
            .clipShape(.rect(cornerRadius: 18))
            .shadow(color: .black.opacity(0.4), radius: 20, y: 10)
            .accessibilityHidden(true)
    }

    private func title(_ track: Track?, alignment: HorizontalAlignment) -> some View {
        VStack(alignment: alignment, spacing: 4) {
            Group {
                if let track { Text(verbatim: track.displayTitle) } else { Text("Nothing is playing") }
            }
            .font(.system(size: 34, weight: .bold))
            .lineLimit(2)
            .minimumScaleFactor(0.6)
            if model.player.isWaitingForConnection {
                WaitingForConnection().font(.system(size: 22, weight: .semibold))
            } else if let track {
                Text(verbatim: track.artistLine)
                    .font(.system(size: 24, weight: .semibold))
                    .foregroundStyle(.white.opacity(0.8))
                    .lineLimit(1)
                    .minimumScaleFactor(0.7)
            }
        }
        .multilineTextAlignment(alignment == .center ? .center : .leading)
        .frame(maxWidth: .infinity, alignment: Alignment(horizontal: alignment, vertical: .center))
        .accessibilityElement(children: .combine)
    }

    private var transport: some View {
        let player = model.player
        let isLoading = player.state == .loading || player.state == .buffering
        return HStack(spacing: 0) {
            Button { player.previous() } label: { skip("backward.fill") }
                .accessibilityLabel("Previous")
            Button {
                // Nothing in the queue yet: the liked songs or the downloads.
                if player.current == nil { Task { await startAnything() } } else { player.togglePlayPause() }
            } label: {
                Image(systemName: player.isPlaying ? "pause.fill" : "play.fill")
                    .font(.system(size: 54, weight: .bold))
                    .contentTransition(.symbolEffect(.replace))
                    .foregroundStyle(.black)
                    .frame(width: 116, height: 116)
                    .background(.white, in: .circle)
                    .contentShape(.circle)
                    .background {
                        LoadingRing(color: .white.opacity(0.85), active: isLoading)
                            .frame(width: 128, height: 128)
                            .opacity(isLoading ? 1 : 0)
                            .accessibilityHidden(true)
                    }
            }
            .accessibilityLabel(player.isPlaying ? "Pause" : "Play")
            .accessibilityValue(isLoading ? String(localized: "Loading", bundle: .app) : "")
            Button { player.next() } label: { skip("forward.fill") }
                .accessibilityLabel("Next")
        }
        .buttonStyle(PressScale())
        .sensoryFeedback(.impact(weight: .heavy), trigger: player.isPlaying)
        .sensoryFeedback(.impact(weight: .medium), trigger: player.current?.id)
    }

    private func skip(_ symbol: String) -> some View {
        Image(systemName: symbol)
            .font(.system(size: 46, weight: .bold))
            .frame(maxWidth: .infinity, minHeight: 116)
            .contentShape(.rect)
    }

    private var hasBottomRow: Bool { model.autoMode.showsLike || model.autoMode.button != .none }

    private func bottomRow(_ track: Track?) -> some View {
        HStack(spacing: 14) {
            if model.autoMode.showsLike {
                let liked = track.map(model.isLiked) ?? false
                Button {
                    guard let track else { return }
                    if model.canLike(track) {
                        model.toggleLike(track)
                    } else {
                        model.show(AppModel.Toast(text: String(localized: "Sign in to \(track.chosen.provider.displayName) to like its songs.", bundle: .app), symbol: "heart"))
                    }
                } label: {
                    Image(systemName: liked ? "heart.fill" : "heart")
                        .font(.system(size: 36, weight: .bold))
                        .contentTransition(.symbolEffect(.replace))
                        .foregroundStyle(liked ? Color.pink : .white)
                        .frame(maxWidth: model.autoMode.button == .none ? .infinity : 96, minHeight: 84)
                        .background(.white.opacity(0.16), in: .rect(cornerRadius: 24))
                        .contentShape(.rect)
                }
                .disabled(track == nil)
                .accessibilityLabel(liked ? "Unlike" : "Like")
                .sensoryFeedback(.success, trigger: liked) { _, new in new }
            }
            if let title = model.autoMode.button.title {
                Button { Task { await start(model.autoMode.button) } } label: {
                    Label { Text(title).lineLimit(2).minimumScaleFactor(0.7) } icon: { Image(systemName: model.autoMode.button.symbol) }
                        .font(.system(size: 24, weight: .bold))
                        .padding(.horizontal, 14)
                        .frame(maxWidth: .infinity, minHeight: 84)
                        .background(.white.opacity(0.16), in: .rect(cornerRadius: 24))
                        .contentShape(.rect)
                }
                .disabled(model.autoMode.button == .radio && track == nil)
            }
        }
        .buttonStyle(PressScale())
    }

    private func startAnything() async { say(await model.playAnything()) }

    private func start(_ button: AutoModeButton) async {
        switch button {
        case .downloads: say(model.playDownloads(shuffled: true))
        case .liked: say(await model.playLiked(shuffled: true))
        case .radio: say(await model.run(.radio))
        case .none: break
        }
    }

    private func say(_ answer: AppModel.CommandAnswer?) {
        guard let answer else { return }
        model.show(AppModel.Toast(text: answer.text, symbol: answer.symbol), seconds: answer.worked ? 2 : 4)
    }
}

extension AutoModeButton {
    var title: LocalizedStringKey? {
        switch self {
        case .downloads: "Shuffle Downloads"
        case .liked: "Shuffle Liked Songs"
        case .radio: "Start Radio"
        case .none: nil
        }
    }

    var symbol: String {
        switch self {
        case .downloads: "arrow.down.circle.fill"
        case .liked: "heart.circle.fill"
        case .radio: "dot.radiowaves.left.and.right"
        case .none: "minus"
        }
    }
}
