import OpenMusicCore
import SwiftUI
import UIKit

/// What is in a `.songless` file before it is added: cover, name, songs, and whether it brings Flow along. One that is
/// already here is kept beside the new one, or replaced when asked to.
struct SongFileSheet: View {
    let file: SharedPlaylist
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var takesTransitions = true
    /// Drawn anew from the file's picture: only its pixels are kept and go on to other devices.
    @State private var cover: Data?

    private var hasFlow: Bool { file.flow || !file.transitions.isEmpty }

    var body: some View {
        let here = model.mixes.mix(file.id)
        NavigationStack {
            List {
                Section {
                    HStack(alignment: .center, spacing: 14) {
                        MixArtwork(mix: preview, side: 96).clipShape(.rect(cornerRadius: 10))
                        VStack(alignment: .leading, spacing: 4) {
                            Text(verbatim: file.title).font(.title3.bold()).lineLimit(3)
                            Text(verbatim: preview.summary).font(.subheadline).foregroundStyle(.secondaryText)
                            if hasFlow {
                                Text(verbatim: flowLine).font(.footnote).foregroundStyle(.secondaryText)
                            }
                        }
                    }
                    .accessibilityElement(children: .combine)
                    if let about = file.about { Text(verbatim: about).font(.subheadline).lineLimit(6) }
                }
                if let here {
                    Section {
                        Label {
                            Text("You already have this playlist, as “\(here.title)”. Replace it, or keep both?")
                        } icon: {
                            Image(systemName: "info.circle.fill").foregroundStyle(.tint)
                        }
                    }
                }
                if hasFlow {
                    Section { Toggle("Take over Flow and its transitions", isOn: $takesTransitions) }
                }
                Section {
                    ForEach(Array(file.tracks.enumerated()), id: \.offset) { _, track in
                        HStack(spacing: 10) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(verbatim: track.displayTitle).lineLimit(1)
                                if !track.artists.isEmpty {
                                    Text(verbatim: track.artistLine).font(.footnote).foregroundStyle(.secondaryText).lineLimit(1)
                                }
                            }
                            Spacer(minLength: 4)
                            ServiceTag(provider: track.provider)
                        }
                        .accessibilityElement(children: .combine)
                    }
                } header: {
                    Text("Songs")
                } footer: {
                    if file.skipped == 1 {
                        Text("1 song in the file can't be used and is left out.")
                    } else if file.skipped > 1 {
                        Text("\(file.skipped) songs in the file can't be used and are left out.")
                    }
                }
            }
            .safeAreaInset(edge: .bottom) { buttons(isHere: here != nil) }
            .navigationTitle("Songless Playlist")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
            }
        }
        .tint(Color.songless)
        .task {
            cover = file.cover.flatMap { PictureReader.image($0, maxSize: 1200) }.flatMap { MixDetailsSheet.squareJPEG(UIImage(cgImage: $0)) }
        }
    }

    private var preview: Mix {
        var mix = Mix(title: file.title, tracks: file.tracks)
        mix.cover = cover
        return mix
    }

    private var flowLine: String {
        let count = file.transitions.count
        let own = count == 0 ? nil : count == 1 ? String(localized: "1 transition of its own", bundle: .app)
            : String(localized: "\(count) transitions of its own", bundle: .app)
        return [file.flow ? String(localized: "Plays with Flow", bundle: .app) : nil, own].compactMap { $0 }.joined(separator: " · ")
    }

    private func buttons(isHere: Bool) -> some View {
        VStack(spacing: 10) {
            Button { add(replace: false) } label: {
                Text(isHere ? LocalizedStringKey("Keep Both") : LocalizedStringKey("Add Playlist"))
                    .font(.headline).onAccentLabel().frame(maxWidth: .infinity, minHeight: 30)
            }
            .buttonStyle(.glassProminent)
            if isHere {
                Button { add(replace: true) } label: {
                    Text("Replace").frame(maxWidth: .infinity, minHeight: 30)
                }
                .buttonStyle(.glass)
            }
        }
        .padding(.horizontal, 20)
        .padding(.top, 8)
        .padding(.bottom, 4)
    }

    private func add(replace: Bool) {
        dismiss()
        model.transfer.add(file, cover: cover, transitions: hasFlow && takesTransitions, replace: replace, to: model)
    }
}
