import AppIntents
import OpenMusicCore

// What Siri and the Shortcuts app can be given by name. The files in this folder are also read by
// scripts/app-intents.py, which writes the index iOS needs to find the actions (see there before using another App
// Intents feature here).

/// A Songless playlist, an artist or a song: "Play … in Songless".
nonisolated struct SiriChoice: AppEntity {
    static let typeDisplayRepresentation: TypeDisplayRepresentation = "Playlist, Artist or Song"
    static let defaultQuery = SiriChoiceQuery()

    /// "playlist:<uuid>", "artist:<name>", "song:<id>", "songless:mix", "songless:continue" or "search:<words>".
    let id: String
    let name: String
    let detail: String

    var displayRepresentation: DisplayRepresentation { DisplayRepresentation(title: "\(name)", subtitle: "\(detail)") }
}

nonisolated struct SiriChoiceQuery: EntityStringQuery {
    func entities(for identifiers: [String]) async throws -> [SiriChoice] {
        await SiriSources.ready()
        return await SiriSources.choices(ids: identifiers)
    }

    /// Typed or said: what's known by that name, and always the words themselves, which are searched for.
    func entities(matching string: String) async throws -> [SiriChoice] {
        await SiriSources.ready()
        return await SiriSources.choices(matching: string)
    }

    func suggestedEntities() async throws -> [SiriChoice] {
        await SiriSources.ready()
        return await SiriSources.choices
    }
}

/// A Songless playlist.
nonisolated struct SiriPlaylist: AppEntity {
    static let typeDisplayRepresentation: TypeDisplayRepresentation = "Songless Playlist"
    static let defaultQuery = SiriPlaylistQuery()

    let id: String
    let name: String
    let detail: String

    var displayRepresentation: DisplayRepresentation { DisplayRepresentation(title: "\(name)", subtitle: "\(detail)") }
}

nonisolated struct SiriPlaylistQuery: EntityStringQuery {
    func entities(for identifiers: [String]) async throws -> [SiriPlaylist] {
        await SiriSources.ready()
        return await SiriSources.playlists.filter { identifiers.contains($0.id) }
    }

    func entities(matching string: String) async throws -> [SiriPlaylist] {
        await SiriSources.ready()
        return await SiriSources.playlists.filter { $0.name.localizedStandardContains(string) }
    }

    func suggestedEntities() async throws -> [SiriPlaylist] {
        await SiriSources.ready()
        return await SiriSources.playlists
    }
}

/// What "Turn on … in Songless" can switch.
nonisolated enum SiriSwitch: String, AppEnum {
    case flow, privateSession, shuffle, discover, repeatAll

    static let typeDisplayRepresentation: TypeDisplayRepresentation = "Switch"
    static let caseDisplayRepresentations: [SiriSwitch: DisplayRepresentation] = [
        .flow: "Flow",
        .privateSession: "Private Session",
        .shuffle: "Shuffle",
        .discover: "Shuffle & Discover",
        .repeatAll: "Repeat",
    ]
}

/// The names behind the choices, read from the app's own data.
@MainActor
enum SiriSources {
    private static var model: AppModel { .shared }

    /// Siri can ask before any window is there: the app starts first.
    static func ready() async { await model.readyToPlay() }

    static var playlists: [SiriPlaylist] {
        model.mixes.mixes.filter { !$0.tracks.isEmpty }.map { mix in
            SiriPlaylist(id: mix.id.uuidString, name: mix.title, detail: String(localized: "\(mix.tracks.count) songs", bundle: .app))
        }
    }

    /// Siri learns every phrase with every name, and takes 1000 in all: 40 playlists, 30 artists and 30 songs.
    static var choices: [SiriChoice] {
        // Nothing of a service the listener signed out of.
        let allowed = model.systemSearch.services(of: model)
        let most = MostPlayed(model.playLog.plays.filter { allowed.contains($0.track.provider) }, artists: 40, songs: 40)
        let playlists = playlists.map { SiriChoice(id: "playlist:" + $0.id, name: $0.name, detail: String(localized: "Playlist", bundle: .app)) }
        let artists = most.artists.map { SiriChoice(id: "artist:" + $0.name, name: $0.name, detail: String(localized: "Artist", bundle: .app)) }
        let songs = most.songs.map { SiriChoice(id: "song:" + $0.id, name: $0.displayTitle, detail: $0.artistLine) }
        let all = own + Array(playlists.prefix(40)) + Array(artists.prefix(30)) + Array(songs.prefix(30))
        return SpokenNames.pick(all.map(\.name), limit: 100).map { all[$0] }
    }

