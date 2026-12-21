import Foundation
import OpenMusicCore

/// Lets a loop that follows the player sleep until the player changes (another song, play or pause), or a while has
/// passed: paused, nothing wakes every two seconds for nothing (audit 2026-12-20, TECH-01; AGENTS.md "No polling timers
/// while paused"). The widget and the lyrics on the Lock Screen use it.
@MainActor
final class PlayerWake {
    private weak var player: PlayerController?
    private var handler: UUID?
    private var waiter: CheckedContinuation<Void, Never>?
    private var changed = false
    private var round = 0

    init(_ player: PlayerController) {
        self.player = player
        handler = player.addChangeHandler { [weak self] change in
            guard change == .track || change == .state else { return }
            self?.wake()
        }
    }

    /// Stops listening; the loop that owned it is over.
    func end() {
        if let handler { player?.removeChangeHandler(handler) }
        handler = nil
        wake()
    }

    /// Returns after `seconds`, or sooner when the player changes (also a change since the last wait).
    func wait(upTo seconds: Double) async {
        if changed {
            changed = false
            return
        }
        round += 1
        let mine = round
        Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard let self, self.round == mine, let waiter = self.waiter else { return }
            self.waiter = nil
            waiter.resume()
        }
        await withCheckedContinuation { waiter = $0 }
        changed = false
    }

    private func wake() {
        guard let waiter else {
            changed = true
            return
        }
        self.waiter = nil
        waiter.resume()
    }
}
