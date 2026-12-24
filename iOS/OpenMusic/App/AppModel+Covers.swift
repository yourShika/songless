import SwiftUI

/// The sheets and full-screen views over the pages. Only one can be in front, and one asked for over another never
/// shows: whatever comes by itself or from outside (Auto Mode, a file, a link, What's New) asks here first.
extension AppModel {
    /// The listener is in the middle of something there: it is waited for, not closed.
    var isCoverInUse: Bool {
        firstRun != nil || signInProvider != nil || convertRequest != nil || mixPrompt != nil || mixEdit != nil
            || addSongsTo != nil || lists.sheet != nil || songSelection != nil || partialQuestion != nil || ownRemoval != nil || own.question != nil || !fileProblems.isEmpty
            || (transfer.sheet != nil && transfer.holdsWork) || ToastHosts.shared.isInUse
    }

    /// Something is open that can simply go.
    var isCovered: Bool {
        isNowPlayingPresented || isSettingsPresented || whatsNew != nil || autoMode.isPresented || isStreamInfoPresented
            || cardTrack != nil || linksItem != nil || ownMatching != nil || (transfer.sheet != nil && !transfer.holdsWork)
    }

    /// Closes what can go. True when there was something: what comes next waits until it has really gone.
    @discardableResult
    func closeCovers() -> Bool {
        guard isCovered else { return false }
        isNowPlayingPresented = false
        isSettingsPresented = false
        whatsNew = nil
        // They would come up again on the page under Now Playing.
        isStreamInfoPresented = false
        cardTrack = nil
        linksItem = nil
        ownMatching = nil
        if !transfer.holdsWork { transfer.sheet = nil }
        leaveAutoMode()
        return true
    }

    /// Auto Mode goes because of something the listener did, so it doesn't come straight back.
    func leaveAutoMode() {
        guard autoMode.isPresented else { return }
        autoMode.changedByHand()
        autoMode.isPresented = false
    }

    /// Returns once nothing is in front any more: what can go is closed, the rest (and what `alsoWaitingFor` says) is
    /// waited for. Check for cancellation afterwards.
    func clearTheWay(alsoWaitingFor isBusy: () -> Bool = { false }) async {
        var isLeaving = false
        while !Task.isCancelled {
            if isCoverInUse || isBusy() {
                isLeaving = true
                try? await Task.sleep(for: .milliseconds(500))
            } else if closeCovers() || isLeaving {
                isLeaving = false
                try? await Task.sleep(for: .milliseconds(700))
            } else {
                return
            }
        }
    }
}
