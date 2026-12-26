import OpenMusicCore
import SonglessHubKit
import SwiftUI

// MARK: - Devices button and sheet

/// Now Playing's Devices button, beside AirPlay: the devices on the hub, and where the music plays. Only once this
/// iPhone is paired with a hub: before, it was a second speaker icon next to AirPlay that led nowhere useful.
struct HubDevicesButton: View {
    @Environment(AppModel.self) private var model
    @State private var isPresented = false

    var body: some View {
        if let hub = model.hub, hub.isPaired {
            // Elsewhere, or on several devices at once.
            let elsewhere = hub.remote != nil || hub.sync.isActive
            Button { isPresented = true } label: {
                Image(systemName: elsewhere ? "hifispeaker.and.homepod.fill" : "hifispeaker.and.homepod")
                    .font(.title3)
                    .symbolEffect(.pulse, isActive: hub.busyDevice != nil)
                    .frame(width: 44, height: 44)
            }
            .buttonStyle(.plain)
            .foregroundStyle(elsewhere ? AnyShapeStyle(Color.songless) : AnyShapeStyle(.white.opacity(0.7)))
            .accessibilityLabel("Devices")
            .sheet(isPresented: $isPresented) {
                HubDevicesSheet()
                    .sheetToasts()
                    .environment(model)
                    .environment(\.locale, model.locale)
                    .presentationDetents([.medium, .large])
                    .presentationDragIndicator(.visible)
            }
        }
    }
}

/// "This iPhone" and the other devices on the hub with what they play. Tapping one moves playback there.
struct HubDevicesSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Group {
                if let hub = model.hub, let client = hub.client {
                    let remote = hub.remote
                    List {
                        Section {
                            Button { choose(client.deviceId) } label: { thisIPhone(remote: remote, busy: hub.busyDevice == client.deviceId) }
                            if client.isLibraryOnly {
                                Text("Away from home, your server only syncs. At home you can play on your other devices again.")
                                    .foregroundStyle(.secondaryText)
                            } else {
                                ForEach(hub.otherDevices) { device in
                                    Button { choose(device.id) } label: {
                                        HubDeviceRow(device: device, state: hub.state(of: device.id), plays: hub.plays(device.id), isBusy: hub.busyDevice == device.id,
                                                     isActive: remote?.device.id == device.id)
                                    }
                                    .disabled(!device.online || !hub.isConnected)
                                }
                            }
                        } footer: {
                            VStack(alignment: .leading, spacing: 6) {
                                if !hub.isConnected {
                                    HubConnectionLabel(client: client)
                                }
                                if !client.isLibraryOnly { Text("Other devices see this iPhone while Songless is open or playing.") }
                            }
                            .foregroundStyle(.secondaryText)
                        }
                        TogetherSection()
                    }
                    .buttonStyle(.plain)
                } else {
                    ContentUnavailableView {
                        Label("No Hub", systemImage: "hifispeaker.2")
                    } description: {
                        Text("Pair this iPhone with your Songless Hub to see your other devices and play on them.")
                    } actions: {
                        Button {
                            dismiss()
                            model.openSettings([.hub])
                        } label: {
                            Text("Set Up Devices & Hub").onAccentLabel()
                        }
                        .buttonStyle(.borderedProminent)
                        .tint(Color.songless)
                    }
                }
            }
            .navigationTitle("Devices")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done", systemImage: "checkmark") { dismiss() }
                }
            }
        }
    }

    private func thisIPhone(remote: HubSession.Remote?, busy: Bool) -> some View {
        let player = model.player
        let here = remote == nil
        return HStack(spacing: 12) {
            Image(systemName: "iphone")
                .font(.system(size: 20))
                .frame(width: 34, height: 34)
                .foregroundStyle(here ? Color.songless : .primary)
            VStack(alignment: .leading, spacing: 2) {
                Text("This iPhone").foregroundStyle(here ? Color.songless : .primary)
                Group {
                    if let track = player.current {
                        let line = track.artistLine.isEmpty ? track.displayTitle : "\(track.displayTitle) · \(track.artistLine)"
                        player.isPlaying ? Text(verbatim: line) : Text("Paused: \(line)")
                    } else {
                        Text("Not playing")
                    }
                }
                .font(.footnote)
                .foregroundStyle(.secondaryText)
                .lineLimit(1)
            }
            Spacer(minLength: 0)
            if busy {
                ProgressView()
            } else if here, player.isPlaying {
                Image(systemName: "waveform")
                    .symbolEffect(.variableColor.iterative, options: .repeating)
                    .foregroundStyle(Color.songless)
            }
        }
        .contentShape(.rect)
    }

    private func choose(_ id: String) {
        guard let hub = model.hub else { return }
        Task {
            await hub.play(on: id)
            dismiss()
        }
    }
}

