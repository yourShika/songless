import Foundation
import Observation
import OpenMusicCore
import SonglessHubKit
import UIKit

/// What another device plays, on this iPhone's lock screen and in Control Center as if it played here: cover, place, play and
/// pause, next, previous and seeking, all sent to that device (`LockScreenRemote`). Begins while Songless is open; iOS lets
/// no app begin in the background. The silence behind it: `AudioSessionController.setElsewhere`.
@MainActor
final class RemoteLockScreen {
    /// UserDefaults: on until it's turned off.
    nonisolated static let key = "hub.lockScreen"
    private static var isOn: Bool { UserDefaults.standard.object(forKey: key) as? Bool ?? true }

    private weak var hub: HubSession?
    private weak var model: AppModel?
    /// The device on the lock screen.
    private var device: String?
    private var position = RemotePosition()
    private var song = ""
    private var leaving: Task<Void, Never>?
    /// Buttons being sent: until the device answered, what it says is from before.
    private var running = 0
    private var wasAwake = false
    private var lastCommand: Task<Void, Never>?
    /// iOS's time for them, when the app was asleep.
    private var background = UIBackgroundTaskIdentifier.invalid

    /// The connection stays up in the background for it.
    var keepsAwake: Bool { running > 0 || model?.playback.audioSession.playsForElsewhere == true }

    func start(_ hub: HubSession, model: AppModel) {
        (self.hub, self.model) = (hub, model)
        model.playback.nowPlaying.onElsewhereCommand = { [weak self] in self?.run($0) }
        model.playback.audioSession.onElsewhereChange = { [weak self] in self?.refresh() }
        watch()
    }

    /// Follows everything `refresh` looks at.
    private func watch() {
        withObservationTracking {
            refresh()
        } onChange: { [weak self] in
            Task { @MainActor in self?.watch() }
        }
    }

    /// Songless came to the front, where it may begin.
    func cameToFront() {
        model?.playback.audioSession.elsewhereMayStart()
        refresh()
    }

    func refresh() {
        guard let hub, let model else { return }
        defer { awakeMayHaveChanged() }
        let session = model.playback.audioSession, remote = hub.remote
        let shown = remote?.device.id ?? device
        let isReachable = hub.isConnected && shown.flatMap { hub.client?.device($0)?.online } == true
        // In the car, the car plays this iPhone.
        let playsHere = model.player.isPlaying || hub.sync.isActive || model.autoMode.current == AutoMode.carPlay
        // It goes on after the call; until then the hub may be gone, and that says nothing.
        if session.elsewhereIsInterrupted, Self.isOn, !playsHere {
            leaving?.cancel()
            leaving = nil
            return
        }
        let show = LockScreenRemote.show(isOn: Self.isOn, playsHere: playsHere, plays: remote?.plays,
                                         isShown: device != nil && device == shown, isReachable: isReachable,
                                         isAwake: session.playsForElsewhere || hub.isConnected || !hub.isInBackground)
        if show != .staysAWhile {
            leaving?.cancel()
            leaving = nil
        }
        switch show {
        case .off:
            end()
        case .stays:
            break
        case .staysAWhile:
            guard leaving == nil else { return }
            leaving = Task { [weak self] in
                try? await Task.sleep(for: .seconds(LockScreenRemote.patience))
                if !Task.isCancelled { self?.end() }
            }
        case .playing, .paused:
            guard let remote, let track = Track(hub: remote.track) else { return end() }
            // A button's own answer comes after this.
            if running == 0 { session.setElsewhere(show == .playing ? .playing : .paused) }
            // Another app plays on this iPhone: the lock screen is its.
            guard session.showsElsewhere else { return end() }
            device = remote.device.id
            if song != track.id {
                song = track.id
                position.forget()
            }
            let rate = remote.state.rate ?? 1
            let place = position.time(reported: hub.livePosition(remote), isPlaying: remote.state.isPlaying, rate: rate)
            tell(NowPlayingCenter.Elsewhere(track: track, device: remote.device.name, isPlaying: remote.plays, rate: rate, position: place))
        }
    }

