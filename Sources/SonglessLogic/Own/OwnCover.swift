import Foundation

/// The cover of a song from the listener's own files: an address only this device's picture loader can answer. It is always
/// the song's first one, the match's web pictures stand behind it (docs/own-files.md, "The song").
/// Port: windows/src/OpenMusic.Core/Library/Own/OwnCover.cs; both run Fixtures/own-files.json.
public enum OwnCover {
    public static let scheme = "songless-own"

    /// `songless-own://cover/<the song's id there>`.
    public static func address(_ providerID: String) -> URL? { URL(string: "\(scheme)://cover/\(providerID)") }

    /// The song (`Track.providerID`) an address belongs to; nil for any other address.
    public static func song(of address: URL?) -> String? {
        guard let address, address.scheme == scheme, address.host == "cover" else { return nil }
        let id = address.lastPathComponent
        return id.isEmpty || id == "/" ? nil : id
    }

    /// The pictures of an own song: its own address, then those of `web` that lead to the web.
    static func artwork(_ providerID: String, web: [ArtworkImage]) -> Artwork {
        Artwork(images: (address(providerID).map { [ArtworkImage(url: $0)] } ?? []) + web.filter { isWeb($0.url) })
    }

    /// A song that came from another device or a file: an own one gets its address back in front, which never travels. Every
    /// other song stays as it is. Each place that takes songs in calls this.
    public static func received(_ track: Track) -> Track {
        guard track.provider == .local else { return track }
        var track = track
        track.artwork = artwork(track.providerID, web: track.artwork?.images ?? [])
        return track
    }

    static func isWeb(_ url: URL) -> Bool { ["http", "https"].contains(url.scheme?.lowercased()) }
}