// MARK: - Playing elsewhere

/// Above the mini player while another device plays, or stands paused: where, and a button to bring it here.
struct HubRemoteBanner: View {
    @Environment(AppModel.self) private var model
    @State private var isDevicesPresented = false

    var body: some View {
        if let hub = model.hub, let remote = hub.remote, let me = hub.client?.deviceId {
            HStack(spacing: 10) {
                Image(systemName: HubDeviceRow.symbol(remote.device.kind))
                    .font(.subheadline.weight(.semibold))
                (remote.plays ? Text("Playing on \(remote.device.name)") : Text("Paused on \(remote.device.name)"))
                    .font(.subheadline.weight(.semibold))
                    .lineLimit(1)
                Spacer(minLength: 8)
                Button {
                    Task { await hub.play(on: me) }
                } label: {
                    Group {
                        if hub.busyDevice == me { ProgressView() } else { Text("Play Here") }
                    }
                    .font(.subheadline.weight(.semibold))
                    .padding(.horizontal, 12)
                    .padding(.vertical, 6)
                    .background(Color.onAccent.opacity(0.22), in: .capsule)
                }
                .buttonStyle(.plain)
            }
            .foregroundStyle(Color.onAccent)
            .padding(.leading, 14)
            .padding(.trailing, 6)
            .padding(.vertical, 6)
            .background(Color.songless.gradient, in: .capsule)
            .contentShape(.capsule)
            .onTapGesture { isDevicesPresented = true }
            .accessibilityElement(children: .contain)
            .sheet(isPresented: $isDevicesPresented) {
                HubDevicesSheet()
                    .sheetToasts()
                    .environment(model)
                    .environment(\.locale, model.locale)
                    .presentationDetents([.medium, .large])
                    .presentationDragIndicator(.visible)
            }
        }
    }
}

/// Now Playing for another device: its song, artwork and position from what it publishes, with controls that send it
/// commands. Lyrics and Playing Next take the artwork's place as in this iPhone's own player; the display button fills
/// the screen with the lyrics and the Canvas (`RemoteDisplay`). Shuffle, repeat, the heart and the queue's buttons show
/// only for a device that runs them.
struct RemoteNowPlayingView: View {
    let remote: HubSession.Remote
    @Environment(AppModel.self) private var model
    @State private var palette: ArtworkPalette?
    @State private var clock = RemoteClock()
    @State private var showsDisplay = false

    var body: some View {
        let artwork = remote.track.artwork
        let colors = palette ?? ArtworkPalette.cached(artwork) ?? .neutral
        ZStack {
            Backdrop(palette: colors, dimmed: mode == .lyrics || showsDisplay)
            if showsDisplay {
                RemoteDisplay(remote: remote, accent: colors.accent) {
                    withAnimation(.easeInOut(duration: 0.35)) { showsDisplay = false }
                    if mode != .lyrics { model.karaoke = false }
                }
                // The display doesn't close with a swipe.
                .environment(\.swipeDownToClose, nil)
                .transition(.opacity)
            } else {
                player(artwork, accent: colors.accent).transition(.opacity)
            }
        }
        .preferredColorScheme(.dark)
        .foregroundStyle(.white)
        .tint(.white)
        .environment(\.remoteClock, clock)
        .animation(.easeInOut(duration: 0.3), value: remote.track.id)
        .animation(.easeInOut(duration: 0.4), value: mode)
        .task(id: remote.track.artworkUrl) {
            if let sampled = await ArtworkPalette.load(artwork, patience: .view) {
                withAnimation(.easeInOut(duration: 0.9)) { palette = sampled }
            }
        }
        .task(id: clockKey) {
            if let hub = model.hub { await clock.follow(hub) }
        }
        .task(id: model.hub?.isReachable(remote.device)) { await model.hub?.waitForWatched(remote.device) }
        .onChange(of: remote.device.id, initial: true) { _, id in
            model.hub?.watched = id
            model.hub?.watchLost = false
        }
        // Karaoke belongs to the full lyrics, as in this iPhone's own player.
        .onChange(of: mode) { _, mode in if mode != .lyrics, !showsDisplay { model.karaoke = false } }
        .onDisappear {
            model.hub?.watched = nil
            model.karaoke = false
        }
    }

    /// Changes with every state the device publishes.
    private var clockKey: String {
        "\(remote.device.id)|\(remote.track.id)|\(remote.state.positionMs)|\(remote.state.positionAt ?? 0)|\(remote.state.isPlaying)"
    }

    /// The song as this app knows it; nil from a service it doesn't have.
    private var song: Track? { Track(hub: remote.track) }

    /// Lyrics and Playing Next as chosen, except where there is nothing to show them for.
    private var mode: NowPlayingMode {
        if model.nowPlayingMode == .lyrics, !(song.map(model.hasLyricsSource) ?? false) { return .artwork }
        return model.nowPlayingMode
    }

