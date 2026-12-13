import Foundation
import OpenMusicCore

/// What Songless may do by itself now (`OwnLoads`, in SonglessLogic). Views and `withObservationTracking` follow it.
extension AppModel {
    /// Something private is on, here or on a device that plays in sync: the same as `SharedRecordStore.isPrivate`.
    var isPrivateNow: Bool { privateSession.isOn || hub?.sync.isPrivate == true || player.isPrivate }

    var ownLoads: OwnLoads {
        OwnLoads(isOnline: downloads.isOnline, isPrivate: privateSession.isOn, isGroupPrivate: !privateSession.isOn && isPrivateNow,
                 savesPower: savesPower, isMetered: downloads.isMetered)
    }

    func installOwnLoads() {
        NotificationCenter.default.addObserver(forName: .NSProcessInfoPowerStateDidChange, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.savesPower = ProcessInfo.processInfo.isLowPowerModeEnabled }
        }
    }
}
