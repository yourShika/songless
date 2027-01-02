import OpenMusicCore
import SwiftUI

// MARK: Your Mix

/// Your Mix: the day's songs, the new ones named as such, Play, Shuffle and Keep as Playlist. Or the mix of the year.
/// Windows: YourMixPage.
struct YourMixPage: View {
    var ofYear = false
    @Environment(AppModel.self) private var model
    @Environment(\.colorScheme) private var scheme
    @State private var palette: ArtworkPalette?
    /// The playlist made of the mix on this page.
    @State private var kept: (day: String, id: UUID)?

    var body: some View {
        let suggestions = model.suggestions
        Group {
            if let mix = ofYear ? suggestions.ofYear : suggestions.mix {
                list(mix)
            } else {
                TileUnavailableView(title: "Your Mix", symbol: "wand.and.sparkles", color: .songless, message: ofYear ? Text("The mix of your year comes in December.") : Text(verbatim: suggestions.mixText))
                    .background { ColorWash(color: .songless) }
            }
        }
        .navigationTitle(Text(verbatim: (ofYear ? suggestions.ofYear : nil)?.title ?? String(localized: "Your Mix", bundle: .app)))
        .navigationBarTitleDisplayMode(.inline)
        .task { if !ofYear { await suggestions.openedMix() } }
    }

    private func list(_ mix: DayMix) -> some View {
        let suggestions = model.suggestions
        let tint = PageTint(palette: palette, scheme: scheme)
        let isCurrent = model.isSource(mix.context)
        let playlist = Mix(title: mix.context.title, tracks: mix.tracks)
        let cover = MixArtwork.covers(playlist).first
        return List {
            Section {
                VStack(spacing: 8) {
                    MixArtwork(mix: playlist, side: 200)
                        .clipShape(.rect(cornerRadius: 16))
                        .shadow(color: (palette?.colors[4] ?? Color.songlessGlow).opacity(0.5), radius: 24, y: 12)
                        .padding(.bottom, 8)
                    Text(verbatim: mix.title).font(.title2.bold()).accessibilityAddTraits(.isHeader)
                    Text(ofYear ? SuggestionCenter.yearText(mix) : suggestions.mixText).font(.subheadline).foregroundStyle(.secondaryText)
                        .multilineTextAlignment(.center)
                        .padding(.horizontal, 16)
                }
                .frame(maxWidth: .infinity)
                .padding(.top, 8)
                TintedPlayButtons(tint: tint, isCurrentPlaying: isCurrent && model.player.isPlaying,
                                  play: { if model.togglesHere(isCurrent) { model.player.togglePlayPause() } else { suggestions.play(mix) } },
                                  shuffle: { suggestions.play(mix, shuffled: true) })
                keepButton(mix).frame(maxWidth: .infinity).foregroundStyle(tint.accent)
            }
            .listRowSeparator(.hidden)
            .listRowBackground(Color.clear)
            Section {
                ForEach(mix.tracks) { track in
                    SongRow(track: track, source: mix.context, subtitle: subtitle(track, in: mix), service: track.provider, showsDuration: true) { suggestions.play(mix, from: track) }
                        .listRowBackground(Color.clear)
                        .listRowSeparatorTint(.white.opacity(0.12))
                }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background { PaletteBackground(palette: palette) }
        .tint(tint.accent)
        .task(id: cover?.shownURLNow(minPixels: 64)) {
            if palette == nil { palette = ArtworkPalette.cached(cover) }
            guard let sampled = await ArtworkPalette.resolved(cover) else { return }
            withAnimation(.easeInOut(duration: 0.7)) { palette = sampled }
        }
    }

    private func subtitle(_ track: Track, in mix: DayMix) -> String {
        mix.isNew(track) ? String(localized: "New to you", bundle: .app) + " · " + track.artistLine : track.artistLine
    }

    /// Only the button itself reacts, not the whole row.
    @ViewBuilder
    private func keepButton(_ mix: DayMix) -> some View {
        let made = kept.flatMap { $0.day == mix.day && model.mixes.mix($0.id) != nil ? $0.id : nil } ?? model.suggestions.kept(mix)
        if let made {
            Button { model.open(.mix(made)) } label: { label("Show Playlist", "music.note.list") }.buttonStyle(.borderless)
        } else {
            Button {
                guard let playlist = model.suggestions.keep(mix) else { return }
                kept = (mix.day, playlist.id)
                model.show(.init(text: String(localized: "Kept as “\(playlist.title)”", bundle: .app), symbol: "text.badge.plus"))
            } label: { label("Keep as Playlist", "text.badge.plus") }.buttonStyle(.borderless)
        }
    }

    private func label(_ title: LocalizedStringKey, _ symbol: String) -> some View {
        Label(title, systemImage: symbol).font(.subheadline.weight(.semibold)).frame(minHeight: 44).contentShape(.rect)
    }
}

// MARK: Finds

/// Finds: the songs Songless suggested and the listener heard to the end. Keep puts one among the liked songs or in a
/// playlist, Not for Me takes it off the list, with Undo. Windows: FindsPage.
struct FindsPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let suggestions = model.suggestions
        let songs = suggestions.finds
        Group {
            if songs.isEmpty {
                TileUnavailableView(title: "No Finds Yet", symbol: "star", color: .orange,
                                    message: suggestions.keepsFinds ? Text("Let a radio, Shuffle & Discover or Your Mix play. New songs you hear to the end show up here.")
                                        : Text("Finds are switched off in Settings › Suggestions."))
                    .background { ColorWash(color: .orange) }
            } else {
                List {
                    Section {
                        ForEach(songs) { FindRow(song: $0) }
                    } header: {
                        Text("Songs from radio, Shuffle & Discover and Your Mix that you heard to the end. Keep the ones you like.")
                            .font(.subheadline)
                            .foregroundStyle(.secondaryText)
                            .textCase(nil)
                            .padding(.bottom, 6)
                    }
                }
                .listStyle(.plain)
                .songlessBackdrop(model.player.current?.artwork)
            }
        }
        .navigationTitle("Finds")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            if !songs.isEmpty {
                ToolbarItem(placement: .topBarTrailing) {
                    Button("Play", systemImage: "play.fill") { suggestions.playFinds() }
                }
            }
        }
    }
}

