import CoreImage.CIFilterBuiltins
import OpenMusicCore
import SonglessHubKit
import SwiftUI
import VisionKit

// MARK: - Settings › Devices & Hub

/// Pairing with the listener's own Songless Hub, this iPhone's name on it, the other devices, and pairing more.
struct HubSettingsPage: View {
    @Environment(AppModel.self) private var model
    @State private var isPairing = false
    @State private var isInviting = false
    @State private var confirmDisconnect = false
    @State private var removing: HubDeviceView?
    @State private var myName = ""
    @AppStorage(SongsFromDevices.key) private var songsFromDevices = true
    @AppStorage(SessionFollows.key) private var sessionFollows = true
    @AppStorage(RemoteLockScreen.key) private var onLockScreen = true

    var body: some View {
        Form {
            // One link for both: signing in on its page would take another one away, and the page with it.
            Section {
                NavigationLink { HubServerPage() } label: {
                    if let hub = model.hub, let client = hub.client, hub.isSignedIn {
                        head(client)
                    } else {
                        SettingsTile(title: "Songless Server", symbol: "server.rack", color: .teal)
                    }
                }
            } footer: {
                if model.hub?.wasSignedOut == true {
                    Text("Your server signed this device out. Sign in again to keep syncing.").foregroundStyle(.secondaryText)
                }
            }
            if let hub = model.hub, let client = hub.client {
                if !hub.isSignedIn { pairedHub(client) }
                Section {
                    TextField("Name", text: $myName)
                        .submitLabel(.done)
                        .onSubmit { Task { await hub.rename(client.deviceId, to: myName) } }
                        .disabled(!hub.isConnected)
                    Toggle("Share Playlists, Plays and More", isOn: Binding(get: { hub.sharesLibrary }, set: { hub.setSharesLibrary($0) }))
                } header: {
                    Text("This iPhone").foregroundStyle(.secondaryText)
                } footer: {
                    // Only syncing, it isn't seen by the others.
                    if hub.sharesLibrary {
                        Text(client.isLibraryOnly ? "Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay the same on every device paired with this hub." : "Other devices see this iPhone while Songless is open or playing. Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay the same on every device paired with this hub.")
                            .foregroundStyle(.secondaryText)
                        if !hub.tooLargeToShare.isEmpty {
                            Text("Too large for the hub, only on this iPhone: \(hub.tooLargeToShare.formatted(.list(type: .and).locale(AppLanguage.locale)))")
                                .foregroundStyle(.secondaryText)
                        }
                    } else {
                        Text(client.isLibraryOnly ? "Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay on this iPhone." : "Other devices see this iPhone while Songless is open or playing. Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music stay on this iPhone.")
                            .foregroundStyle(.secondaryText)
                    }
                }
                Section {
                    Toggle("Continue on Every Device", isOn: $sessionFollows)
                        .onChange(of: sessionFollows) { hub.followSession() }
                } footer: {
                    Text("What you heard last on another device is ready here when nothing plays: the same song, place and queue. Play goes on from there.")
                        .foregroundStyle(.secondaryText)
                }
                Section {
                    Toggle("Other Devices on the Lock Screen", isOn: $onLockScreen)
                        .onChange(of: onLockScreen) { hub.lockScreen.refresh() }
                } footer: {
                    Text("While another device plays, its song is on this iPhone's lock screen and in Control Center, with play, skip and seek for that device. Open Songless once while it plays. It uses some battery, and never begins while another app plays here.")
                        .foregroundStyle(.secondaryText)
                }
                Section {
                    Toggle("Get What’s Saved From Your Devices", isOn: $songsFromDevices)
                } footer: {
                    Text("At home, what is already saved on another device comes from there instead of from the internet: downloads and played songs, lyrics, Canvas clips, playlists and albums. Your other devices get what this iPhone has while Songless is open. Nothing from a Private Session.")
                        .foregroundStyle(.secondaryText)
                }
                Section {
                    ForEach(hub.otherDevices) { device in
                        HubDeviceRow(device: device, state: hub.state(of: device.id), plays: hub.plays(device.id))
                            .swipeActions {
                                if !client.isFromInternet { Button("Remove", role: .destructive) { removing = device } }
                            }
                            .contextMenu {
                                if !client.isFromInternet { Button("Remove from Hub", systemImage: "trash", role: .destructive) { removing = device } }
                            }
                    }
                    // Only at home: with a lost phone nobody may let others in or throw the listener's devices out.
                    if !client.isFromInternet {
                        Button("Pair a New Device", systemImage: "plus.circle.fill") { isInviting = true }
                            .disabled(!hub.isConnected)
                    }
                } header: {
                    Text("Devices").foregroundStyle(.secondaryText)
                } footer: {
                    if client.isLibraryOnly {
                        Text("Away from home, your server only syncs. At home you can play on your other devices again.")
                            .foregroundStyle(.secondaryText)
                    } else if hub.otherDevices.isEmpty {
                        Text("No other devices yet. Pair one with a code from this iPhone or from the hub.")
                            .foregroundStyle(.secondaryText)
                    }
                }
                TogetherSection()
                if !hub.isSignedIn {
                    Section {
                        Button("Disconnect from Hub", role: .destructive) { confirmDisconnect = true }
                    }
                }
            } else {
                Section {
                    VStack(alignment: .leading, spacing: 10) {
                        HubTile(size: 48)
                        Text("Songless Hub").font(.title3.weight(.semibold))
                        Text("Run Songless Hub on a computer at home to see your devices and what they play, control them from here and move playback between them.")
                            .font(.subheadline)
                            .foregroundStyle(.secondaryText)
                    }
                    .padding(.vertical, 6)
                    Button("Pair with a Hub", systemImage: "link") { isPairing = true }
                } footer: {
                    if let reason = model.hub?.endedReason {
                        Text(reason).foregroundStyle(.secondaryText)
                    } else {
                        Text("Nothing leaves this iPhone for a hub until you pair one.")
                            .foregroundStyle(.secondaryText)
                    }
                }
            }
        }
        .onAppear { myName = model.hub?.client?.me?.name ?? myName }
        .onChange(of: model.hub?.client?.me?.name) { _, name in if let name { myName = name } }
        .navigationTitle("Devices & Hub")
        .navigationBarTitleDisplayMode(.inline)
        .sheet(isPresented: $isPairing) {
            HubPairingSheet(link: nil).sheetToasts().environment(model).environment(\.locale, model.locale)
        }
        .sheet(item: Binding(get: { model.hub?.pendingLink }, set: { model.hub?.pendingLink = $0 })) { pending in
            HubPairingSheet(link: pending.link).sheetToasts().environment(model).environment(\.locale, model.locale)
        }
        .sheet(isPresented: $isInviting) {
            HubInviteSheet().sheetToasts().environment(model).environment(\.locale, model.locale)
        }
        .confirmationDialog("Disconnect from Hub", isPresented: $confirmDisconnect, titleVisibility: .visible) {
            Button("Remove This iPhone from the Hub", role: .destructive) {
                Task { await model.hub?.forget(removeFromHub: true) }
            }
            Button("Only Forget the Hub Here") {
                Task { await model.hub?.forget(removeFromHub: false) }
            }
        } message: {
            Text("Your other devices stay paired. To use the hub here again, pair with a new code.")
        }
        .confirmationDialog(Text(verbatim: removing?.name ?? ""), isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }),
                            titleVisibility: .visible, presenting: removing) { device in
            Button("Remove from Hub", role: .destructive) {
                Task { await model.hub?.remove(device.id) }
            }
        } message: { _ in
            Text("It can't use the hub any more until it pairs again with a new code.")
        }
    }

    /// The hub this iPhone is paired with. Signed in, the server's own page says this (`HubServerPage`).
    private func pairedHub(_ client: HubClient) -> some View {
        Section {
            head(client)
            LabeledContent("Address", value: client.address.absoluteString)
            if let pin = client.credentials.fingerprint {
                LabeledContent("Fingerprint") {
                    Text(verbatim: HubFingerprint.short(pin)).monospaced()
                }
            }
            // I10: the hub from anywhere, through the owner's own Tailscale network.
            LabeledContent("Away from Home") {
                if let away = client.credentials.awayURL?.host {
                    Text(verbatim: "Tailscale · \(away)")
                } else if let internet = client.credentials.internetURL?.host {
                    Text(verbatim: internet)
                } else {
                    Text("Not set up")
                }
            }
        } footer: {
            if client.credentials.awayURL == nil, client.credentials.internetURL == nil {
                Text("Away from home Songless reaches the hub through Tailscale: install it on this device and on the hub's computer and sign in to the same account.")
                    .foregroundStyle(.secondaryText)
            }
        }
    }

    private func head(_ client: HubClient) -> some View {
        HStack(spacing: 14) {
            HubTile(size: 48)
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: model.hub?.pairedHubName ?? "").font(.headline)
                HubConnectionLabel(client: client)
                    .font(.subheadline)
            }
        }
        .padding(.vertical, 4)
    }
}

