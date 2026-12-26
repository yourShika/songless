import OpenMusicCore
import SonglessHubKit
import SwiftUI

/// Settings › Devices & Hub › Songless Server: signing in to a hub that runs all the time with the name and password of its
/// account, and what it does once signed in.
struct HubServerPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        Group {
            if let hub = model.hub, let client = hub.client, let account = hub.account {
                Form { HubServerStatus(hub: hub, client: client, account: account) }
            } else {
                HubServerSignIn()
            }
        }
        .navigationTitle("Songless Server")
        .navigationBarTitleDisplayMode(.inline)
    }
}

private struct HubServerStatus: View {
    let hub: HubSession
    let client: HubClient
    let account: String
    @State private var asksToSignOut = false

    var body: some View {
        Section {
            LabeledContent("Status") { HubConnectionLabel(client: client) }
            LabeledContent("Address") {
                Text(verbatim: (client.credentials.internetURL ?? client.credentials.hubURL).host() ?? "")
            }
            LabeledContent("Username") { Text(verbatim: account) }
            LabeledContent("Last Synced") {
                if let at = hub.syncedAt {
                    Text(verbatim: at.formatted(Date.FormatStyle(date: .abbreviated, time: .shortened, locale: AppLanguage.locale)))
                } else {
                    Text("Not yet")
                }
            }
        }
        Section {
            Label { Text("This iPhone") } icon: { Image(systemName: HubDeviceRow.symbol(HubDeviceKind.iPhone)) }
            ForEach(hub.otherDevices) { device in
                Label { Text(verbatim: device.name) } icon: { Image(systemName: HubDeviceRow.symbol(device.kind)) }
            }
        } header: {
            Text("Devices").foregroundStyle(.secondaryText)
        }
        Section {
            Button("Sign Out", role: .destructive) { asksToSignOut = true }
                .confirmationDialog("Sign out of \(String(localized: "Songless Server", bundle: .app))?", isPresented: $asksToSignOut,
                                    titleVisibility: .visible) {
                    Button("Sign Out", role: .destructive) { Task { await hub.forget(removeFromHub: true) } }
                    Button("Cancel", role: .cancel) {}
                } message: {
                    Text("Everything on this device stays here. It syncs again once you sign in.")
                }
        }
    }
}

/// The password is only in its field: it goes to the hub and nowhere else, and is gone from here once it was sent.
private struct HubServerSignIn: View {
    @Environment(AppModel.self) private var model
    @State private var address = ""
    @State private var name = ""
    @State private var password = ""
    /// Found, with a certificate of its own: waits until the listener compared the fingerprint.
    @State private var place: HubSignIn.Place?
    @State private var failure: String?
    @State private var running: Task<Void, Never>?
    @FocusState private var field: Field?

    private enum Field { case address, name, password }

    private var isBusy: Bool { running != nil || model.hub?.isSigningIn == true }

    private var isComplete: Bool {
        !address.trimmingCharacters(in: .whitespaces).isEmpty && !name.trimmingCharacters(in: .whitespaces).isEmpty && !password.isEmpty
    }

    var body: some View {
        Form { fields }
            // Looking for the hub ends with the page; a password on its way doesn't (`HubSession.signIn`).
            .onDisappear {
                if isBusy { running?.cancel() } else { model.hub?.signInFailure = nil }
            }
    }

    @ViewBuilder private var fields: some View {
        Section {
            VStack(alignment: .leading, spacing: 10) {
                HubTile(size: 48)
                Text("Songless Server").font(.title3.weight(.semibold))
                Text("Keeps your playlists the same on all devices, even with your PC off.")
                    .font(.subheadline)
                    .foregroundStyle(.secondaryText)
            }
            .padding(.vertical, 6)
        } footer: {
            if model.hub?.wasSignedOut == true {
                Text("Your server signed this device out. Sign in again to keep syncing.").foregroundStyle(.secondaryText)
            }
        }
        Section {
            TextField("Address", text: $address, prompt: Text(verbatim: "songless.example.org"))
                .keyboardType(.URL)
                .submitLabel(.next)
                .focused($field, equals: .address)
                .onSubmit { field = .name }
                // Another place: what was compared doesn't count for it.
                .onChange(of: address) {
                    (place, failure) = (nil, nil)
                    model.hub?.signInFailure = nil
                }
        } header: {
            Text("Address").foregroundStyle(.secondaryText)
        }
        .textInputAutocapitalization(.never)
        .autocorrectionDisabled()
        .disabled(isBusy)
        Section {
            TextField("Username", text: $name)
                .textContentType(.username)
                .submitLabel(.next)
                .focused($field, equals: .name)
                .onSubmit { field = .password }
            SecureField("Password", text: $password)
                .textContentType(.password)
                .submitLabel(.go)
                .focused($field, equals: .password)
                // With a fingerprint on the screen only the button says that it matches.
                .onSubmit { if place?.pin == nil { submit() } }
        } footer: {
            Text("Playlists, folders, listening, transitions and song settings are synced. Song files and your other sign-ins stay on this device.")
                .foregroundStyle(.secondaryText)
        }
        .textInputAutocapitalization(.never)
        .autocorrectionDisabled()
        .disabled(isBusy)
        if let pin = place?.pin { HubFingerprintSection(pin: pin) }
        HubReplaceWarning()
        Section {
            Button { submit() } label: {
                HStack {
                    Text(place == nil ? "Sign In" : "Fingerprint Matches, Sign In")
                    if isBusy { Spacer(); ProgressView() }
                }
            }
            .disabled(!isComplete || isBusy)
        } footer: {
            if let failure = failure ?? model.hub?.signInFailure {
                Label(failure, systemImage: "exclamationmark.triangle.fill").foregroundStyle(.orange)
            }
        }
    }

    private func submit() {
        guard isComplete, !isBusy, let hub = model.hub else { return }
        field = nil
        failure = nil
        hub.signInFailure = nil
        running = Task {
            defer { running = nil }
            do {
                let found: HubSignIn.Place
                if let place {
                    found = place
                } else {
                    found = try await HubSignIn.find(address)
                    try Task.checkCancellation()
                    if found.pin != nil {
                        place = found
                        return
                    }
                }
                defer { password = "" }
                try await hub.signIn(at: found, name: name, password: password)
            } catch is CancellationError {
            } catch {
                failure = HubSession.message(for: error)
                // Something else may answer there by now: the next try looks anew.
                switch (error as? HubError)?.code {
                case HubErrorCode.invalidCredentials, HubErrorCode.rateLimited: break
                default: place = nil
                }
            }
        }
    }
}
