import Foundation

/// The music while the transition editor is open: who paused it, and whether it plays on when the editor closes. Only the
/// decisions; `PlayerController` tells what happens and carries them out (OpenMusicCore/Playback/PlayerEditing.swift).
///
/// - The editor opens: what plays here is paused, and only its preview is heard. It closes: the music plays on, if the
///   editor paused it.
/// - What the listener does with the player meanwhile wins. Play, or another song: a preview ends, and the music plays.
///   Pause: it stays paused after closing. Music they started on another device meanwhile isn't cut off by this one's.
/// - Nothing else starts it in between. A call that ends, the car that connects, a song chosen before that has loaded: they
///   only mean that it plays afterwards.
/// - In a group a pause would stop the music for everybody: there it is paused for the preview alone.
public struct EditorPause: Equatable, Sendable {
    public init() {}

    /// The editor that is open.
    public private(set) var editor: UUID?
    /// Nothing starts by itself now.
    public private(set) var isQuiet = false
    /// Paused for the editor (or its preview): plays on afterwards.
    public private(set) var givesBack = false
    /// A preview plays, or its songs are being fetched.
    public private(set) var isPreviewing = false
    /// Another device played already when the editor opened.
    private var playedElsewhere = false

    /// True: pause the music. `plays`: it plays, or loads to play. `elsewhere`: another device plays. The same editor may say
    /// so more than once.
    public mutating func opened(_ id: UUID, plays: Bool, inGroup: Bool, elsewhere: Bool = false) -> Bool {
        let isNew = editor != id
        editor = id
        guard isNew, !inGroup else { return false }
        isQuiet = true
        playedElsewhere = elsewhere
        if plays { givesBack = true }
        return plays
    }

    /// True: the music plays on. An editor another one took the place of has nothing to say any more. `elsewhere`: another
    /// device plays; since the editor opened, then the listener went on with the music there.
    public mutating func closed(_ id: UUID, elsewhere: Bool = false) -> Bool {
        guard editor == id else { return false }
        let plays = givesBack && (playedElsewhere || !elsewhere)
        self = EditorPause()
        return plays
    }

    /// A preview was asked for; the music is paused only when its songs are there.
    public mutating func previewAsked() { isPreviewing = true }

    /// The preview is heard from now on. True: pause the music (the listener played it while the editor was open, or it
    /// plays in a group).
    public mutating func previewStarts(plays: Bool, inGroup: Bool) -> Bool {
        isPreviewing = true
        if !inGroup, editor != nil { isQuiet = true }
        if plays { givesBack = true }
        return plays
    }

    /// The preview ended, was stopped or failed. True: the music plays on, which it does only in a group.
    public mutating func previewEnded(inGroup: Bool) -> Bool {
        isPreviewing = false
        guard inGroup, givesBack else { return false }
        givesBack = false
        return true
    }

    /// The listener pressed Play or chose another song (also from the Lock Screen or another device), or the group's music
    /// comes now. True: the preview has to end.
    public mutating func musicPlays() -> Bool {
        isQuiet = false
        playedElsewhere = false
        return musicPaused()
    }

    /// The listener paused, the sleep timer did, or the headphones are gone. True: the preview has to end.
    public mutating func musicPaused() -> Bool {
        givesBack = false
        defer { isPreviewing = false }
        return isPreviewing
    }

    /// What had paused the music by itself is over (a call), or a song chosen before is here: it would play now. True: not
    /// while the editor is open, but after it.
    public mutating func wouldGoOn() -> Bool {
        guard isQuiet else { return false }
        givesBack = true
        return true
    }
}
