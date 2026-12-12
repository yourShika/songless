import OpenMusicCore
import SwiftUI

/// Don't Suggest Again for a song or an artist, with Undo in the toast; Suggest Again takes it back (Settings › Suggestions
/// has the whole list). Windows: MediaMenus.Suggest.cs.
struct BlockButton: View {
    enum What {
        case song(Track)
        case artist(String)

        var name: String {
            switch self {
            case .song(let track): track.displayTitle
            case .artist(let name): name
            }
        }
    }

    let what: What
    @Environment(AppModel.self) private var model

    var body: some View {
        let suggestions = model.suggestions
        if isBlocked {
            Button("Suggest Again", systemImage: "checkmark.circle") {
                switch what {
                case .song(let track): suggestions.unblock(track)
                case .artist(let name): suggestions.unblock(artist: name)
                }
                model.show(.init(text: String(localized: "“\(what.name)” can be suggested again", bundle: .app)))
            }
        } else {
            Button("Don't Suggest Again", systemImage: "hand.thumbsdown") { block() }
        }
    }

    private var isBlocked: Bool {
        switch what {
        case .song(let track): model.suggestions.isBlocked(track)
        case .artist(let name): model.suggestions.isBlocked(artist: name)
        }
    }

    private func block() {
        let suggestions = model.suggestions
        let blocked = switch what {
        case .song(let track): suggestions.block(track)
        case .artist(let name): suggestions.block(artist: name)
        }
        guard let blocked else {
            return model.show(.init(text: String(localized: "The list of what isn't suggested is full. Take something off it in Settings › Suggestions.", bundle: .app),
                                    symbol: "exclamationmark.triangle.fill"), seconds: 5)
        }
        model.show(.init(text: String(localized: "“\(what.name)” won't be suggested again", bundle: .app), symbol: "hand.thumbsdown.fill",
                         undo: { suggestions.unblock(blocked) }))
    }
}
