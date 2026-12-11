import Foundation
@testable import SonglessLogic

/// A saved JSON file from `Fixtures/`.
func fixture(_ name: String) throws -> Data {
    guard let url = Bundle.module.url(forResource: name, withExtension: "json", subdirectory: "Fixtures") else {
        throw FixtureMissing(name: name)
    }
    return try Data(contentsOf: url)
}

struct FixtureMissing: Error { var name: String }

/// A song with just what matching looks at.
func song(_ title: String, _ artists: String..., duration: TimeInterval? = nil, provider: ProviderID = .youtubeMusic,
          id: String? = nil, playable: Bool = true, extra: [String: String] = [:]) -> Track {
    Track(providerID: id ?? "\(title)|\(artists.joined(separator: ","))|\(duration ?? -1)", provider: provider, title: title,
          artists: artists.map { ArtistRef(name: $0) }, duration: duration, isPlayable: playable, extra: extra)
}

/// A calendar that doesn't depend on the machine: Gregorian, UTC, weeks from Monday.
var utcCalendar: Calendar {
    var calendar = Calendar(identifier: .gregorian)
    calendar.timeZone = TimeZone(identifier: "UTC")!
    calendar.firstWeekday = 2
    return calendar
}

func utc(_ text: String) -> Date {
    ISO8601DateFormatter().date(from: text)!
}
