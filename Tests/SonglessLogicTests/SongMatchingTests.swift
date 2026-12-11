import Foundation
import Testing
@testable import SonglessLogic

/// Telling the same recording apart on two services from title, artists and length (the YouTube Music stand-in,
/// Convert Playlist). The same cases as the Windows port (CrossServiceTests, StandInTests) where they overlap.
@Suite struct SongMatchingTests {
    @Test func normalizeFoldsAccentsAndDropsExtras() {
        #expect(SongMatching.normalize("Krzyż (Official Video)") == "krzyz")
        #expect(SongMatching.normalize("Song feat. Guest") == "song")
        #expect(SongMatching.normalize("Song [Remastered 2011]") == "song")
        #expect(SongMatching.normalize("Don't Stop - Remastered 2011") == "don t stop")
        #expect(SongMatching.normalize("  Ça   Plane Pour Moi! ") == "ca plane pour moi")
    }

    @Test func titlePartsSplitTheNameFromTheKindOfRecording() {
        let live = SongMatching.parts("Get Lucky (Live at Wembley)")
        #expect(live.base == "get lucky")
        #expect(live.versions == [.live])
        let remix = SongMatching.parts("Get Lucky Remix")
        #expect(remix.base == "get lucky")
        #expect(remix.versions == [.remix])
        // "Live Forever" is a song, not a live take: live counts only in the extras.
        #expect(SongMatching.parts("Live Forever").versions.isEmpty)
        #expect(SongMatching.parts("Live Forever").base == "live forever")
        #expect(SongMatching.parts("Song - Acoustic Version").versions == [.acoustic])
        #expect(SongMatching.parts("Song (sped up)").versions == [.spedUp])
        #expect(SongMatching.parts("Song (Slowed + Reverb)").versions == [.slowed])
        #expect(SongMatching.parts("Song – Radio Edit").versions == [.radioEdit])
        #expect(SongMatching.parts("Song (feat. Guest) [Live]").base == "song")
    }

    @Test func theSameRecordingScoresFull() {
        let target = song("Krzyż", "Kaśka Sochacka", duration: 200, provider: .spotify)
        let score = SongMatching.score(song("Krzyz (Official Video)", "Kaska Sochacka", duration: 202), for: target)
        #expect(score.value == 100)
        #expect(score.titleMatches && score.artistMatches)
        #expect(score.lengthDifference == 2)
        #expect(score.versionDifference.isEmpty)
    }

    @Test func aChannelNameCountsAsTheArtist() {
        let target = song("Krzyż", "Kaśka Sochacka", duration: 200, provider: .spotify)
        #expect(SongMatching.score(song("Krzyż", "KaskaSochackaVEVO", duration: 200), for: target).artistMatches)
        // A YouTube upload that names the artist only in its title.
        #expect(SongMatching.score(song("Kaśka Sochacka - Krzyż", "Some Channel", duration: 200), for: target).artistMatches)
    }

    @Test func anotherArtistOrCutOrVersionScoresLower() {
        let target = song("Krzyż", "Kaśka Sochacka", duration: 200, provider: .spotify)
        // Title and length agree, the artist doesn't: a cover at best.
        #expect(SongMatching.score(song("Krzyż", "Someone Else", duration: 200), for: target).value == 60)
        // A minute longer: another cut.
        #expect(SongMatching.score(song("Krzyż", "Kaśka Sochacka", duration: 260), for: target).value == 50)
        // A live take of it.
        let live = SongMatching.score(song("Krzyż (Live)", "Kaśka Sochacka", duration: 201), for: target)
        #expect(live.value == 65)
        #expect(live.versionDifference == [.live])
        #expect(live.candidateVersions == [.live])
        // Another song by the same artist is a guess at most.
        #expect(SongMatching.score(song("Something Else", "Kaśka Sochacka", duration: 200), for: target).value == 30)
        // No lengths: the middle of the length points.
        #expect(SongMatching.score(song("Krzyż", "Kaśka Sochacka"), for: song("Krzyż", "Kaśka Sochacka")).value == 85)
    }

