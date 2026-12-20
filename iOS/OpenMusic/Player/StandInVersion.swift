import OpenMusicCore
import SwiftUI

/// Which recording plays for a song from another service that plays from YouTube Music (a stand-in): a small mark after
/// the artist in Now Playing ("Live", "Original"); a tap lists the other versions to choose from, and the choice is kept
/// for that song (`StandInChoices`). Windows: `NowPlayingView.Version`; Android: `PlayerSheet.Version`.
struct StandInVersionMark: View {
    let track: Track
    @Environment(AppModel.self) private var model
    @State private var choosing = false

    var body: some View {
        let label = StandInMatch.versionLabel(track) ?? String(localized: "Original", bundle: .app)
        Button { choosing = true } label: {
            HStack(spacing: 3) {
                Text(verbatim: label).lineLimit(1)
                Image(systemName: "chevron.down").imageScale(.small)
            }
            .font(.footnote.weight(.semibold))
            .foregroundStyle(.white.opacity(0.85))
            .padding(.horizontal, 8)
            .padding(.vertical, 3)
            .background(.white.opacity(0.16), in: .capsule)
            .fixedSize()
            .frame(minHeight: 44)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityLabel(Text(String(localized: "Version: \(label)", bundle: .app)))
        .accessibilityHint(Text(String(localized: "Choose Another Version", bundle: .app)))
        .sheet(isPresented: $choosing) {
            StandInVersionSheet(playing: track)
                .environment(model)
                .environment(\.locale, model.locale)
                .presentationDetents([.medium, .large])
                .presentationDragIndicator(.visible)
        }
    }
}

/// The versions on YouTube Music that may play for the song: the one found by itself, then each copy found, the one
/// playing ticked.
private struct StandInVersionSheet: View {
    let playing: Track
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var phase: LoadPhase<[Track]> = .loading

    var body: some View {
        NavigationStack {
            Group {
                switch phase {
                case .loading:
                    ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
                case .failed(let message):
                    LoadFailedView(message: message) { Task { await load() } }
                case .loaded(let copies):
                    List {
                        Section {
                            if let song = playing.extra["substituteFor"], StandInChoices.choice(for: song) != nil {
                                Button { choose(nil) } label: {
                                    Text(String(localized: "Automatic", bundle: .app)).foregroundStyle(.primary)
                                }
                            }
                            ForEach(copies, id: \.id) { copy in
                                Button { choose(copy) } label: { row(copy) }
                                    .accessibilityAddTraits(copy.providerID == playing.providerID ? .isSelected : [])
                            }
                        } footer: {
                            Text(copies.isEmpty ? String(localized: "No other versions found.", bundle: .app)
                                : String(localized: "Plays for this song from now on, on this device.", bundle: .app))
                        }
                    }
                }
            }
            .navigationTitle(String(localized: "Version on YouTube Music", bundle: .app))
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } } }
        }
        .task { await load() }
    }

    private func row(_ copy: Track) -> some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: copy.title).foregroundStyle(.primary).lineLimit(2)
                Text(verbatim: [copy.artistLine, copy.duration.map(clock)].compactMap { $0 }.joined(separator: " · "))
                    .font(.footnote)
                    .foregroundStyle(.secondaryText)
                    .lineLimit(1)
            }
            Spacer(minLength: 8)
            if copy.providerID == playing.providerID {
                Image(systemName: "checkmark").fontWeight(.semibold).foregroundStyle(.tint).accessibilityHidden(true)
            }
        }
        .contentShape(.rect)
    }

    private func clock(_ seconds: TimeInterval) -> String { Duration.seconds(seconds).formatted(.time(pattern: .minuteSecond)) }

    private func load() async {
        phase = .loading
        do {
            phase = .loaded(try await model.standInVersions(for: playing))
        } catch is CancellationError {
        } catch {
            phase = .failed(error.localizedDescription)
        }
    }

    private func choose(_ copy: Track?) {
        dismiss()
        Task { await model.chooseStandIn(copy, for: playing) }
    }
}