/// The Devices & Hub symbol in its colored tile, as Settings shows its rows.
struct HubTile: View {
    var size: CGFloat = 29

    var body: some View {
        Image(systemName: "hifispeaker.2.fill")
            .font(.system(size: size * 0.48, weight: .semibold))
            .foregroundStyle(.white)
            .frame(width: size, height: size)
            .background(Color.teal.gradient, in: .rect(cornerRadius: size * 0.24))
            .accessibilityHidden(true)
    }
}

struct HubConnectionLabel: View {
    let client: HubClient

    var body: some View {
        HStack(spacing: 6) {
            Circle().fill(color).frame(width: 7, height: 7)
            text.foregroundStyle(.secondaryText)
        }
    }

    private var color: Color {
        switch client.connectionState {
        case .connected: .green
        case .connecting: .orange
        case .disconnected, .stopped: .gray
        }
    }

    private var text: Text {
        switch client.connectionState {
        case .connected: client.isLibraryOnly ? Text("Syncing only") : Text("Connected")
        case .connecting: Text("Connecting…")
        case .disconnected: Text("Not connected")
        case .stopped:
            client.stopCode == HubCloseCode.replaced ? Text("Connected somewhere else") : Text("Not connected")
        }
    }
}

/// A device on the hub: its kind, name, whether it's online and what it plays.
struct HubDeviceRow: View {
    let device: HubDeviceView
    let state: HubPlaybackState?
    /// It plays, also while it loads a song to play (`HubSession.plays`), as on Windows and Android.
    let plays: Bool
    var isBusy = false
    var isActive = false

    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: Self.symbol(device.kind))
                .font(.system(size: 20))
                .frame(width: 34, height: 34)
                .foregroundStyle(isActive ? Color.songless : .primary)
                .opacity(device.online ? 1 : 0.45)
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: device.name)
                    .foregroundStyle(isActive ? Color.songless : .primary)
                    .lineLimit(1)
                detail
                    .font(.footnote)
                    .foregroundStyle(.secondaryText)
                    .lineLimit(1)
            }
            Spacer(minLength: 0)
            if isBusy {
                ProgressView()
            } else if device.online, plays {
                Image(systemName: "waveform")
                    .symbolEffect(.variableColor.iterative, options: .repeating)
                    .foregroundStyle(Color.songless)
                    .accessibilityLabel("Playing")
            }
        }
        .contentShape(.rect)
    }

    private var detail: Text {
        guard device.online else { return device.syncing == true ? Text("Away from Home") : Text("Offline") }
        guard let track = state?.track else { return Text("Online") }
        let line = track.artistLine.isEmpty ? track.displayTitle : "\(track.displayTitle) · \(track.artistLine)"
        return plays ? Text(verbatim: line) : Text("Paused: \(line)")
    }

    static func symbol(_ kind: String) -> String {
        switch kind {
        case HubDeviceKind.iPhone: "iphone"
        case HubDeviceKind.iPad: "ipad"
        case HubDeviceKind.mac: "laptopcomputer"
        case HubDeviceKind.pc: "desktopcomputer"
        case HubDeviceKind.android: "candybarphone"
        default: "hifispeaker"
        }
    }
}

