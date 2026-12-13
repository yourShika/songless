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
        if isBlocked {
            Button("Suggest Again", systemImage: "checkmark.circle") { model.suggestAgain(what) }
        } else {
            Button("Don't Suggest Again", systemImage: "hand.thumbsdown") { model.dontSuggestAgain(what) }
        }
    }

    private var isBlocked: Bool {
        switch what {
        case .song(let track): model.suggestions.isBlocked(track)
        case .artist(let name): model.suggestions.isBlocked(artist: name)
        }
    }
}

extension AppModel {
    func suggestAgain(_ what: BlockButton.What) {
        switch what {
        case .song(let track): suggestions.unblock(track)
        case .artist(let name): suggestions.unblock(artist: name)
        }
        show(.init(text: String(localized: "“\(what.name)” can be suggested again", bundle: .app)))
    }

    func dontSuggestAgain(_ what: BlockButton.What) {
        let suggestions = suggestions
        let blocked = switch what {
        case .song(let track): suggestions.block(track)
        case .artist(let name): suggestions.block(artist: name)
        }
        guard let blocked else {
            return show(.init(text: String(localized: "The list of what isn't suggested is full. Take something off it in Settings › Suggestions.", bundle: .app),
                              symbol: "exclamationmark.triangle.fill"), seconds: 5)
        }
        show(.init(text: String(localized: "“\(what.name)” won't be suggested again", bundle: .app), symbol: "hand.thumbsdown.fill",
                   undo: { suggestions.unblock(blocked) }))
    }

    /// Don't Suggest Again on the lock screen and in Control Center, beside Love and only where that is: a button of this
    /// kind can take the place of Previous there. Lit when the playing song is on the list; pressed again it takes it off.
    /// Runs with Love's (`syncLikeCommand`) and when the list changes.
    func syncBlockCommand() {
        let center = playback.nowPlaying
        if center.onLike == nil {
            if center.onDislike != nil { center.onDislike = nil }
        } else if center.onDislike == nil {
            center.onDislike = { [weak self] track in
                guard let self else { return }
                if suggestions.isBlocked(track) { suggestAgain(.song(track)) } else { dontSuggestAgain(.song(track)) }
            }
        }
        let blocked = center.onDislike != nil && player.current.map(suggestions.isBlocked) ?? false
        if center.isCurrentTrackBlocked != blocked { center.isCurrentTrackBlocked = blocked }
    }
}
