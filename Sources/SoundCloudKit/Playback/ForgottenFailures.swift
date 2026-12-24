import OpenMusicCore

extension SoundCloudProvider: RemembersFailures {
    /// Also the copy it had of another service's song.
    public func forgetFailures(of song: Track) {
        SoundCloudStandIn.forget(song.chosenID)
        if song.provider == .soundcloud { SoundCloudUnavailable.forget(song.providerID) }
    }
}
