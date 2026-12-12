import OpenMusicCore
import SwiftUI

/// The first-run flow, full screen: Welcome, then a navigation stack of Your Music and Your other devices (the
/// Songless Hub). Each step is a scrolling page with its title in the content and its buttons in a bar at the bottom;
/// at accessibility text sizes the buttons scroll with the page instead, so nothing is cut off.
struct FirstRunView: View {
    let flow: FirstRunFlow
    @Environment(AppModel.self) private var model

    var body: some View {
        @Bindable var flow = flow
        NavigationStack(path: $flow.path) {
            WelcomeStep(flow: flow)
                .navigationDestination(for: FirstRunStep.self) { step in
                    switch step {
                    case .music: MusicStep(flow: flow)
                    case .devices: DevicesStep(flow: flow)
                    }
                }
        }
        .sheet(item: $flow.signingIn) { id in
            if let provider = model.provider(id) {
                provider.makeSignInView { flow.signInFinished() }
                    .sheetToasts()
                    .presentationDetents(id == .spotify ? [.medium] : [.large])
            }
        }
    }
}

// MARK: - Page

private struct FirstRunPage<Content: View, Actions: View>: View {
    let symbol: String
    let title: LocalizedStringKey
    let subtitle: LocalizedStringKey?
    /// The step's way past it (Not Now): in the bottom bar, or the navigation bar at accessibility sizes.
    var escape: (title: LocalizedStringKey, action: () -> Void)? = nil
    /// Explanation that, at accessibility sizes, comes after the actions instead of before them.
    var explanation: LocalizedStringKey? = nil
    @ViewBuilder var content: Content
    @ViewBuilder var actions: Actions
    @Environment(\.dynamicTypeSize) private var typeSize
    @State private var short = false

    var body: some View {
        let large = typeSize.isAccessibilitySize
        // At accessibility sizes and on short screens (iPhone SE) the decorative symbol gives its room to the task;
        // at accessibility sizes the title leads, the controls come next and the longer explanation after them.
        let showsSymbol = !large && !short
        let alignment: HorizontalAlignment = large ? .leading : .center
        let textAlignment: TextAlignment = large ? .leading : .center
        ScrollView {
            VStack(alignment: alignment, spacing: 0) {
                if showsSymbol {
                    ColorTile(symbol: symbol, color: .songless.mix(with: .songlessDeep, by: 0.25), size: 76)
                        .shadow(color: Color.songless.opacity(0.35), radius: 18)
                        .padding(.bottom, 22)
                        .accessibilityHidden(true)
                }
                Text(title)
                    .font(large ? .title2.bold() : .largeTitle.bold())
                    .multilineTextAlignment(textAlignment)
                    .fixedSize(horizontal: false, vertical: true)
                    .accessibilityAddTraits(.isHeader)
                if let subtitle, !large {
                    subtitleText(subtitle, alignment: textAlignment).padding(.top, 10)
                }
                content
                    .padding(.top, large || short ? 20 : 28)
                if let explanation, !large {
                    explanationText(explanation).padding(.top, 16)
                }
                if large {
                    // One scrolling stack at accessibility sizes: the step's actions, then its way past.
                    ActionBar { actions }
                        .padding(.top, 24)
                    if let explanation { explanationText(explanation).padding(.top, 20) }
                    if let subtitle {
                        subtitleText(subtitle, alignment: textAlignment).padding(.top, 24)
                    }
                }
            }
            .padding(.horizontal, 24)
            .padding(.top, 4)
            .padding(.bottom, 20)
            .frame(maxWidth: 560, alignment: large ? .leading : .center)
            .frame(maxWidth: .infinity)
        }
        .scrollBounceBehavior(.basedOnSize)
        .scrollDismissesKeyboard(.interactively)
        .background { BrandBackdrop() }
        .safeAreaBar(edge: .bottom) {
            if !large {
                ActionBar {
                    actions
                    if let escape { SecondaryButton(title: escape.title, action: escape.action) }
                }
                .padding(.horizontal, 24)
                .padding(.bottom, 8)
            }
        }
        .onGeometryChange(for: Bool.self) { $0.size.height < 600 } action: { short = $0 }
        .navigationBarTitleDisplayMode(.inline)
        // At accessibility sizes the way past sits in the navigation bar: always in view, never over a button.
        .toolbar {
            if large, let escape {
                ToolbarItem(placement: .topBarTrailing) {
                    Button(escape.title, action: escape.action)
                }
            }
        }
    }

