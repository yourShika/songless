import Foundation

/// Gapless Albums (Settings › Transitions): songs of one album run on into each other without a crossfade or Flow, as
/// the record was made (live albums, DJ mixes). `CrossfadeStyle.keepsTogether` asks it when the setting is on. The same
/// as `CrossfadeStyle.KeepsTogether` in the Windows and Android apps.
public enum GaplessAlbum {
    /// The two run on into each other: an album that plays in its order (`inOrder`), or two songs that follow each other
    /// on it. Two songs of one album that met in a mix or a shuffled queue are two songs like any others. Never Repeat
    /// One's song followed by itself (`repeating`): it goes into its own start with the transition, as into a next song.
    /// The same song queued twice in a row is two songs of the album like any others. From the album's end back to its front
    /// (one started further down, Repeat All) nothing runs on: that is a lower number on the same disc, or an earlier disc.
    public static func keepsTogether(_ current: Track, _ next: Track, inOrder: Bool, repeating: Bool) -> Bool {
        guard !repeating, let album = current.album?.id, album == next.album?.id, current.provider == next.provider else { return false }
        return inOrder ? !goesBack(current, next) : current.trackNumber.map { next.trackNumber == $0 + 1 } ?? false
    }

    /// Without numbers nobody knows.
    private static func goesBack(_ current: Track, _ next: Track) -> Bool {
        if let disc = Self.disc(of: current), let other = Self.disc(of: next), disc != other { return other < disc }
        guard let number = current.trackNumber, let other = next.trackNumber else { return false }
        return other < number
    }

    /// Only Spotify tells it.
    private static func disc(of track: Track) -> Int? { track.extra["disc"].flatMap { Int($0) } }
}