// MARK: - Pairing

/// Pairing this iPhone: a hub found on the network, a typed address or a scanned QR code, then the 8-digit code. A hub
/// with its own certificate shows its fingerprint to compare, unless the pin came with a link or QR code.
///
/// A pairing link or QR code never pairs by itself: it opens a confirmation with the hub's address (and fingerprint),
/// what the pairing replaces, and whether to share the library, and pairs only when the listener taps Pair. Sharing
/// the Songless playlists and plays with the new hub is off until the listener turns it on.
struct HubPairingSheet: View {
    /// A `songless://pair` link that opened the sheet: shown for confirmation, not paired at once.
    let link: HubPairingLink?
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var browser = HubBrowser()
    @State private var address = ""
    @State private var code = ""
    @State private var deviceName = HubPairingSheet.defaultName
    @State private var probe: HubPairing.Probe?
    @State private var busy = false
    @State private var failure: String?
    @State private var isScanning = false
    /// A link (opened, scanned or pasted) waiting for the listener to tap Pair.
    @State private var confirming: HubPairingLink?
    @State private var linkShown = false
    /// Share the Songless playlists and plays with the new hub: the listener's choice, off by default.
    @State private var shareLibrary = false

    var body: some View {
        NavigationStack {
            Form {
                if let confirming {
                    confirmStep(confirming)
                } else if busy, probe == nil {
                    Section {
                        HStack(spacing: 12) {
                            ProgressView()
                            Text("Connecting…").foregroundStyle(.secondaryText)
                        }
                    }
                } else if let probe {
                    codeStep(probe)
                } else {
                    chooseStep
                }
                if let failure {
                    Section {
                        Label(failure, systemImage: "exclamationmark.triangle.fill")
                            .foregroundStyle(.orange)
                    }
                }
            }
            .navigationTitle("Pair with a Hub")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel", systemImage: "xmark") { dismiss() }
                }
                if probe != nil || confirming != nil {
                    ToolbarItem(placement: .navigation) {
                        Button("Back", systemImage: "chevron.backward") {
                            probe = nil
                            confirming = nil
                            failure = nil
                            browser.start()
                        }
                        .disabled(busy)
                    }
                }
            }
            .sheet(isPresented: $isScanning) {
                QRScannerSheet { text in
                    isScanning = false
                    guard let scanned = HubPairingLink(text) else {
                        failure = String(localized: "That QR code isn't a Songless pairing code.", bundle: .app)
                        return
                    }
                    failure = nil
                    confirming = scanned
                }
                .environment(\.locale, model.locale)
            }
        }
        .interactiveDismissDisabled(busy)
        .task {
            if let link, !linkShown {
                linkShown = true
                confirming = link
            } else if confirming == nil {
                browser.start()
            }
        }
        .onDisappear { browser.stop() }
    }

    @ViewBuilder private var chooseStep: some View {
        Section {
            ForEach(browser.hubs) { hub in
                Button {
                    guard let url = hub.url else { return }
                    Task { await open(url: url, hint: hub.fingerprintHint) }
                } label: {
                    HStack(spacing: 12) {
                        HubTile(size: 30)
                        VStack(alignment: .leading, spacing: 1) {
                            Text(verbatim: hub.name).foregroundStyle(.primary)
                            if let url = hub.url {
                                Text(verbatim: url.host() ?? url.absoluteString).font(.footnote).foregroundStyle(.secondaryText)
                            }
                        }
                        Spacer()
                        if hub.url == nil { ProgressView() }
                    }
                }
                .disabled(hub.url == nil)
            }
            if browser.hubs.isEmpty {
                HStack(spacing: 12) {
                    ProgressView()
                    Text("Looking for hubs on this network…").foregroundStyle(.secondaryText)
                }
            }
        } header: {
            Text("On This Network").foregroundStyle(.secondaryText)
        } footer: {
            if let failure = browser.failure {
                Text(failure).foregroundStyle(.secondaryText)
            }
        }
        Section {
            TextField("192.168.1.20 or hub.example.org", text: $address)
                .keyboardType(.URL)
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
                .submitLabel(.go)
                .onSubmit { connectTyped() }
            Button("Connect") { connectTyped() }
                .disabled(address.trimmingCharacters(in: .whitespaces).isEmpty)
        } header: {
            Text("Address").foregroundStyle(.secondaryText)
        } footer: {
            Text("The hub shows its address when it starts. Outside your local network it needs https.")
                .foregroundStyle(.secondaryText)
        }
        Section {
            Button("Scan QR Code", systemImage: "qrcode.viewfinder") { isScanning = true }
        } footer: {
            Text("A QR code from the hub or from a paired device fills in everything, without typing.")
                .foregroundStyle(.secondaryText)
        }
    }

    /// A pairing link before pairing: where it leads, what it replaces, whether to share the library, then Pair.
    @ViewBuilder private func confirmStep(_ link: HubPairingLink) -> some View {
        Section {
            HStack(spacing: 12) {
                HubTile(size: 36)
                VStack(alignment: .leading, spacing: 1) {
                    Text(verbatim: link.hubName ?? String(localized: "Songless Hub", bundle: .app)).font(.headline)
                    Text(verbatim: link.hubURL.absoluteString).font(.footnote).foregroundStyle(.secondaryText)
                }
            }
        } footer: {
            Text("Pair only with a hub you run yourself. A paired hub sees what this iPhone plays and can control it.")
                .foregroundStyle(.secondaryText)
        }
        if let pin = link.fingerprint { HubFingerprintSection(pin: pin) }
        HubReplaceWarning()
        nameSection
        shareSection
        Section {
            Button {
                Task { await pair(link: link) }
            } label: {
                HStack {
                    Text("Pair")
                    if busy { Spacer(); ProgressView() }
                }
            }
            .disabled(busy)
        }
    }

    private var nameSection: some View {
        Section {
            TextField("Name", text: $deviceName)
        } header: {
            Text("This iPhone's Name").foregroundStyle(.secondaryText)
        }
    }

    private var shareSection: some View {
        Section {
            Toggle("Share Playlists, Plays and More", isOn: $shareLibrary)
        } footer: {
            Text("Your Songless playlists with their folders and pins, your listening for Stats, your transitions and what else you set for your music go to this hub and stay the same on its other devices. You can change this later in Devices & Hub.")
                .foregroundStyle(.secondaryText)
        }
    }

    @ViewBuilder private func codeStep(_ probe: HubPairing.Probe) -> some View {
        Section {
            HStack(spacing: 12) {
                HubTile(size: 36)
                VStack(alignment: .leading, spacing: 1) {
                    Text(verbatim: probe.info.name).font(.headline)
                    Text(verbatim: probe.url.absoluteString).font(.footnote).foregroundStyle(.secondaryText)
                }
            }
        }
        if probe.pinNeedsComparing, let pin = probe.pin { HubFingerprintSection(pin: pin) }
        Section {
            TextField("1234 5678", text: $code)
                .keyboardType(.numberPad)
                .font(.title2.monospacedDigit())
                .onChange(of: code) { _, new in
                    let digits = String(HubPairingCode.normalize(new).prefix(HubPairingCode.length))
                    let formatted = digits.count > 4 ? HubPairingCode.format(digits) : digits
                    if formatted != new { code = formatted }
                }
        } header: {
            Text("Pairing Code").foregroundStyle(.secondaryText)
        } footer: {
            Text("Make a code on the hub, or on a paired device with Pair a New Device. Each code works once.")
                .foregroundStyle(.secondaryText)
        }
        HubReplaceWarning()
        nameSection
        shareSection
        Section {
            Button {
                Task { await pair(probe) }
            } label: {
                HStack {
                    Text(probe.pinNeedsComparing ? "Fingerprint Matches, Pair" : "Pair")
                    if busy { Spacer(); ProgressView() }
                }
            }
            .disabled(!HubPairingCode.isWellFormed(code) || busy)
        }
    }

    private func connectTyped() {
        let text = address.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        if let link = HubPairingLink(text) {
            failure = nil
            confirming = link
            return
        }
        Task {
            busy = true
            failure = nil
            defer { busy = false }
            do { probe = try await HubPairing.probe(text) } catch { failure = HubSession.message(for: error) }
        }
    }

    private func open(url: URL, hint: String?) async {
        busy = true
        failure = nil
        defer { busy = false }
        do {
            let found = try await HubPairing.probe(url: url, knownPin: nil)
            if let hint, let pin = found.pin, !HubFingerprint.matches(hint, pin) {
                failure = String(localized: "The hub's fingerprint isn't the one it announced. Compare it carefully.", bundle: .app)
            }
            probe = found
        } catch {
            failure = HubSession.message(for: error)
        }
    }

    private var device: HubDeviceInfo {
        let name = deviceName.trimmingCharacters(in: .whitespacesAndNewlines)
        return HubDeviceInfo(name: String((name.isEmpty ? Self.defaultName : name).prefix(64)), kind: HubDeviceKind.iPhone,
                             model: ThisDevice.model, appVersion: ThisDevice.appVersion)
    }

    private func pair(_ probe: HubPairing.Probe) async {
        busy = true
        failure = nil
        defer { busy = false }
        do {
            let credentials = try await HubPairing.pair(probe.url, code: code, device: device, pin: probe.pin)
            try finish(credentials)
        } catch {
            failure = HubSession.message(for: error)
        }
    }

    private func pair(link: HubPairingLink) async {
        busy = true
        failure = nil
        defer { busy = false }
        do {
            let credentials = try await HubPairing.pair(link, device: device)
            try finish(credentials)
        } catch {
            failure = HubSession.message(for: error)
        }
    }

    private func finish(_ credentials: HubCredentials) throws {
        try model.hub?.paired(credentials, sharesLibrary: shareLibrary)
        model.show(AppModel.Toast(text: String(localized: "Paired with \(credentials.hubName)", bundle: .app), symbol: "hifispeaker.2.fill"), seconds: 2)
        dismiss()
    }

    /// The device name an earlier build saved, when there is one; iOS only tells apps "iPhone".
    static var defaultName: String {
        let saved = UserDefaults.standard.string(forKey: HubSession.legacyDeviceNameKey)?.trimmingCharacters(in: .whitespaces)
        return saved?.isEmpty == false ? saved! : "iPhone"
    }
}

