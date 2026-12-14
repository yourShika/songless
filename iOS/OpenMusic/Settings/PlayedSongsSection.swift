import OpenMusicCore
import SwiftUI

/// Settings › Playback: how much of what was played stays on the iPhone (`PlayedSongs`), and emptying it.
struct PlayedSongsSection: View {
    @State private var limit = PlayedSongs.savedLimit
    @State private var bytes = PlayedSongs.shared.totalBytes

    var body: some View {
        Section {
            Picker("Keep Played Songs", selection: $limit) {
                ForEach(choices, id: \.self) { megabytes in
                    if megabytes == 0 { Text("Off") } else { Text(DownloadsFormat.size(Int64(megabytes) * PlayedSongs.megabyte)) }
                }
            }
            .onChange(of: limit) { _, limit in
                PlayedSongs.savedLimit = limit
                bytes = PlayedSongs.shared.totalBytes
            }
            if bytes > 0 {
                LabeledContent("Storage Used", value: DownloadsFormat.size(bytes))
                Button("Clear", role: .destructive) {
                    PlayedSongs.shared.clear()
                    bytes = 0
                }
            }
        } footer: {
            Text("A YouTube Music song you play again comes from this device instead of YouTube. YouTube then blocks this network less often, and these songs also play while it does or while you're offline.")
        }
        .onAppear { bytes = PlayedSongs.shared.totalBytes }
    }

    private var choices: [Int] { Array(Set(PlayedSongs.limits + [limit])).sorted() }
}
