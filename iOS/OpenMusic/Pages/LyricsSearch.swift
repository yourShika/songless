import OpenMusicCore
import SwiftUI

// Songs found by a line of their lyrics, in what is kept on this iPhone: nothing is asked of anyone. Windows:
// Pages/SearchPage.Lyrics.cs.

extension AppModel {
    /// The songs whose kept lyrics hold the query, the best ones first.
    func songsByLyrics(_ query: String) async -> [LyricsLibrary.Found] {
        guard LyricsSearch.isWorthIt(query) else { return [] }
        let saved = downloads.songs.compactMap { song in song.lyrics.map { (track: song.track, lyrics: $0) } }
        return await lyricsTools.library.search(query, others: saved)
    }

    /// Plays the song from that line, with its lyrics open. Lyrics without times start at the beginning.
    func play(_ found: LyricsLibrary.Found, query: String) {
        play([found.track], from: PlaybackContext(kind: .search, title: query))
        if let time = found.time {
            // A breath before the line, at the times the listener set.
            player.seek(to: max(0, time + Double(lyricsOffset(found.track)) / 1000 - 0.3))
        }
        nowPlayingMode = .lyrics
        isNowPlayingPresented = true
    }
}

/// "In the Lyrics": each song with the line that was found.
struct LyricsHits: View {
    let found: [LyricsLibrary.Found]
    let query: String
    @Environment(AppModel.self) private var model

    var body: some View {
        ForEach(found) { hit in
            SongRow(track: hit.track, subtitle: "“\(hit.text)”", service: hit.track.provider) { model.play(hit, query: query) }
                .accessibilityHint("Plays the song from this line")
                .padding(.vertical, 6)
                .padding(.horizontal, Metrics.gutter)
        }
    }
}

/// The same at the end of a service search, under its own title; nothing while there is none.
struct LyricsHitsSection: View {
    let query: String
    @Environment(AppModel.self) private var model
    @State private var found: [LyricsLibrary.Found] = []

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            if !found.isEmpty {
                SectionHeader(title: String(localized: "In Your Songs' Lyrics", bundle: .app))
                LyricsHits(found: Array(found.prefix(5)), query: query)
            }
        }
        .task(id: query) {
            let hits = await model.songsByLyrics(query)
            if !Task.isCancelled { found = hits }
        }
    }
}

// MARK: - Settings

/// Settings › Now Playing: translated lyrics, and the lyrics kept on this iPhone.
struct LyricsSettingsSections: View {
    @Environment(AppModel.self) private var model
    @State private var size: (songs: Int, bytes: Int)?
    @State private var asksDelete = false

    var body: some View {
        @Bindable var tools = model.lyricsTools
        Section {
            Toggle("Translate Lyrics", isOn: $tools.translates)
            if tools.translates { LyricsLanguagePicker() }
        } footer: {
            Text("A translation shows below each line. It is made on your iPhone, the lyrics aren't sent anywhere. With Songless Hub, your PC shows translations made here too.")
        }
        Section {
            Toggle("Keep Lyrics on This iPhone", isOn: $tools.keeps)
            if let size, size.songs > 0 {
                Button("Delete Kept Lyrics", role: .destructive) { asksDelete = true }
                    .confirmationDialog("Delete the lyrics kept on this iPhone?", isPresented: $asksDelete, titleVisibility: .visible) {
                        Button("Delete", role: .destructive) {
                            Task {
                                await tools.library.clear()
                                self.size = await tools.library.size()
                            }
                        }
                    }
            }
        } footer: {
            VStack(alignment: .leading, spacing: 4) {
                Text("The lyrics of the last 1000 songs you listened to stay here, so Search finds a song by a line and they show without internet.")
                if let size, size.songs > 0 {
                    Text("\(size.songs) songs, \(Int64(size.bytes).formatted(.byteCount(style: .file).locale(AppLanguage.locale)))")
                }
            }
        }
        .task { size = await tools.library.size() }
    }
}
