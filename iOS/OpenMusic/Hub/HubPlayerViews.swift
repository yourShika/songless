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
            let elsewhere = hub.remote != nil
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
                            ForEach(hub.otherDevices) { device in
                                Button { choose(device.id) } label: {
                                    HubDeviceRow(device: device, state: hub.state(of: device.id), isBusy: hub.busyDevice == device.id,
                                                 isActive: remote?.device.id == device.id)
                                }
                                .disabled(!device.online || !hub.isConnected)
                            }
                        } footer: {
                            VStack(alignment: .leading, spacing: 6) {
                                if !hub.isConnected {
                                    HubConnectionLabel(state: client.connectionState, stopCode: client.stopCode)
                                }
                                Text("Other devices see this iPhone while Songless is open or playing.")
                            }
                            .foregroundStyle(.secondaryText)
                        }
                    }
                    .buttonStyle(.plain)
                } else {
                    ContentUnavailableView {
                        Label("No Hub", systemImage: "hifispeaker.2")
                    } description: {
                        Text("Pair this iPhone with your Songless Hub to see your other devices and play on them.")
                    } actions: {
                        Button("Set Up Devices & Hub") {
                            dismiss()
                            model.isNowPlayingPresented = false
                            model.settingsPath = [.hub]
                            model.isSettingsPresented = true
                        }
                        .buttonStyle(.borderedProminent)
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

/// Above the mini player while another device plays: where, and a button to bring it here.
struct HubRemoteBanner: View {
    @Environment(AppModel.self) private var model
    @State private var isDevicesPresented = false

    var body: some View {
        if let hub = model.hub, let remote = hub.remote, let me = hub.client?.deviceId {
            HStack(spacing: 10) {
                Image(systemName: HubDeviceRow.symbol(remote.device.kind))
                    .font(.subheadline.weight(.semibold))
                Text("Playing on \(remote.device.name)")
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
                    .background(.white.opacity(0.22), in: .capsule)
                }
                .buttonStyle(.plain)
            }
            .foregroundStyle(.white)
            .padding(.leading, 14)
            .padding(.trailing, 6)
            .padding(.vertical, 6)
            .background(Color.songless.gradient, in: .capsule)
            .contentShape(.capsule)
            .onTapGesture { isDevicesPresented = true }
            .accessibilityElement(children: .contain)
            .sheet(isPresented: $isDevicesPresented) {
                HubDevicesSheet()
                    .environment(model)
                    .environment(\.locale, model.locale)
                    .presentationDetents([.medium, .large])
                    .presentationDragIndicator(.visible)
            }
        }
    }
}

/// Now Playing for another device: its song, artwork and position from what it publishes, with controls that send it
/// commands.
struct RemoteNowPlayingView: View {
    let remote: HubSession.Remote
    @Environment(AppModel.self) private var model
    @State private var palette: ArtworkPalette?

    var body: some View {
        let artwork = remote.track.artwork
        ZStack {
            Backdrop(palette: palette ?? ArtworkPalette.cached(artwork) ?? .neutral)
            VStack(spacing: 0) {
                topBar
                GeometryReader { geo in
                    let side = min(geo.size.width, geo.size.height)
                    ArtworkView(artwork: artwork, points: side)
                        .frame(width: side, height: side)
                        .clipShape(.rect(cornerRadius: 8))
                        .shadow(color: .black.opacity(0.45), radius: remote.state.isPlaying ? 28 : 12, y: remote.state.isPlaying ? 18 : 8)
                        .scaleEffect(remote.state.isPlaying ? 1 : 0.9)
                        .animation(.spring(response: 0.45, dampingFraction: 0.72), value: remote.state.isPlaying)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                        .accessibilityLabel("Artwork for \(remote.track.displayTitle)")
                }
                .padding(.vertical, 24)
                VStack(alignment: .leading, spacing: 2) {
                    MarqueeText(text: remote.track.displayTitle, font: .title2.weight(.heavy))
                    Text(remote.track.artistLine)
                        .font(.body.weight(.medium))
                        .foregroundStyle(.white.opacity(0.65))
                        .lineLimit(1)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .id(remote.track.id)
                .transition(.opacity)
                .padding(.bottom, 18)
                VStack(spacing: 14) {
                    RemoteScrubber(remote: remote)
                    RemoteTransport(remote: remote)
                    if let volume = remote.state.volume, remote.device.kind != HubDeviceKind.iPhone {
                        RemoteVolume(remote: remote, volume: volume)
                    }
                    HStack(spacing: 6) {
                        HubDevicesButton()
                        Spacer()
                    }
                }
                .padding(.bottom, 6)
            }
            .padding(.horizontal, 24)
            .padding(.bottom, 8)
        }
        .preferredColorScheme(.dark)
        .foregroundStyle(.white)
        .tint(.white)
        .animation(.easeInOut(duration: 0.3), value: remote.track.id)
        .task(id: remote.track.artworkUrl) {
            if let sampled = await ArtworkPalette.load(artwork) {
                withAnimation(.easeInOut(duration: 0.9)) { palette = sampled }
            }
        }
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
                Text("PLAYING ON")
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

private struct RemoteScrubber: View {
    let remote: HubSession.Remote
    @Environment(AppModel.self) private var model
    @State private var dragFraction: Double?

    var body: some View {
        let duration = Double(remote.track.durationMs ?? 0) / 1000
        TimelineView(.periodic(from: .now, by: 0.5)) { _ in
            let position = min(duration > 0 ? duration : .greatestFiniteMagnitude, model.hub?.livePosition(remote) ?? 0)
            let fraction = dragFraction ?? (duration > 0 ? min(1, max(0, position / duration)) : 0)
            VStack(spacing: 6) {
                GeometryReader { geo in
                    ZStack(alignment: .leading) {
                        Capsule().fill(.white.opacity(0.25))
                        Capsule().fill(.white).frame(width: max(0, geo.size.width * fraction))
                        Circle().fill(.white)
                            .frame(width: dragFraction == nil ? 12 : 16, height: dragFraction == nil ? 12 : 16)
                            .offset(x: max(0, geo.size.width * fraction - (dragFraction == nil ? 6 : 8)))
                    }
                    .frame(height: dragFraction == nil ? 4 : 6)
                    .frame(maxHeight: .infinity)
                    .contentShape(.rect)
                    .gesture(
                        DragGesture(minimumDistance: 0)
                            .onChanged { value in
                                guard duration > 0 else { return }
                                dragFraction = min(1, max(0, value.location.x / geo.size.width))
                            }
                            .onEnded { value in
                                guard duration > 0 else { return }
                                let f = min(1, max(0, value.location.x / geo.size.width))
                                model.hub?.sendToRemote(.seek(Int64(f * duration * 1000)))
                                dragFraction = nil
                            }
                    )
                }
                .frame(height: 22)
                HStack {
                    Text(Scrubber.format(fraction * duration))
                    Spacer()
                    Text(Scrubber.format(duration))
                }
                .font(.caption.weight(.medium).monospacedDigit())
                .foregroundStyle(.white.opacity(0.6))
            }
            .accessibilityElement()
            .accessibilityLabel("Position")
            .accessibilityValue("\(Scrubber.format(fraction * duration)) of \(Scrubber.format(duration))")
            .accessibilityAdjustableAction { direction in
                let step: Double = direction == .increment ? 10 : -10
                model.hub?.sendToRemote(.seek(Int64(max(0, min(duration, position + step)) * 1000)))
            }
        }
        .animation(.spring(response: 0.3, dampingFraction: 0.8), value: dragFraction == nil)
    }
}

private struct RemoteTransport: View {
    let remote: HubSession.Remote
    @Environment(AppModel.self) private var model

    var body: some View {
        let playing = remote.state.isPlaying
        HStack {
            Spacer()
            Button { model.hub?.sendToRemote(.previous) } label: {
                Image(systemName: "backward.fill").font(.system(size: 32))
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
                Image(systemName: "forward.fill").font(.system(size: 32))
            }
            .accessibilityLabel("Next")
            Spacer()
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
