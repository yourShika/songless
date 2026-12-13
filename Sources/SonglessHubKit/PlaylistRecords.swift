import SonglessLogic

// What Songless keeps about its own playlists beside the playlist itself (collections `rule` and `link`); an older
// version, which doesn't know them, has a normal playlist. The ids are the playlists', `PlaylistRef.mix(_:).id` without
// "mix:". C# twins: SmartRules.Shared and PlaylistLink.Shared.

extension SharedSpec where Value == SmartRules {
    /// The rules of the smart playlists.
    public static var rule: SharedSpec<SmartRules> { SharedSpec("rule", cap: 500, whenFull: .refuse) }
}

extension SharedSpec where Value == PlaylistLink {
    /// The playlists that follow one on a service. Each holds the ids of all its songs.
    public static var link: SharedSpec<PlaylistLink> { SharedSpec("link", cap: 200, whenFull: .refuse) }
}
