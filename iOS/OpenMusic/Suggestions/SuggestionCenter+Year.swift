import Foundation
import OpenMusicCore

/// The mix of the year: in December, the songs played most this year on every service (`YearMix`). Put together here from
/// the plays, once a day, without asking a service. Windows: SuggestionCenter.Year.cs.
extension SuggestionCenter {
    /// What the year's mix was made of.
    struct YearSource: Equatable {
        let day: String
        let services: Set<ProviderID>
        let blocks: Int
    }

    /// This year's mix in December; nil in the other months, and with too little heard.
    var ofYear: DayMix? { madeOfYear.flatMap { $0.year == YearMix.year() ? $0 : nil } }

    /// Makes the year's mix when a new day began, or other services or songs may be in it.
    func lookAtYearMix() async {
        guard let model, !isMakingOfYear else { return }
        guard let year = YearMix.year() else {
            // The new year began while the app is open: it leaves Home.
            if madeOfYear != nil { (madeOfYear, ofYearSource) = (nil, nil) }
            return
        }
        let blocks = blocks
        let source = YearSource(day: DailyMix.day(Date()), services: shownServices.union([.local]), blocks: blocked.version)
        guard ofYearSource != source else { return }
        isMakingOfYear = true
        defer { isMakingOfYear = false }
        let songs = await Self.songs(plays(model), of: year, services: source.services, blocks: blocks)
        madeOfYear = songs.isEmpty ? nil : DayMix(day: String(year), tracks: songs, fresh: [], year: year)
        // Too little so far: looked at again in a quarter of an hour.
        ofYearSource = songs.isEmpty ? nil : source
    }

    @concurrent private nonisolated static func songs(_ plays: [PlayRecord], of year: Int, services: Set<ProviderID>, blocks: SuggestionBlocks) async -> [Track] {
        YearMix.songs(plays, year: year, services: services, blocks: blocks)
    }

    /// The playlist kept of this year's mix before, also on another day.
    func kept(_ mix: DayMix) -> UUID? {
        guard mix.year != nil, let first = mix.tracks.first?.chosen.id else { return nil }
        return model?.mixes.mixes.first { $0.title == mix.title && $0.tracks.first?.id == first }?.id
    }

    /// "50 songs · Your most played songs of the year, from every service."
    static func yearText(_ mix: DayMix) -> String {
        String(localized: "\(mix.tracks.count) songs", bundle: .app) + " · " + String(localized: "Your most played songs of the year, from every service.", bundle: .app)
    }
}