    private func explanationText(_ text: LocalizedStringKey) -> some View {
        Text(text)
            .font(.body)
            .foregroundStyle(.secondary)
            .multilineTextAlignment(typeSize.isAccessibilitySize ? .leading : .center)
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: typeSize.isAccessibilitySize ? .leading : .center)
    }

    private func subtitleText(_ text: LocalizedStringKey, alignment: TextAlignment) -> some View {
        Text(text)
            .font(.body)
            .foregroundStyle(.secondary)
            .multilineTextAlignment(alignment)
            .fixedSize(horizontal: false, vertical: true)
    }
}

private struct ActionBar<Content: View>: View {
    @ViewBuilder var content: Content
    var body: some View {
        VStack(spacing: 12) { content }
            .frame(maxWidth: 520)
    }
}

/// The step's one prominent action, full width.
private struct PrimaryButton: View {
    let title: LocalizedStringKey
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(title)
                .font(.headline)
                .onAccentLabel()
                .frame(maxWidth: .infinity, minHeight: 30)
        }
        .buttonStyle(.glassProminent)
        .tint(Color.songless)
        .controlSize(.large)
        .modifier(LargeTextShape())
        .accessibilityLabel(title)
    }
}

/// Capsules at ordinary sizes; at accessibility sizes, where labels wrap, rounded rectangles that hold two lines well.
private struct LargeTextShape: ViewModifier {
    @Environment(\.dynamicTypeSize) private var typeSize
    func body(content: Content) -> some View {
        content.buttonBorderShape(typeSize.isAccessibilitySize ? .roundedRectangle(radius: 22) : .capsule)
    }
}

/// Not Now: a plain text button under the primary one.
private struct SecondaryButton: View {
    let title: LocalizedStringKey
    let action: () -> Void

    var body: some View {
        Button(title, action: action)
            .font(.body.weight(.medium))
            .frame(maxWidth: .infinity, minHeight: 44)
            .contentShape(.rect)
    }
}

private struct Card<Content: View>: View {
    @ViewBuilder var content: Content
    var body: some View {
        VStack(spacing: 0) { content }
            .background(.regularMaterial, in: .rect(cornerRadius: 24, style: .continuous))
            .overlay { RoundedRectangle(cornerRadius: 24, style: .continuous).strokeBorder(.white.opacity(0.08), lineWidth: 0.5) }
    }
}

/// "Signed in as …" with a green check.
private struct DoneLabel: View {
    let text: LocalizedStringKey
    var body: some View {
        Label {
            Text(text).foregroundStyle(.primary)
        } icon: {
            Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
        }
    }
}

// MARK: - 1. Welcome

private struct WelcomeStep: View {
    let flow: FirstRunFlow
    @Environment(\.dynamicTypeSize) private var typeSize
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var shown = false

    var body: some View {
        ScrollView {
            VStack(spacing: 0) {
                Spacer(minLength: typeSize.isAccessibilitySize ? 24 : 80)
                // The ribbon from the icon on the icon's deep tile, glowing sea green.
                SonglessSymbol()
                    .padding(18)
                    .frame(width: 132, height: 132)
                    .background(LinearGradient(colors: [Color.songlessGlow.mix(with: .songlessDeep, by: 0.45), .songlessDeep],
                                               startPoint: .top, endPoint: .bottom),
                                in: .rect(cornerRadius: 30, style: .continuous))
                    .overlay { RoundedRectangle(cornerRadius: 30, style: .continuous).strokeBorder(Color.songless.opacity(0.35), lineWidth: 1) }
                    .shadow(color: Color.songless.opacity(0.45), radius: 30, y: 8)
                    .scaleEffect(shown || reduceMotion ? 1 : 0.85)
                    .opacity(shown ? 1 : 0)
                    .accessibilityHidden(true)
                Text(ProductInfo.name)
                    .font(.system(.largeTitle, weight: .bold))
                    .padding(.top, 28)
                    .accessibilityAddTraits(.isHeader)
                    .opacity(shown ? 1 : 0)
                Text("YouTube Music, Spotify and SoundCloud in one fast player, with your own playlists across all of them.")
                    .font(.title3)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.top, 10)
                    .opacity(shown ? 1 : 0)
                    .offset(y: shown || reduceMotion ? 0 : 10)
                if typeSize.isAccessibilitySize {
                    PrimaryButton(title: "Get Started") { flow.getStarted() }.padding(.top, 32)
                }
            }
            .padding(.horizontal, 32)
            .frame(maxWidth: 560)
            .frame(maxWidth: .infinity)
        }
        .scrollBounceBehavior(.basedOnSize)
        .background { BrandBackdrop() }
        .onAppear { withAnimation(reduceMotion ? .easeOut(duration: 0.3) : .spring(duration: 0.8, bounce: 0.25)) { shown = true } }
        .safeAreaBar(edge: .bottom) {
            if !typeSize.isAccessibilitySize {
                PrimaryButton(title: "Get Started") { flow.getStarted() }
                    .frame(maxWidth: 520)
                    .padding(.horizontal, 24)
                    .padding(.bottom, 8)
            }
        }
        .toolbar(.hidden, for: .navigationBar)
    }
}

