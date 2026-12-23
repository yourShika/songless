import Foundation

/// The transition editor and the music (`EditorPause` decides).
extension PlayerController {
    /// Silent for the transition editor or its preview.
    var isPausedForEditor: Bool { editorPause.isQuiet || editorPause.givesBack }

    /// The transition editor opened: the music pauses, as Pause does it.
    public func editorOpened(_ id: UUID) {
        if editorPause.opened(id, plays: isPlaying, inGroup: isInSync) { pauseNow() }
    }

    /// It closed: the music it paused plays on from where it was.
    public func editorClosed(_ id: UUID) {
        if editorPause.editor == id, editorPause.isPreviewing { endsPreview?() }
        guard editorPause.closed(id), current != nil, state != .ended, state != .idle else { return }
        // A call has the sound: it plays on after that.
        if playsAfterInterruption?() == true { return }
        resumeNow()
    }

    /// What starts in this turn was chosen before the editor opened, and its songs are here only now: it is made ready, and
    /// plays when the editor closes.
    public func picksWaitForEditor() {
        guard editorPause.isQuiet, !waitsForEditor else { return }
        waitsForEditor = true
        Task { waitsForEditor = false }
    }

    public func previewAsked() { editorPause.previewAsked() }

    /// The editor's preview is about to be heard.
    public func previewStarts() {
        if editorPause.previewStarts(plays: isPlaying, inGroup: isInSync) { pauseNow() }
    }

    public func previewEnded() {
        if editorPause.previewEnded(inGroup: isInSync) { resumeNow() }
    }

    /// Before the music plays because somebody wants it to.
    func musicWanted() {
        if editorPause.musicPlays() { endsPreview?() }
    }

    func musicUnwanted() {
        if editorPause.musicPaused() { endsPreview?() }
    }
}