/// The hub's fingerprint, large, to compare before anything is sent to it.
struct HubFingerprintSection: View {
    let pin: String

    var body: some View {
        Section {
            Text(verbatim: HubFingerprint.short(pin))
                .font(.title3.monospaced().weight(.semibold))
                .frame(maxWidth: .infinity)
                .padding(.vertical, 4)
        } header: {
            Text("Fingerprint").foregroundStyle(.secondaryText)
        } footer: {
            Text("Check that the hub shows the same fingerprint. If it doesn't, don't pair: something else answered at this address.")
                .foregroundStyle(.secondaryText)
        }
    }
}

/// The pairing a new one replaces, if this iPhone has one.
struct HubReplaceWarning: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        if let current = model.hub?.pairedHubName {
            Section {
                Label {
                    Text("This replaces the pairing with \(current).")
                } icon: {
                    Image(systemName: "exclamationmark.triangle.fill")
                }
                .foregroundStyle(.orange)
            }
        }
    }
}

// MARK: - Pair a New Device

/// A one-time code (and its QR code) from the hub, for pairing another device.
struct HubInviteSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var invite: HubPairingCodeData?
    @State private var expires: Date?
    @State private var failure: String?
    @State private var loading = false

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 22) {
                    if let invite, let expires {
                        if let image = QRCode.image(link(for: invite)) {
                            Image(uiImage: image)
                                .interpolation(.none)
                                .resizable()
                                .scaledToFit()
                                .frame(width: 220, height: 220)
                                .padding(14)
                                .background(.white, in: .rect(cornerRadius: 16))
                                .accessibilityLabel("QR code for pairing")
                        }
                        Text(verbatim: HubPairingCode.format(invite.code))
                            .font(.system(size: 40, weight: .bold, design: .monospaced))
                            .textSelection(.enabled)
                        TimelineView(.periodic(from: .now, by: 1)) { context in
                            let left = expires.timeIntervalSince(context.date)
                            if left > 0 {
                                Text("Valid for \(Self.format(left))")
                                    .font(.subheadline.monospacedDigit())
                                    .foregroundStyle(.secondaryText)
                            } else {
                                Text("This code has expired.")
                                    .font(.subheadline)
                                    .foregroundStyle(.orange)
                            }
                        }
                        Text("On the other device, choose Pair with a Hub and scan the QR code or type the code. It works once.")
                            .font(.subheadline)
                            .multilineTextAlignment(.center)
                            .foregroundStyle(.secondaryText)
                            .padding(.horizontal)
                    } else if let failure {
                        ContentUnavailableView {
                            Label("No Code", systemImage: "exclamationmark.triangle")
                        } description: {
                            Text(failure)
                        }
                    } else {
                        ProgressView().padding(.top, 80)
                    }
                    Button("New Code", systemImage: "arrow.clockwise") { Task { await load() } }
                        .buttonStyle(.bordered)
                        .disabled(loading)
                }
                .frame(maxWidth: .infinity)
                .padding(.vertical, 24)
            }
            .navigationTitle("Pair a New Device")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done", systemImage: "checkmark") { dismiss() }
                }
            }
        }
        .task { await load() }
    }

    private func load() async {
        guard let client = model.hub?.client else { return }
        loading = true
        defer { loading = false }
        do {
            let made = try await client.createPairingCode()
            expires = Date().addingTimeInterval(Double(made.expiresAt - client.hubNow()) / 1000)
            invite = made
            failure = nil
        } catch {
            failure = HubSession.message(for: error)
        }
    }

    private func link(for invite: HubPairingCodeData) -> String {
        if let uri = invite.uri, !uri.isEmpty { return uri }
        let credentials = model.hub?.client?.credentials
        let url = invite.hubUrl.flatMap(URL.init(string:)) ?? model.hub?.client?.address ?? URL(string: "http://localhost")!
        return HubPairingLink(hubURL: url, code: invite.code, fingerprint: invite.fingerprint ?? credentials?.fingerprint,
                              hubName: credentials?.hubName).string
    }

    static func format(_ seconds: TimeInterval) -> String {
        let s = max(0, Int(seconds.rounded(.up)))
        return String(format: "%d:%02d", s / 60, s % 60)
    }
}