    private func player(_ artwork: Artwork?, accent: Color) -> some View {
        VStack(spacing: 0) {
            topBar.closesOnSwipeDown()
            switch mode {
            case .artwork:
                GeometryReader { geo in
                    let side = min(geo.size.width, geo.size.height)
                    ArtworkView(artwork: artwork, points: side)
                        .frame(width: side, height: side)
                        .clipShape(.rect(cornerRadius: 8))
                        .shadow(color: .black.opacity(0.45), radius: remote.plays ? 28 : 12, y: remote.plays ? 18 : 8)
                        .scaleEffect(remote.plays ? 1 : 0.9)
                        .animation(.spring(response: 0.45, dampingFraction: 0.72), value: remote.plays)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                        .accessibilityLabel("Artwork for \(remote.track.displayTitle)")
                }
                .padding(.vertical, 24)
                .closesOnSwipeDown()
                RemoteTitleRow(remote: remote, large: true)
                    .id(remote.track.id)
                    .transition(.opacity)
                    .padding(.bottom, 18)
                    .closesOnSwipeDown()
            case .lyrics:
                RemoteCompactHeader(remote: remote).closesOnSwipeDown()
                if let song { LyricsPane(track: song, accent: accent).id(song.id) }
            case .queue:
                RemoteCompactHeader(remote: remote).closesOnSwipeDown()
                RemoteQueuePane(remote: remote)
            }
            VStack(spacing: 14) {
                RemoteScrubber(remote: remote)
                RemoteTransport(remote: remote)
                if let volume = remote.state.volume, remote.device.kind != HubDeviceKind.iPhone {
                    RemoteVolume(remote: remote, volume: volume)
                }
                RemoteBottomBar(song: song, mode: mode) {
                    withAnimation(.easeInOut(duration: 0.35)) { showsDisplay = true }
                }
            }
            .padding(.bottom, 6)
            .closesOnSwipeDown()
        }
        .padding(.horizontal, 24)
        .padding(.bottom, 8)
    }

    private var topBar: some View {
        HStack(spacing: 0) {
            Button { model.isNowPlayingPresented = false } label: {
                Image(systemName: "chevron.down")
                    .font(.system(size: 19, weight: .bold))
                    .frame(width: 44, height: 44)
                    .contentShape(.rect)
            }
            .buttonStyle(PressScale())
            .accessibilityLabel("Close Now Playing")
            VStack(spacing: 2) {
                (model.hub?.isReachable(remote.device) == false ? Text("Connecting…") : remote.plays ? Text("PLAYING ON") : Text("PAUSED ON"))
                    .font(.caption2.weight(.bold))
                    .tracking(1.4)
                    .foregroundStyle(.white.opacity(0.6))
                Label(remote.device.name, systemImage: HubDeviceRow.symbol(remote.device.kind))
                    .font(.footnote.weight(.bold))
                    .lineLimit(1)
            }
            .frame(maxWidth: .infinity)
            .accessibilityElement(children: .combine)
            PlayHereButton()
        }
        .padding(.top, 4)
        .padding(.horizontal, -10)
    }
}

/// Brings the remote's playback to this iPhone.
private struct PlayHereButton: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let hub = model.hub, let me = hub.client?.deviceId {
            Button {
                Task { await hub.play(on: me) }
            } label: {
                Group {
                    if hub.busyDevice == me {
                        ProgressView()
                    } else {
                        Image(systemName: "iphone.radiowaves.left.and.right")
                            .font(.system(size: 19, weight: .semibold))
                    }
                }
                .frame(width: 44, height: 44)
                .contentShape(.rect)
            }
            .buttonStyle(PressScale())
            .accessibilityLabel("Play Here")
        }
    }
}

struct RemoteScrubber: View {
    let remote: HubSession.Remote
    /// Told when a finger takes the bar and when it lets go.
    var scrubs: (Bool) -> Void = { _ in }
    @Environment(AppModel.self) private var model
    @Environment(\.swipeDownToClose) private var closing
    /// The lyrics' clock: a seek through it moves them at once, and one after a tapped line replaces that one.
    @Environment(\.remoteClock) private var clock
    @State private var drag: ScrubDrag?

