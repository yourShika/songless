import OpenMusicCore
import SonglessHubKit
import SwiftUI

/// "Play in Sync" in `TogetherSection`.
struct SyncRow: View {
    let sync: SyncSession

    var body: some View {
        TogetherLabel(symbol: "hifispeaker.2.fill", title: "Play in Sync", isOn: sync.isActive) {
            if let room = sync.room {
                Text("Devices: \(room.members.count)")
            } else {
                Text("Your devices play the same song at the same time.")
            }
        }
    }
}

/// Playing in sync: start or leave, who plays along and how they get on, and the delay of this iPhone's speaker.
struct SyncPage: View {
    @Environment(AppModel.self) private var model
    @AppStorage(SyncSession.delayKey) private var delay = 0

    var body: some View {
        Form {
            if let hub = model.hub {
                let sync = hub.sync
                if sync.isAvailable || sync.isActive {
                    group(sync)
                    devices(hub, sync)
                } else {
                    Section {
                        Label {
                            VStack(alignment: .leading, spacing: 2) {
                                Text("Your hub connects the devices")
                                (hub.isConnected ? Text("This hub can't do it yet. Update it to the latest version.") : Text("Not connected to your hub."))
                                    .font(.footnote)
                                    .foregroundStyle(.secondaryText)
                            }
                        } icon: {
                            Image(systemName: "hifispeaker.2")
                        }
                        .accessibilityElement(children: .combine)
                    }
                }
                sound(sync)
            }
        }
        .navigationTitle("Play in Sync")
        .navigationBarTitleDisplayMode(.inline)
    }

    private func group(_ sync: SyncSession) -> some View {
        Section {
            if sync.isActive {
                Button(role: .destructive) { sync.stop() } label: { Label("Stop Playing Along", systemImage: "stop.circle") }
            } else {
                Button {
                    Task { if sync.room == nil { await sync.start() } else { await sync.join() } }
                } label: {
                    HStack {
                        if sync.room == nil {
                            Label("Start Playing in Sync", systemImage: "hifispeaker.2.fill")
                        } else {
                            Label("Play Along", systemImage: "play.circle")
                        }
                        Spacer()
                        if sync.isStarting { ProgressView() }
                    }
                }
                .disabled(sync.isStarting)
            }
            if let room = sync.room, let song = room.track {
                HStack(spacing: 12) {
                    ArtworkView(artwork: song.artwork, points: 44)
                        .frame(width: 44, height: 44)
                        .clipShape(.rect(cornerRadius: 6))
                    VStack(alignment: .leading, spacing: 2) {
                        Text(verbatim: song.displayTitle).lineLimit(1)
                        (room.phase == HubSyncPhase.paused ? Text("Paused") : Text("Playing"))
                            .font(.footnote)
                            .foregroundStyle(.secondaryText)
                    }
                }
                .accessibilityElement(children: .combine)
            }
            if sync.isPrivate {
                Label("One of the devices is in a Private Session. Meanwhile none of them remembers the songs.", systemImage: "eye.slash")
                    .font(.footnote)
                    .foregroundStyle(.secondaryText)
            }
        } footer: {
            Text("Your devices play the same song at the same time, in one room or several. Each one loads it itself, with its own account. Pause, skip and the queue count for all of them.")
                .foregroundStyle(.secondaryText)
        }
    }

    // MARK: The devices

    private func devices(_ hub: HubSession, _ sync: SyncSession) -> some View {
        let me = hub.client?.deviceId ?? ""
        // Who plays along first.
        let others = hub.otherDevices.filter { sync.member($0.id) != nil } + hub.otherDevices.filter { sync.member($0.id) == nil }
        return Section {
            SyncDeviceRow(symbol: "iphone", name: Text("This iPhone"), member: sync.member(me), idle: Text("Doesn't play along"))
            ForEach(others) { device in
                let member = sync.member(device.id), can = device.runs(HubCommandKind.syncJoin)
                HStack(spacing: 8) {
                    SyncDeviceRow(symbol: HubDeviceRow.symbol(device.kind), name: Text(verbatim: device.name), member: member,
                                  idle: !device.online ? Text("Offline") : can ? Text("Doesn't play along") : Text("Needs the latest Songless"))
                    if device.online, member != nil, device.runs(HubCommandKind.syncLeave) {
                        Button("Remove") { Task { await sync.remove(device) } }
                            .accessibilityLabel("Remove “\(device.name)”")
                            .modifier(SyncActionSize())
                    } else if device.online, member == nil, can {
                        Button("Let It Play Along") { Task { await sync.add(device) } }
                            .accessibilityLabel("Let \(device.name) Play Along")
                            .disabled(sync.isStarting)
                            .modifier(SyncActionSize())
                    }
                }
            }
            if others.isEmpty { Text("No other device is paired with your hub yet.").foregroundStyle(.secondaryText) }
        } header: {
            Text("Devices").foregroundStyle(.secondaryText)
        }
    }

