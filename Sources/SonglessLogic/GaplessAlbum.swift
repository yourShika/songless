import Foundation

/// Gapless Albums (Settings › Transitions): songs of one album run on into each other without a crossfade or Flow, as
/// the record was made (live albums, DJ mixes). `CrossfadeStyle.keepsTogether` asks it when the setting is on. The same
/// as `CrossfadeStyle.KeepsTogether` in the Windows and Android apps.
public enum GaplessAlbum {
    /// The two run on into each other: an album that plays in its order (`inOrder`), or two songs that follow each other
    /// on it. Two songs of one album that met in a mix or a shuffled queue are two songs like any others. Never Repeat
    /// One's song followed by itself (`repeating`): it goes into its own start with the transition, as into a next song.
    /// The same song queued twice in a row is two songs of the album like any others.
    public static func keepsTogether(_ current: Track, _ next: Track, inOrder: Bool, repeating: Bool) -> Bool {
        guard !repeating, let album = current.album?.id, album == next.album?.id, current.provider == next.provider else { return false }
        return inOrder || current.trackNumber.map { next.trackNumber == $0 + 1 } ?? false
    }
}