    @Test func rankIsConfidentOnlyWithoutADoubtfulRunnerUp() {
        let target = song("Krzyż", "Kaśka Sochacka", duration: 200, provider: .spotify)
        let exact = song("Krzyż", "Kaśka Sochacka", duration: 200, id: "exact")
        // The single and the album copy of the same recording (3 s apart): no doubt.
        let albumCopy = song("Krzyż", "Kaśka Sochacka", duration: 203, id: "album")
        let sure = SongMatching.rank([albumCopy, exact], for: target)
        #expect(sure.confidence == .confident)
        #expect(sure.ranked.first?.track.id == exact.id)
        // Another cut close behind: ask.
        let otherCut = song("Krzyż", "Kaśka Sochacka", duration: 205, id: "cut")
        #expect(SongMatching.rank([exact, otherCut], for: target).confidence == .unsure)
        // Only a live take: offered, not taken.
        #expect(SongMatching.rank([song("Krzyż (Live)", "Kaśka Sochacka", duration: 201)], for: target).confidence == .unsure)
        // Nothing near.
        let none = SongMatching.rank([song("Something Else", "Kaśka Sochacka", duration: 200)], for: target)
        #expect(none.confidence == .notFound)
        #expect(SongMatching.rank([], for: target).confidence == .notFound)
    }

    @Test func rankDropsUnplayableAndRepeatedCandidatesAndPutsProtectedOnesLower() {
        let target = song("Krzyż", "Kaśka Sochacka", duration: 200, provider: .spotify)
        let unplayable = song("Krzyż", "Kaśka Sochacka", duration: 200, id: "blocked", playable: false)
        let exact = song("Krzyż", "Kaśka Sochacka", duration: 200, id: "exact")
        let ranked = SongMatching.rank([unplayable, exact, exact], for: target).ranked
        #expect(ranked.map(\.track.id) == [exact.id])
        // A protected copy (plays only through a stand-in) gives way to a slightly worse free one.
        let protected = song("Krzyż", "Kaśka Sochacka", duration: 200, id: "protected", extra: [Track.protectedKey: "1"])
        let free = song("Krzyż", "Kaśka Sochacka", duration: 204, id: "free")
        #expect(protected.isProtected)
        #expect(SongMatching.rank([protected, free], for: target).ranked.first?.track.id == free.id)
    }

    @Test func queryKeepsTheSpellingAndTheVersion() {
        #expect(SongMatching.query(for: song("Don't Stop Me Now - 2011 Remaster", "Queen")) == "Don't Stop Me Now Queen")
        #expect(SongMatching.query(for: song("Get Lucky (Live at Wembley)", "Daft Punk")) == "Get Lucky live Daft Punk")
        #expect(SongMatching.query(for: song("Instrumental Piece")) == "Instrumental Piece")
    }

    @Test func soundCloudUploadsMatchByWords() {
        // "НЮША - Цунами (hardstyle edit)" by a fan is "Цунами" by Нюша, a hardstyle cut of it.
        let upload = SongMatching.Upload(song("НЮША - Цунами (hardstyle edit)", "fan uploads", duration: 150, provider: .soundcloud))
        #expect(upload.score(song("Цунами", "Нюша", duration: 190)) != nil)
        // Every word of the candidate's name must be in the upload's title.
        let upload2 = SongMatching.Upload(song("Artist - Song", "uploader", duration: 120, provider: .soundcloud))
        #expect(upload2.score(song("Other Song", "Artist", duration: 120)) == nil)
        #expect(upload2.score(song("Song", "Artist", duration: 121)) != nil)
        // The artist must be named somewhere.
        #expect(upload2.score(song("Song", "Somebody", duration: 120)) == nil)
        // A sped-up upload takes the sped-up copy over the original.
        let sped = SongMatching.Upload(song("Artist - Song (sped up)", "uploader", duration: 150, provider: .soundcloud))
        #expect(sped.versions == [.spedUp])
        let best = sped.best([song("Song", "Artist", duration: 190, id: "original"), song("Song (Sped Up)", "Artist", duration: 151, id: "sped")])
        #expect(best?.track.providerID == "sped")
    }
}
