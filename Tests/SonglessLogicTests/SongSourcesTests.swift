import Foundation
import Testing
@testable import SonglessLogic

/// When a Song Can't Play: one choice per service over the keys the old switches had.
@Suite struct SongSourcesTests {
    /// What the switches before could be set to, and what the page shows for it.
    @Test(arguments: [
        (true, [ProviderID](), SongSources.Choice.copyIfNeeded, SongSources.Choice.copyIfNeeded),
        (false, [], .only, .only),
        (true, [.spotify], .always, .copyIfNeeded),
        (false, [.spotify], .always, .only),
        (true, [.soundcloud], .copyIfNeeded, .always),
        (false, [.spotify, .soundcloud], .always, .always),
    ])
    func whatWasSetBefore(_ oneSwitch: Bool, _ listed: [ProviderID], _ spotify: SongSources.Choice, _ soundCloud: SongSources.Choice) {
        let sources = SongSources(spotifyFallback: oneSwitch, shownOnly: Set(listed))
        #expect(sources[.spotify] == spotify && sources[.soundcloud] == soundCloud)
        #expect(sources[.youtubeMusic] == .copyIfNeeded)
        #expect(SongSources(youtubeFallback: false)[.youtubeMusic] == .only)
    }

    /// The listener's files are no service: there is nothing to choose, and nobody is asked for a song like them.
    @Test func filesHaveNoChoice() {
        var sources = SongSources()
        sources[.local] = .always
        #expect(sources == SongSources() && sources[.local] == .only && !sources.mayStandIn(for: .local))
        let name = "songless-sources-\(UUID().uuidString)", defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        defaults.set(["local", "spotify"], forKey: "playback.shownOnly")
        #expect(SongSources(saved: defaults).shownOnly == [.spotify])
    }

    /// SoundCloud followed Spotify's switch: choosing for Spotify leaves SoundCloud as it was.
    @Test(arguments: [true, false], SongSources.Choice.allCases)
    func spotifysChoiceLeavesSoundCloudAlone(_ before: Bool, _ choice: SongSources.Choice) {
        var sources = SongSources(spotifyFallback: before)
        let soundCloud = sources[.soundcloud]
        sources[.spotify] = choice
        #expect(sources[.spotify] == choice)
        #expect(sources[.soundcloud] == soundCloud && sources.soundCloudFallback == before)
        // And the other way round.
        let spotify = sources[.spotify]
        for other in SongSources.Choice.allCases {
            sources[.soundcloud] = other
            #expect(sources[.soundcloud] == other && sources[.spotify] == spotify)
        }
    }

    @Test func alwaysKeepsWhatWasChosenBesides() {
        var sources = SongSources(spotifyFallback: false, soundCloudFallback: false)
        sources[.spotify] = .always
        sources[.soundcloud] = .always
        #expect(!sources.spotifyFallback && sources.soundCloudFallback == false && sources.shownOnly == [.spotify, .soundcloud])
        #expect(sources.mayStandIn(for: .spotify) && sources.mayStandIn(for: .soundcloud))
        sources[.soundcloud] = .only
        #expect(sources.shownOnly == [.spotify] && !sources.mayStandIn(for: .soundcloud))
    }

    /// What an older version saved is read as it was, and SoundCloud's own choice only once there is one.
    @Test func savedUnderTheOldNames() throws {
        let defaults = try #require(UserDefaults(suiteName: "song-sources-tests"))
        let keys = ["playback.youtubeStandIn", "playback.soundCloudFallback", "playback.soundCloudStandIn", "playback.shownOnly"]
        defer { for key in keys { defaults.removeObject(forKey: key) } }
        for key in keys { defaults.removeObject(forKey: key) }
        #expect(SongSources(saved: defaults) == SongSources())
        defaults.set(false, forKey: "playback.youtubeStandIn")
        defaults.set(["spotify", "tidal"], forKey: "playback.shownOnly")
        var sources = SongSources(saved: defaults)
        #expect(sources == SongSources(spotifyFallback: false, shownOnly: [.spotify]))
        sources.save(to: defaults)
        #expect(defaults.object(forKey: "playback.soundCloudFallback") == nil)
        sources[.spotify] = .copyIfNeeded
        sources[.youtubeMusic] = .only
        sources.save(to: defaults)
        #expect(defaults.object(forKey: "playback.soundCloudFallback") as? Bool == false)
        #expect(defaults.object(forKey: "playback.soundCloudStandIn") as? Bool == false)
        #expect(SongSources(saved: defaults) == sources && sources[.soundcloud] == .only)
    }

    @Test func youtubeHasNoAlways() {
        #expect(SongSources.choices(for: .youtubeMusic) == [.copyIfNeeded, .only])
        var sources = SongSources()
        sources[.youtubeMusic] = .always
        #expect(sources == SongSources())
        sources[.youtubeMusic] = .only
        #expect(!sources.mayStandIn(for: .youtubeMusic) && sources.soundCloudFallback == nil && sources.shownOnly.isEmpty)
        sources[.youtubeMusic] = .copyIfNeeded
        #expect(sources == SongSources())
    }
}