enum QRCode {
    static func image(_ text: String) -> UIImage? {
        let filter = CIFilter.qrCodeGenerator()
        filter.message = Data(text.utf8)
        filter.correctionLevel = "M"
        guard let output = filter.outputImage?.transformed(by: CGAffineTransform(scaleX: 8, y: 8)),
              let cgImage = CIContext().createCGImage(output, from: output.extent) else { return nil }
        return UIImage(cgImage: cgImage)
    }
}

// MARK: - QR scanner

/// The camera, looking for a pairing QR code.
struct QRScannerSheet: View {
    let found: (String) -> Void
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Group {
                if DataScannerViewController.isSupported, DataScannerViewController.isAvailable {
                    QRScanner(found: found)
                        .ignoresSafeArea()
                        .overlay(alignment: .bottom) {
                            Text("Point the camera at the QR code.")
                                .font(.subheadline.weight(.semibold))
                                .padding(.horizontal, 16)
                                .padding(.vertical, 10)
                                .glassEffect(.regular, in: .capsule)
                                .padding(.bottom, 40)
                        }
                } else {
                    ContentUnavailableView {
                        Label("No Camera", systemImage: "camera.fill")
                    } description: {
                        Text("Songless can't use the camera. Allow it in Settings › Apps › Songless, or type the address and code instead.")
                    }
                }
            }
            .navigationTitle("Scan QR Code")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Cancel", systemImage: "xmark") { dismiss() }
                }
            }
        }
    }
}