    var body: some View {
        let duration = Double(remote.track.durationMs ?? 0) / 1000
        TimelineView(.periodic(from: .now, by: 0.5)) { _ in
            let position = min(duration > 0 ? duration : .greatestFiniteMagnitude, model.hub?.livePosition(remote) ?? 0)
            let played = duration > 0 ? min(1, max(0, position / duration)) : 0
            let fraction = drag?.fraction ?? played
            VStack(spacing: 6) {
                GeometryReader { geo in
                    ZStack(alignment: .leading) {
                        Capsule().fill(.white.opacity(0.25))
                        Capsule().fill(.white).frame(width: max(0, geo.size.width * fraction))
                        Circle().fill(.white)
                            .frame(width: drag == nil ? 12 : 16, height: drag == nil ? 12 : 16)
                            .offset(x: max(0, geo.size.width * fraction - (drag == nil ? 6 : 8)))
                    }
                    .frame(height: drag == nil ? 4 : 6)
                    .scrubbing($drag, from: played, width: geo.size.width, enabled: duration > 0, closing: closing) {
                        seek(to: $0 * duration)
                    }
                }
                .scrubBarHeight()
                HStack {
                    Text(Scrubber.format(fraction * duration))
                    Spacer()
                    Text(Scrubber.format(duration))
                }
                .font(.caption.weight(.medium).monospacedDigit())
                .foregroundStyle(.white.opacity(0.6))
                .allowsHitTesting(false)
            }
            .accessibilityElement()
            .accessibilityLabel("Position")
            .accessibilityValue("\(Scrubber.format(fraction * duration)) of \(Scrubber.format(duration))")
            .accessibilityAdjustableAction { direction in
                let step: Double = direction == .increment ? 10 : -10
                seek(to: max(0, min(duration, position + step)))
            }
        }
        .animation(.spring(response: 0.3, dampingFraction: 0.8), value: drag == nil)
        .onChange(of: drag == nil) { _, free in scrubs(!free) }
    }

    private func seek(to time: TimeInterval) {
        if let clock { clock.seek(to: time) } else { model.hub?.sendToRemote(.seek(Int64(time * 1000))) }
    }
}

struct RemoteTransport: View {
    let remote: HubSession.Remote
    @Environment(AppModel.self) private var model

    var body: some View {
        // Loading its next song it plays.
        let playing = remote.plays
        let hub = model.hub
        HStack {
            if hub?.remoteRuns(HubCommandKind.setShuffle) == true {
                let on = remote.state.shuffle == true
                ModeToggle(symbol: "shuffle", isOn: on, label: "Shuffle") { hub?.sendToRemote(.setShuffle(!on)) }
            }
            Spacer()
            Button { model.hub?.sendToRemote(.previous) } label: {
                Image(systemName: "backward.fill").font(.system(size: 32)).skipButtonArea()
            }
            .accessibilityLabel("Previous")
            Spacer()
            Button { model.hub?.sendToRemote(playing ? .pause : .play) } label: {
                Image(systemName: playing ? "pause.fill" : "play.fill")
                    .font(.system(size: 28, weight: .bold))
                    .contentTransition(.symbolEffect(.replace))
                    .foregroundStyle(.black)
                    .frame(width: 68, height: 68)
                    .background(.white, in: .circle)
                    .shadow(color: .black.opacity(0.25), radius: 10, y: 4)
            }
            .accessibilityLabel(playing ? "Pause" : "Play")
            Spacer()
            Button { model.hub?.sendToRemote(.next) } label: {
                Image(systemName: "forward.fill").font(.system(size: 32)).skipButtonArea()
            }
            .accessibilityLabel("Next")
            Spacer()
            if hub?.remoteRuns(HubCommandKind.setRepeat) == true {
                let mode = remote.state.repeat ?? "off"
                ModeToggle(symbol: mode == "one" ? "repeat.1" : "repeat", isOn: mode != "off",
                           label: mode == "one" ? "Repeat One" : mode == "all" ? "Repeat All" : "Repeat Off") {
                    hub?.sendToRemote(.setRepeat(mode == "off" ? "all" : mode == "all" ? "one" : "off"))
                }
            }
        }
        .buttonStyle(PressScale())
        .sensoryFeedback(.impact(weight: .medium), trigger: playing)
        .padding(.vertical, 4)
    }
}

/// The other device's own volume (a PC's), sent when the finger lifts.
private struct RemoteVolume: View {
    let remote: HubSession.Remote
    let volume: Double
    @Environment(AppModel.self) private var model
    @State private var dragging: Double?

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "speaker.fill").font(.caption)
            Slider(value: Binding(get: { dragging ?? volume }, set: { dragging = $0 }), in: 0...1, onEditingChanged: { editing in
                if !editing, let value = dragging {
                    model.hub?.sendToRemote(.setVolume(value))
                    // Keep the finger's value until the device publishes its new volume.
                    Task {
                        try? await Task.sleep(for: .seconds(1.5))
                        dragging = nil
                    }
                }
            })
            .tint(.white)
            .accessibilityLabel("Volume on \(remote.device.name)")
            Image(systemName: "speaker.wave.3.fill").font(.caption)
        }
        .foregroundStyle(.white.opacity(0.6))
    }
}
