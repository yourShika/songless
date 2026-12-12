import OpenMusicCore
import SwiftUI

/// Library › Recently Deleted: Songless playlists deleted here or on another device in the last 30 days, with their
/// songs. Restore brings one back (on the other devices too); Delete Now lets go of it at once.
struct RecentlyDeletedPage: View {
    @Environment(AppModel.self) private var model
    @Environment(\.locale) private var locale
    @State private var deleting: KeptMix?
    @State private var confirmAll = false

    var body: some View {
        let entries = model.mixes.recentlyDeleted
        Group {
            if entries.isEmpty {
                TileUnavailableView(title: "Nothing Deleted", symbol: "trash", color: .indigo,
                                    message: Text("Songless playlists you delete stay here for 30 days."))
                    .background { ColorWash(color: .indigo) }
            } else {
                List {
                    Section {
                        ForEach(entries) { entry in row(entry) }
                    } footer: {
                        Text("Deleted playlists stay here for 30 days. Restoring one brings it back with its songs, on your other devices too.")
                            .foregroundStyle(.secondaryText)
                    }
                }
                .listStyle(.plain)
                .songlessBackdrop(model.player.current?.artwork)
            }
        }
        .navigationTitle("Recently Deleted")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            if !entries.isEmpty {
                ToolbarItem(placement: .topBarTrailing) {
                    Button("Delete All", role: .destructive) { confirmAll = true }
                }
            }
        }
        .confirmationDialog("Delete all of these playlists for good?", isPresented: $confirmAll, titleVisibility: .visible) {
            Button("Delete All", role: .destructive) { model.mixes.deleteForGood(model.mixes.recentlyDeleted) }
        } message: {
            Text("They can't be restored after that. The songs stay on their services.")
        }
        .confirmationDialog(Text("Delete “\(deleting?.mix.title ?? "")” for good?"),
                            isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }),
                            titleVisibility: .visible, presenting: deleting) { entry in
            Button("Delete Now", role: .destructive) { model.mixes.deleteForGood([entry]) }
        } message: { _ in
            Text("It can't be restored after that. The songs stay on their services.")
        }
    }

    private func row(_ entry: KeptMix) -> some View {
        let until = entry.at.addingTimeInterval(KeptMix.keepFor).formatted(.dateTime.day().month(.wide).locale(locale))
        return HStack(spacing: 12) {
            MixArtwork(mix: entry.mix, side: 52).clipShape(.rect(cornerRadius: 6))
            VStack(alignment: .leading, spacing: 2) {
                Text(entry.mix.title).lineLimit(1)
                Text(entry.mix.summary).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                Text("Kept until \(until)").font(.footnote).foregroundStyle(.secondaryText).lineLimit(1)
            }
            .accessibilityElement(children: .combine)
            Spacer(minLength: 8)
            Button("Restore") { restore(entry) }
                .buttonStyle(.bordered)
                .frame(minHeight: 44)
                .accessibilityLabel("Restore “\(entry.mix.title)”")
        }
        .listRowBackground(Color.clear)
        .swipeActions {
            Button("Delete Now", systemImage: "trash", role: .destructive) { deleting = entry }
        }
        .contextMenu {
            Button("Restore", systemImage: "arrow.uturn.backward") { restore(entry) }
            Button("Delete Now", systemImage: "trash", role: .destructive) { deleting = entry }
        }
    }

    private func restore(_ entry: KeptMix) {
        model.mixes.restoreDeleted(entry)
        model.show(AppModel.Toast(text: String(localized: "Restored “\(entry.mix.title)”", bundle: .app), symbol: "arrow.uturn.backward"))
    }
}

/// Restore Earlier Version ›: versions of a playlist that another device's change, a merge or a backup replaced in the
/// last 30 days, by when. Nothing when there are none.
struct EarlierVersionsMenu: View {
    let mix: Mix
    @Environment(AppModel.self) private var model
    @Environment(\.locale) private var locale

    var body: some View {
        let versions = model.mixes.versions(of: mix.id)
        if !versions.isEmpty {
            Menu("Restore Earlier Version", systemImage: "clock.arrow.circlepath") {
                ForEach(versions) { entry in
                    Button {
                        model.mixes.restoreVersion(entry)
                        model.show(AppModel.Toast(text: String(localized: "Restored an earlier version of “\(entry.mix.title)”", bundle: .app),
                                                  symbol: "clock.arrow.circlepath"))
                    } label: {
                        Text(entry.at.formatted(.dateTime.day().month(.wide).hour().minute().locale(locale)))
                        Text(entry.mix.summary)
                    }
                }
            }
        }
    }
}