    // MARK: This iPhone's speaker

    private func sound(_ sync: SyncSession) -> some View {
        let text = delay == 0 ? Text("No delay") : delay > 0 ? Text("\(delay) ms earlier") : Text("\(-delay) ms later")
        return Section {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text("Delay of This Device")
                    Spacer()
                    text.foregroundStyle(.secondaryText).monospacedDigit()
                }
                .accessibilityHidden(true)
                Slider(value: Binding(get: { Double(delay) }, set: { delay = Int($0.rounded()) }),
                       in: -Double(SyncSession.maxDelayMs)...Double(SyncSession.maxDelayMs), step: 10)
                    .accessibilityLabel("Delay of This Device")
                    .accessibilityValue(text)
            }
            Button("Reset") { delay = 0 }.disabled(delay == 0)
        } header: {
            Text("This Device's Sound").foregroundStyle(.secondaryText)
        } footer: {
            VStack(alignment: .leading, spacing: 8) {
                Text("Bluetooth speakers sound a little late. When this device is heard after the others, move to the right until they sound as one; when before them, to the left.")
                Text("Meanwhile every song plays whole and as it is: transitions, Flow, Skip Silence, a song's own tempo and its own start and end rest on every device. Songs that only Spotify's app can play don't play along.")
            }
            .foregroundStyle(.secondaryText)
        }
        .onChange(of: delay) { sync.delayChanged() }
    }
}

/// A device and what it does in the group, in words and with a mark.
private struct SyncDeviceRow: View {
    let symbol: String
    let name: Text
    let member: HubSyncMember?
    /// While it doesn't play along.
    let idle: Text

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: symbol)
                .font(.system(size: 20))
                .frame(width: 34, height: 34)
                .foregroundStyle(member == nil ? .primary : Color.songless)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                name.lineLimit(1)
                status.font(.footnote).foregroundStyle(.secondaryText)
            }
            Spacer(minLength: 0)
            if let mark {
                Image(systemName: mark.0).foregroundStyle(mark.1).accessibilityHidden(true)
            }
        }
        .accessibilityElement(children: .combine)
    }

    private var mark: (String, Color)? {
        switch member?.status {
        case nil: nil
        case HubSyncStatus.ready: ("checkmark.circle.fill", .green)
        case HubSyncStatus.cannot: ("exclamationmark.triangle.fill", .orange)
        case HubSyncStatus.away: ("wifi.slash", .secondary)
        default: ("arrow.down.circle", .secondary)
        }
    }

    private var status: Text {
        guard let member else { return idle }
        switch member.status {
        case HubSyncStatus.ready: return Text("Plays along")
        case HubSyncStatus.away: return Text("Out of reach. It comes back in by itself.")
        case HubSyncStatus.cannot:
            let why = switch member.reason {
            case HubSyncReason.service: Text("it can't play songs of this service")
            case HubSyncReason.notTimed: Text("Spotify's app plays this one")
            case HubSyncReason.otherVersion: Text("it only has another recording")
            default: Text("the song can't be played there")
            }
            return Text("\(Text("Waits for the next song")): \(why)")
        default: return Text("Gets the song ready")
        }
    }
}

/// A button beside a device, with room for a finger.
private struct SyncActionSize: ViewModifier {
    func body(content: Content) -> some View {
        content
            .buttonStyle(.bordered)
            .frame(minHeight: 44)
    }
}
