import Foundation
import Testing
@testable import SonglessLogic

/// songless:// links and what was asked to hear: the same cases as Windows (SonglessCommandTests.cs, MusicRequestTests.cs).
@Suite struct SonglessCommandTests {
    private struct Commands: Decodable {
        struct Case: Decodable { var link: String; var `is`: String? }
        var commands: [Case]
        var help: [[[String]]]
    }

    private struct Requests: Decodable {
        struct Case: Decodable { var text: String; var spoken: Bool?; var kind: String?; var name: String?; var by: String? }
        struct Candidate: Decodable { var kind: String; var title: String; var artists: String?; var top: Bool?; var own: Bool? }
        struct Pick: Decodable { var name: String; var text: String; var of: [Candidate]; var best: Int? }
        var requests: [Case]
        var picks: [Pick]
    }

    private func commands() throws -> Commands { try JSONDecoder().decode(Commands.self, from: fixture("songless-commands")) }
    private func requests() throws -> Requests { try JSONDecoder().decode(Requests.self, from: fixture("music-requests")) }

    /// A command as the fixture writes it.
    private func text(_ command: SonglessCommand?) -> String? {
        func plain(_ value: Double) -> String { value == value.rounded() ? String(Int(value)) : String(value) }
        guard let command else { return nil }
        return switch command {
        case .control(let action): "control \(action.rawValue)"
        case .like: "like"
        case .playlist(let name, let shuffle): "playlist '\(name)'" + (shuffle ? " shuffle" : "")
        case .open: "open"
        case .sleep(.minutes(let m)): "sleep \(plain(m))"
        case .sleep(.endOfSong): "sleep song"
        case .sleep(.off): "sleep off"
        case .sleep(.lastLength): "sleep last"
        case .liked(let shuffle): "liked" + (shuffle ? " shuffle" : "")
        case .downloads(let shuffle): "downloads" + (shuffle ? " shuffle" : "")
        case .yourMix(let shuffle): "yourmix" + (shuffle ? " shuffle" : "")
        case .continueListening: "continue"
        case .radio: "radio"
        case .shuffle(let mode): "shuffle \(mode.rawValue)"
        case .repeating(let mode): "repeat \(mode.rawValue)"
        case .flow(let on): "flow \(on.rawValue)"
        case .privateSession(let on, let hours): "private \(on.rawValue)" + (hours.map { " " + plain($0) } ?? "")
        case .mix(let name, let service, let shuffle): "mix '\(name)'" + (service.map { " " + $0.rawValue } ?? "") + (shuffle ? " shuffle" : "")
        case .search(let words): "search '\(words)'"
        case .playSearch(let words): "play '\(words)'"
        case .autoMode: "auto"
        }
    }

    @Test func linksParse() throws {
        for item in try commands().commands {
            let link = try #require(URL(string: item.link))
            #expect(text(SonglessCommand.parse(link)) == item.is, "\(item.link)")
        }
    }

    @Test func theHelpPageListsWorkingLinks() throws {
        #expect(SonglessCommand.help.map { $0.map { [$0.link, $0.what] } } == (try commands().help))
        for item in SonglessCommand.help.joined() where !item.link.hasSuffix("url=") {
            #expect(SonglessCommand.parse(try #require(URL(string: item.link))) != nil, "\(item.link)")
        }
    }

    @Test func namesMatchExactlyFirst() {
        let titles = ["Road Trip Classics", "Road Trip", "Chill"]
        #expect(SonglessCommand.match("road trip", in: titles) == 1)
        #expect(SonglessCommand.match("classics", in: titles) == 0)
        #expect(SonglessCommand.match("Gym", in: titles) == nil)
        #expect(SonglessCommand.match("", in: titles) == nil)
    }

    @Test func requestsAreTakenApart() throws {
        for item in try requests().requests {
            let request = MusicRequest(item.text, spoken: item.spoken ?? false)
            #expect(request?.kind.rawValue == item.kind, "\(item.text)")
            #expect(request?.name == item.name, "\(item.text)")
            #expect(request?.by == item.by, "\(item.text)")
        }
    }

    @Test func theBestMatchPlays() throws {
        for pick in try requests().picks {
            let request = try #require(MusicRequest(pick.text))
            let candidates = pick.of.map {
                MusicRequest.Candidate(kind: MusicRequest.Kind(rawValue: $0.kind)!, title: $0.title, artists: $0.artists ?? "", isTop: $0.top ?? false, isOwn: $0.own ?? false)
            }
            #expect(request.best(of: candidates) == pick.best, "\(pick.name)")
        }
    }

    /// The iPhone's widget and Control Center buttons wait for a song to sound only when the command starts one.
    @Test func buttonsWaitOnlyForMusicTheyStart() throws {
        func starts(_ link: String, wasPlaying: Bool = false) throws -> Bool {
            try #require(SonglessCommand.parse(URL(string: link)!)).startsMusic(wasPlaying: wasPlaying)
        }
        #expect(try starts("songless://toggle"))
        #expect(try !starts("songless://toggle", wasPlaying: true))
        #expect(try starts("songless://next", wasPlaying: true))
        #expect(try starts("songless://previous"))
        #expect(try !starts("songless://pause", wasPlaying: true))
        #expect(try starts("songless://yourmix"))
        #expect(try starts("songless://continue"))
        #expect(try starts("songless://liked?shuffle=1"))
        #expect(try !starts("songless://like", wasPlaying: true))
        #expect(try !starts("songless://sleep"))
        #expect(try !starts("songless://shuffle?on=1"))
    }
}