    /// Only then: every call has a hub that doesn't answer tried again at once.
    private func awakeMayHaveChanged() {
        guard keepsAwake != wasAwake else { return }
        wasAwake = keepsAwake
        hub?.updateConnection()
    }

    /// Nothing is published for a place that only moved on.
    private func tell(_ now: NowPlayingCenter.Elsewhere) {
        let center = model?.playback.nowPlaying
        if let before = center?.elsewhere, before.track == now.track, before.device == now.device, before.isPlaying == now.isPlaying,
           before.rate == now.rate, abs(before.elapsed(at: now.date) - now.position) < 0.5 { return }
        center?.elsewhere = now
    }

    private func end() {
        leaving?.cancel()
        leaving = nil
        guard let model else { return }
        // Also when nothing is shown: a device that plays was asked for, and another app had the sound.
        model.playback.audioSession.setElsewhere(.off)
        guard device != nil else { return }
        device = nil
        model.playback.nowPlaying.elsewhere = nil
    }

    // MARK: Buttons

    private func run(_ command: NowPlayingCenter.TransportCommand) {
        guard let device else { return }
        running += 1
        // At once, while iOS still takes it: the app may have been asleep.
        if command == .play || command == .toggle {
            model?.playback.audioSession.elsewhereMayStart()
            model?.playback.audioSession.setElsewhere(.playing, byButton: true)
        }
        if background == .invalid {
            background = UIApplication.shared.beginBackgroundTask(withName: "Songless lock screen") { [weak self] in
                MainActor.assumeIsolated { self?.endBackground() }
            }
        }
        wasAwake = true
        hub?.updateConnection()
        let until = ContinuousClock.now + .seconds(10)
        let before = lastCommand
        lastCommand = Task { [weak self] in
            // One after the other, as they were pressed.
            await before?.value
            // The one before got no answer for long: a button pressed back then would only surprise now.
            if ContinuousClock.now < until + .seconds(5) { await self?.send(command, to: device, until: until) }
            guard let self else { return }
            running -= 1
            refresh()
            if running == 0 { endBackground() }
        }
    }

    private func endBackground() {
        guard background != .invalid else { return }
        UIApplication.shared.endBackgroundTask(background)
        background = .invalid
    }

    private func send(_ command: NowPlayingCenter.TransportCommand, to device: String, until: ContinuousClock.Instant) async {
        guard let hub, let model else { return }
        await wait(until) { hub.isConnected }
        let state = hub.client?.states[device]
        let target = LockScreenRemote.target(
            isConnected: hub.isConnected, isControlled: hub.remote?.device.id == device,
            goesOnHere: SessionFollows.isOn && state.map { !$0.isPlaying && hub.isHere($0) } ?? false,
            hasSong: hub.client?.device(device)?.online == true && state?.track != nil)
        switch target {
        case .nowhere:
            diag("hub", "a button on the lock screen: the device can't be reached")
        case .here:
            model.playback.nowPlaying.runHere(command)
        case .there:
            let plays = hub.plays(device)
            let asked: HubCommand = switch command {
            case .play: .play
            case .pause: .pause
            case .toggle: plays ? .pause : .play
            case .next: .next
            case .previous: .previous
            case .seek(let time): .seek(Int64(max(0, time) * 1000))
            }
            if case .seek(let time) = command {
                position.ask(time)
                refresh()
            }
            hub.selectedRemote = device
            guard await hub.ask(device, asked), asked.kind == HubCommandKind.play || asked.kind == HubCommandKind.pause else { return }
            // What it plays now comes a moment after the answer.
            await wait(.now + .seconds(3)) { hub.plays(device) == (asked.kind == HubCommandKind.play) }
        }
    }

    private func wait(_ until: ContinuousClock.Instant, for done: () -> Bool) async {
        while !done(), ContinuousClock.now < until { try? await Task.sleep(for: .milliseconds(100)) }
    }
}
