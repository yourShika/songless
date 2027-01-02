import Foundation
import Testing
@testable import SonglessLogic

@Suite struct LockScreenRemoteTests {
    private func show(isOn: Bool = true, playsHere: Bool = false, plays: Bool? = nil, isShown: Bool = false, isReachable: Bool = true,
                      isAwake: Bool = false) -> LockScreenRemote.Show {
        LockScreenRemote.show(isOn: isOn, playsHere: playsHere, plays: plays, isShown: isShown, isReachable: isReachable, isAwake: isAwake)
    }

    @Test func aDeviceThatPlaysIsShown() {
        #expect(show(plays: true) == .playing)
        #expect(show(plays: true, isShown: true, isAwake: true) == .playing)
        #expect(show(isOn: false, plays: true, isShown: true) == .off)
        #expect(show(playsHere: true, plays: true, isShown: true) == .off)
    }

    @Test func pausedItStaysButDoesntBegin() {
        #expect(show(plays: false, isShown: true) == .paused)
        #expect(show(plays: false) == .off)
        // Nothing loaded there any more, or it goes on here.
        #expect(show(isShown: true, isAwake: true) == .off)
    }

    @Test func outOfReach() {
        // The network is gone while it played, and while the app slept with the song paused.
        #expect(show(isShown: true, isReachable: false, isAwake: true) == .staysAWhile)
        #expect(show(isShown: true, isReachable: false) == .stays)
        #expect(show(plays: true, isReachable: false) == .off)
    }

    @Test func aButtonMeansTheDeviceShown() {
        func target(_ connected: Bool, controlled: Bool = false, here: Bool = false, song: Bool = false) -> LockScreenRemote.Target {
            LockScreenRemote.target(isConnected: connected, isControlled: controlled, goesOnHere: here, hasSong: song)
        }
        #expect(target(true, controlled: true, song: true) == .there)
        #expect(target(true, controlled: true, here: true, song: true) == .there)
        #expect(target(true, here: true, song: true) == .here)
        #expect(target(true, song: true) == .there)
        #expect(target(true) == .nowhere)
        // Never a song of this iPhone's own instead.
        #expect(target(false, controlled: true, here: true, song: true) == .nowhere)
    }
}

/// The hub is there as soon as the app is: one service that doesn't answer kept every other device away, until the sign-in
/// checks were through. The app isn't built on Linux, so the order is read from its source.
@Suite struct LaunchOrderTests {
    @Test func theHubDoesntWaitForTheSignInChecks() throws {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("iOS/OpenMusic/App/AppModel.swift")
        let text = try String(contentsOf: file, encoding: .utf8)
        let launch = try #require(text.range(of: "func launch() async {")).upperBound
        let saved = try #require(text.range(of: "await resumeSessions()", range: launch..<text.endIndex))
        let hub = try #require(text.range(of: "startHub()", range: launch..<text.endIndex))
        let checks = try #require(text.range(of: ".restoreSession()", range: launch..<text.endIndex))
        #expect(saved.upperBound < hub.lowerBound)
        #expect(hub.upperBound < checks.lowerBound)
    }
}