/// A Year Ago Today: what was played on this day a year ago (or the days around it), most played first.
struct YearAgoPage: View {
    @Environment(AppModel.self) private var model

    var body: some View {
        let day = YearAgo.songs(model.playLog.plays)
        List {
            if let day {
                Section {
                    ForEach(Array(day.songs.enumerated()), id: \.element.id) { offset, song in
                        TrackRow(track: song, source: nil, service: song.provider) { Self.play(day, from: offset, model: model) }
                    }
                } header: {
                    Text(Self.line(day)).font(.subheadline).foregroundStyle(.secondaryText).textCase(nil).padding(.bottom, 6)
                }
            }
        }
        .listStyle(.plain)
        .songlessBackdrop(model.player.current?.artwork)
        .navigationTitle("A Year Ago Today")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            if let day {
                ToolbarItem(placement: .topBarTrailing) {
                    Button("Play", systemImage: "play.fill") { Self.play(day, model: model) }
                }
            }
        }
    }

    /// "16 December 2025" or "Around 16 December 2025".
    static func line(_ day: YearAgo.Day) -> String {
        let date = day.day.formatted(Date.FormatStyle(date: .long, time: .omitted, locale: AppLanguage.locale))
        return day.around ? String(localized: "Around \(date)", bundle: .app) : date
    }

    static func play(_ day: YearAgo.Day, from index: Int? = nil, model: AppModel) {
        model.play(day.songs, startAt: index, from: PlaybackContext(kind: .other, id: "yearAgo", title: String(localized: "A Year Ago Today", bundle: .app)))
    }
}

private struct FindRow: View {
    let song: Track
    @Environment(AppModel.self) private var model
    @ScaledMetric(relativeTo: .body) private var side: CGFloat = 46

