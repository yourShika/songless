import OpenMusicCore

extension YouTubeMusicProvider: RemembersFailures {
    /// The songs YouTube refused aren't asked for again for a while: this one is.
    public func forgetFailures(of song: Track) {
        guard song.provider == .youtubeMusic else { return }
        let resolver = streamResolver, id = song.providerID
        Task { await resolver.forgetRefusal(videoId: id) }
    }
}
