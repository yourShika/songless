import Foundation

/// The transition editor and the music (`EditorPause` decides).
extension PlayerController {
    /// The transition editor opened: the music pauses, as Pause does it.
    public func editorOpened(_ id: UUID) {
        if editorPause.opened(id, plays: isAboutToPlay, inGroup: isInSync, elsewhere: anotherDevicePlays?() == true) { pauseNow() }
    }

    /// It closed: the music it paused plays on from where it was.
    public func editorClosed(_ id: UUID) {
        if editorPause.editor == id, editorPause.isPreviewing { endsPreview?() }
        guard editorPause.closed(id, elsewhere: anotherDevicePlays?() == true), current != nil, state != .ended, state != .idle else { return }
        // A call has the sound: it plays on after that.
        if playsAfterInterruption?() == true { return }
        resumeNow()
    }

    /// What starts in this turn was chosen before the editor opened, and its songs are here only now (or a party's guest
    /// wished for it): it is made ready, and plays when the editor closes.
    public func picksWaitForEditor() {
        guard editorPause.isQuiet, !waitsForEditor else { return }
        waitsForEditor = true
        Task { waitsForEditor = false }
    }

    public func previewAsked() { editorPause.previewAsked() }

    /// The editor's preview is about to be heard.
    public func previewStarts() {
        if editorPause.previewStarts(plays: isAboutToPlay, inGroup: isInSync) { pauseNow() }
    }

    public func previewEnded() {
        guard editorPause.previewEnded(inGroup: isInSync) else { return }
        resumeNow()
        // A call silenced it: the others play on, and this device comes back in after the call.
        if playsAfterInterruption?() == true { staysOut() }
    }

    /// The headphones are gone: neither the music, nor the editor's preview, nor the music after it comes out of the speaker.
    func outputLost() {
        // (With the editor open also when iOS had silenced the preview first, and a group's music is on its way back.)
        guard isPlaying || editorPause.editor != nil else { return }
        // Only this device stops: what the preview had paused for the whole group goes on for the others.
        if isInSync, editorPause.givesBack { endsPreview?() }
        pauseHere()
    }

    /// Before the music plays because somebody wants it to.
    func musicWanted() {
        if editorPause.musicPlays() { endsPreview?() }
    }

    func musicUnwanted() {
        if editorPause.musicPaused() { endsPreview?() }
    }
}