    /// Songless's own lists: Your Mix and Continue Listening, once there are any.
    private static var own: [SiriChoice] {
        let suggestions = model.suggestions
        var own: [SiriChoice] = []
        if suggestions.mix != nil { own.append(yourMix) }
        if !suggestions.places.isEmpty { own.append(goOn) }
        return own
    }

    private static var yourMix: SiriChoice {
        SiriChoice(id: "songless:mix", name: String(localized: "Your Mix", bundle: .app), detail: String(localized: "Playlist", bundle: .app))
    }

    private static var goOn: SiriChoice {
        SiriChoice(id: "songless:continue", name: String(localized: "Continue Listening", bundle: .app), detail: String(localized: "Go on with the last song, album or playlist", bundle: .app))
    }

    static func choices(ids: [String]) -> [SiriChoice] { ids.compactMap(choice) }

    private static func choice(_ id: String) -> SiriChoice? {
        let parts = id.split(separator: ":", maxSplits: 1).map(String.init)
        guard parts.count == 2 else { return nil }
        switch parts[0] {
        case "playlist":
            return playlists.first { $0.id == parts[1] }.map { SiriChoice(id: id, name: $0.name, detail: String(localized: "Playlist", bundle: .app)) }
        case "artist": return SiriChoice(id: id, name: parts[1], detail: String(localized: "Artist", bundle: .app))
        case "song": return song(parts[1]).map { SiriChoice(id: id, name: $0.displayTitle, detail: $0.artistLine) }
        case "songless": return parts[1] == "mix" ? yourMix : goOn
        case "search": return SiriChoice(id: id, name: parts[1], detail: String(localized: "Search", bundle: .app))
        default: return nil
        }
    }

    static func choices(matching words: String) -> [SiriChoice] {
        let found = choices.filter { $0.name.localizedStandardContains(words) }
        guard let request = MusicRequest(words, spoken: true) else { return found }
        return found + [SiriChoice(id: "search:" + request.words, name: request.words, detail: String(localized: "Search", bundle: .app))]
    }

    private static func song(_ id: String) -> Track? {
        model.playLog.plays.last { $0.track.id == id }?.track
    }

    static func play(_ choice: SiriChoice) async -> AppModel.CommandAnswer? {
        let parts = choice.id.split(separator: ":", maxSplits: 1).map(String.init)
        guard parts.count == 2 else { return nil }
        switch parts[0] {
        case "songless": return parts[1] == "mix" ? model.playYourMix(shuffled: false) : await model.suggestions.continueNewest()
        case "playlist": return await play(playlist: parts[1], shuffled: model.player.shuffleMode != .off)
        case "song":
            guard let track = song(parts[1]) else { break }
            return await model.start(.track(track), shuffled: false)
        case "artist":
            // Their page is known from a play: no search.
            let known = MostPlayed(model.playLog.plays, artists: 60, songs: 0).artists.first { $0.name == parts[1] }
            if let known, let id = known.artistID {
                return await model.start(.artist(Artist(providerID: id, provider: known.provider, name: known.name)), shuffled: true)
            }
            guard var request = MusicRequest(parts[1]) else { break }
            request.kind = .artist
            return await model.play(request)
        default: break
        }
        guard let request = MusicRequest(choice.name) else { return nil }
        return await model.play(request)
    }

    static func play(playlist id: String, shuffled: Bool) async -> AppModel.CommandAnswer? {
        guard let mix = model.mixes.mixes.first(where: { $0.id.uuidString == id }) else {
            return .failed(String(localized: "This playlist isn't there anymore.", bundle: .app), symbol: "music.note.list")
        }
        return model.play(own: mix, shuffled: shuffled)
    }
}