    var body: some View {
        let suggestions = model.suggestions
        HStack(spacing: 4) {
            Button { suggestions.playFinds(from: song) } label: {
                HStack(spacing: 12) {
                    ArtworkView(artwork: song.artwork, points: side)
                        .frame(width: side, height: side)
                        .clipShape(.rect(cornerRadius: 6))
                        .accessibilityHidden(true)
                    VStack(alignment: .leading, spacing: 3) {
                        Text(song.displayTitle)
                            .foregroundStyle(model.isPlaying(song, from: nil) ? AnyShapeStyle(.tint) : AnyShapeStyle(.primary))
                            .lineLimit(1)
                        HStack(spacing: 5) {
                            ServiceTag(provider: song.provider)
                            Text(song.artistLine).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                        }
                    }
                    Spacer(minLength: 4)
                }
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            Menu {
                if model.canLike(song) { Button("Like", systemImage: "heart") { suggestions.like(song) } }
                AddToMixMenu(item: .track(song))
            } label: {
                Text("Keep").font(.subheadline.weight(.semibold)).padding(.horizontal, 10).frame(minWidth: 44, minHeight: 44).contentShape(.rect)
            }
            .accessibilityLabel(Text(verbatim: String(localized: "Keep", bundle: .app) + ": " + song.displayTitle))
            Button { suggestions.letGo(song) } label: {
                Image(systemName: "xmark").font(.footnote.weight(.bold)).foregroundStyle(.secondaryText).frame(width: 44, height: 44).contentShape(.rect)
            }
            .buttonStyle(.borderless)
            .accessibilityLabel(Text(verbatim: String(localized: "Not for Me", bundle: .app) + ": " + song.displayTitle))
        }
        .listRowBackground(Color.clear)
        .swipeActions(edge: .trailing) {
            Button("Not for Me", systemImage: "xmark") { suggestions.letGo(song) }.tint(.gray)
        }
        .contextMenu { TrackMenu(track: song) }
    }
}

// MARK: Release Radar

/// Release Radar: new albums and singles of the artists the listener hears and follows. Windows: RadarPage.
struct ReleaseRadarPage: View {
    @Environment(AppModel.self) private var model

    private struct Period: Identifiable {
        let id: Int
        let title: LocalizedStringKey
        var releases: [ReleaseRadar.Release]
    }

    var body: some View {
        let releases = model.suggestions.releases
        Group {
            if releases.isEmpty {
                TileUnavailableView(title: "Nothing New Yet", symbol: "dot.radiowaves.left.and.right", color: .purple,
                                    message: model.suggestions.watchesReleases
                                        ? Text("From now on, what your artists bring out shows up here. The first look at every artist takes a few days.")
                                        : Text("Release Radar is switched off in Settings › Suggestions."))
                    .background { ColorWash(color: .purple) }
            } else {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 18) {
                        Text("New albums and singles of the artists you hear and follow. Songless looks once a day, a few artists at a time.")
                            .font(.subheadline)
                            .foregroundStyle(.secondaryText)
                        ForEach(periods(releases)) { period in
                            Text(period.title).font(.title3.bold()).accessibilityAddTraits(.isHeader)
                            LazyVGrid(columns: [GridItem(.adaptive(minimum: 150), spacing: 16, alignment: .top)], alignment: .leading, spacing: 20) {
                                ForEach(period.releases, id: \.item.id) { release in
                                    MediaCard(item: release.item, width: 150, line: SuggestionCenter.line(release))
                                }
                            }
                        }
                    }
                    .padding(.horizontal, Metrics.gutter)
                    .padding(.vertical, 12)
                }
                .songlessBackdrop(model.player.current?.artwork)
            }
        }
        .navigationTitle("Release Radar")
        .navigationBarTitleDisplayMode(.inline)
    }

    private func periods(_ releases: [ReleaseRadar.Release]) -> [Period] {
        let today = DayText.number(SuggestionCenter.today) ?? 0
        var periods = [Period(id: 7, title: "This Week", releases: []), Period(id: 31, title: "This Month", releases: []),
                       Period(id: .max, title: "Earlier", releases: [])]
        for release in releases {
            let age = DayText.number(release.day).map { today - $0 } ?? 0
            if let i = periods.firstIndex(where: { age <= $0.id }) { periods[i].releases.append(release) }
        }
        return periods.filter { !$0.releases.isEmpty }
    }
}