private struct QRScanner: UIViewControllerRepresentable {
    let found: (String) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(found: found) }

    func makeUIViewController(context: Context) -> DataScannerViewController {
        let scanner = DataScannerViewController(recognizedDataTypes: [.barcode(symbologies: [.qr])], qualityLevel: .balanced,
                                                recognizesMultipleItems: false, isHighFrameRateTrackingEnabled: false,
                                                isHighlightingEnabled: true)
        scanner.delegate = context.coordinator
        return scanner
    }

    func updateUIViewController(_ scanner: DataScannerViewController, context: Context) {
        if !scanner.isScanning { try? scanner.startScanning() }
    }

    static func dismantleUIViewController(_ scanner: DataScannerViewController, coordinator: Coordinator) {
        scanner.stopScanning()
    }

    final class Coordinator: NSObject, DataScannerViewControllerDelegate {
        let found: (String) -> Void
        private var done = false

        init(found: @escaping (String) -> Void) { self.found = found }

        func dataScanner(_ dataScanner: DataScannerViewController, didAdd addedItems: [RecognizedItem], allItems: [RecognizedItem]) {
            guard !done else { return }
            for item in addedItems {
                if case .barcode(let code) = item, let text = code.payloadStringValue {
                    done = true
                    dataScanner.stopScanning()
                    found(text)
                    return
                }
            }
        }
    }
}
