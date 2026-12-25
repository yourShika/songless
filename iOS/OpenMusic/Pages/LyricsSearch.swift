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
        let context = PlaybackContext(kind: .search, title: query)
        // A breath before the line, at the times the listener set.
        let line = found.time.map { max(0, $0 + Double(lyricsOffset(found.track)) / 1000 - 0.3) }
        if hub?.playThere([QueueEntry(track: found.track, context: context)], at: 0, position: line ?? 0, shuffled: nil) != true {
            play([found.track], from: context)
            if let line { player.seek(to: line) }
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
            SongRow(track: hit.track, source: nil, subtitle: "“\(hit.text)”", service: hit.track.provider) { model.play(hit, query: query) }
                .accessibilityHint("Plays the song from this line")
                .padding(.vertical, 6)
                .padding(.horizontal, Metrics.gutter)
        }
    }
}

/// The best of them under their own title.
struct LyricsHitsList: View {
    let found: [LyricsLibrary.Found]
    let query: String

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            SectionHeader(title: String(localized: "In Your Songs' Lyrics", bundle: .app))
            LyricsHits(found: Array(found.prefix(5)), query: query)
        }
    }
}

/// The same at the end of a service search; nothing while there is none.
struct LyricsHitsSection: View {
    let query: String
    @Environment(AppModel.self) private var model
    @State private var found: [LyricsLibrary.Found] = []

    var body: some View {
        // A stack, so that the task runs while there is nothing to show.
        VStack(spacing: 0) {
            if !found.isEmpty { LyricsHitsList(found: found, query: query) }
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