// MARK: - 2. Your Music

private struct MusicStep: View {
    let flow: FirstRunFlow

    var body: some View {
        FirstRunPage(symbol: "music.note.list", title: "Your Music",
                     subtitle: "Play from YouTube Music, Spotify or both. SoundCloud works without an account. You can change this later in Settings.") {
            VStack(spacing: 14) {
                YouTubeCard(flow: flow)
                SpotifyCard(flow: flow)
                if flow.has(.soundcloud) { SoundCloudCard(flow: flow) }
            }
        } actions: {
            if !flow.canContinueFromMusic {
                Text("Choose how to use YouTube Music, or connect Spotify or SoundCloud, to continue.")
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
            }
            PrimaryButton(title: "Continue") { flow.continueFromMusic() }
                .disabled(!flow.canContinueFromMusic)
        }
    }
}

private struct ServiceHeader<Detail: View>: View {
    let id: ProviderID
    @ViewBuilder var detail: Detail
    @Environment(\.dynamicTypeSize) private var typeSize

    var body: some View {
        // At accessibility sizes the logo sits above the name, so the words get the card's full width.
        let layout = typeSize.isAccessibilitySize ? AnyLayout(VStackLayout(alignment: .leading, spacing: 10)) : AnyLayout(HStackLayout(alignment: .top, spacing: 14))
        layout {
            ServiceMark(id: id, size: 40)
            VStack(alignment: .leading, spacing: 3) {
                Text(id.displayName).font(.headline)
                detail
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .accessibilityElement(children: .combine)
    }
}

private struct YouTubeCard: View {
    let flow: FirstRunFlow

    var body: some View {
        let status = flow.status(.youtubeMusic)
        Card {
            VStack(alignment: .leading, spacing: 14) {
                ServiceHeader(id: .youtubeMusic) {
                    switch status {
                    case .signedIn(let info): DoneLabel(text: "Signed in as \(info.name)")
                    case .signingIn: Text("Signing in…")
                    case .failed(let message): WarningText(message)
                    case .signedOut:
                        if flow.youTubeWithoutAccount { DoneLabel(text: "Using without an account") }
                        else { Text("Browse and play for free, or sign in for your library and mixes.") }
                    }
                }
                if !status.isSignedIn {
                    PairLayout {
                        Button { flow.signIn(.youtubeMusic) } label: {
                            Text("Sign In with Google").font(.subheadline.weight(.semibold))
                                .lineLimit(2).minimumScaleFactor(0.85).frame(maxWidth: .infinity)
                        }
                        .buttonStyle(.glass)
                        .controlSize(.large)
                        if !flow.youTubeWithoutAccount {
                            Button { flow.useYouTubeWithoutAccount() } label: {
                                Text("Use without an account").font(.subheadline.weight(.semibold))
                                    .lineLimit(2).minimumScaleFactor(0.85).frame(maxWidth: .infinity)
                            }
                            .buttonStyle(.glass)
                            .controlSize(.large)
                        }
                    }
                }
            }
            .padding(18)
        }
    }
}

private struct SpotifyCard: View {
    let flow: FirstRunFlow

    var body: some View {
        let status = flow.status(.spotify)
        Card {
            VStack(alignment: .leading, spacing: 14) {
                ServiceHeader(id: .spotify) {
                    switch status {
                    case .signedIn(let info): DoneLabel(text: "Connected as \(info.name)")
                    case .signingIn: Text("Connecting…")
                    case .failed(let message): WarningText(message)
                    case .signedOut: Text("Optional. Playback needs Spotify Premium.").font(.footnote)
                    }
                }
                if !status.isSignedIn {
                    Button { flow.signIn(.spotify) } label: {
                        Text("Connect").font(.subheadline.weight(.semibold)).frame(maxWidth: .infinity)
                    }
                    .buttonStyle(.glass)
                    .controlSize(.large)
                    .accessibilityLabel("Connect Spotify")
                }
            }
            .padding(18)
        }
    }
}

/// Two controls side by side, stacked once the text is too large for both.
private struct PairLayout<Content: View>: View {
    @ViewBuilder var content: Content
    @Environment(\.dynamicTypeSize) private var typeSize
    var body: some View {
        let layout = typeSize > .xxLarge ? AnyLayout(VStackLayout(spacing: 10)) : AnyLayout(HStackLayout(spacing: 10))
        layout { content }
    }
}

private struct SoundCloudCard: View {
    let flow: FirstRunFlow

    var body: some View {
        let status = flow.status(.soundcloud)
        Card {
            VStack(alignment: .leading, spacing: 14) {
                ServiceHeader(id: .soundcloud) {
                    switch status {
                    case .signedIn(let info): DoneLabel(text: "Signed in as \(info.name)")
                    case .signingIn: Text("Signing in…")
                    case .failed(let message): WarningText(message)
                    case .signedOut: Text("Search and play without an account. Sign in for your likes, playlists and the artists you follow.")
                    }
                }
                if !status.isSignedIn {
                    Button { flow.signIn(.soundcloud) } label: {
                        Text("Sign In").font(.subheadline.weight(.semibold)).frame(maxWidth: .infinity)
                    }
                    .buttonStyle(.glass)
                    .controlSize(.large)
                    .accessibilityLabel("Sign in to SoundCloud")
                }
            }
            .padding(18)
        }
    }
}

// MARK: - 3. Your other devices

/// The Songless Hub, optional: Set Up the Hub opens Settings › Devices & Hub (pairing needs the hub's code, which the
/// listener reads off their computer), or Not Now.
private struct DevicesStep: View {
    let flow: FirstRunFlow
    @Environment(AppModel.self) private var model
    /// The pairing link that arrived, once its sheet shows.
    @State private var pairing: HubSession.PendingLink?

    var body: some View {
        let paired = flow.isHubPaired
        FirstRunPage(symbol: "laptopcomputer.and.iphone", title: "Your Other Devices",
                     subtitle: "With a Songless Hub, this iPhone and your computer see what the other plays, control it, and move playback between them.",
                     escape: paired ? nil : ("Not Now", { flow.finish() }),
                     explanation: "Optional. Songless works fully without it; you can set it up any time in Settings › Devices & Hub.") {
            Card {
                HStack(alignment: .top, spacing: 14) {
                    ColorTile(symbol: "hifispeaker.2.fill", color: .songless, size: 40)
                    VStack(alignment: .leading, spacing: 3) {
                        Text("Songless Hub").font(.headline)
                        Group {
                            if paired {
                                DoneLabel(text: "Paired")
                            } else {
                                Text("A small relay you run yourself, on a computer at home. Nothing goes through a cloud.")
                            }
                        }
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .accessibilityElement(children: .combine)
                .padding(18)
            }
        } actions: {
            if paired {
                PrimaryButton(title: "Done") { flow.finish() }
            } else {
                PrimaryButton(title: "Set Up the Hub") {
                    if let link = model.hub?.pendingLink { pairing = link } else { flow.setUpHub() }
                }
            }
        }
        // A pairing link opened during the first run: its sheet comes when the page has settled (the cover may still be
        // coming up, or a sign-in sheet leaving), and pairs only by tapping Pair.
        .task(id: model.hub?.pendingLink?.id) {
            guard let link = model.hub?.pendingLink else { return }
            try? await Task.sleep(for: .milliseconds(800))
            if !Task.isCancelled { pairing = link }
        }
        .sheet(item: $pairing, onDismiss: { model.hub?.pendingLink = nil }) { pending in
            HubPairingSheet(link: pending.link).sheetToasts().environment(model).environment(\.locale, model.locale)
        }
    }
}
