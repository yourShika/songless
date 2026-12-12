import Foundation
import Testing
@testable import SonglessLogic

@Suite struct AutoModeTriggerTests {
    private let all = AutoModeTrigger.Rules(opens: true, resumes: true, closes: true)
    private let start = Date(timeIntervalSince1970: 1_000_000)
    private func at(_ seconds: Double) -> Date { start.addingTimeInterval(seconds) }

    @Test func opensInFront() {
        var t = AutoModeTrigger()
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(0)) == [])
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(5)) == [.resume, .open])
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(6)) == [])
        #expect(t.update(connected: true, inFront: false, rules: all, at: at(7)) == [])
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(8)) == [])
    }

    @Test func waitsForTheFront() {
        var t = AutoModeTrigger()
        _ = t.update(connected: false, inFront: false, rules: all, at: at(0))
        #expect(t.update(connected: true, inFront: false, rules: all, at: at(5)) == [.resume])
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(60)) == [.open])
    }

    @Test func wokenInTheBackgroundPlaysNothing() {
        var t = AutoModeTrigger()
        #expect(t.update(connected: true, inFront: false, rules: all, at: at(0)) == [])
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(5)) == [.resume, .open])
    }

    @Test func goneBeforeTheFront() {
        var t = AutoModeTrigger()
        _ = t.update(connected: true, inFront: false, rules: all, at: at(0))
        #expect(t.update(connected: false, inFront: false, rules: all, at: at(50)) == [])
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(90)) == [])
    }

    @Test func waitsWhileBusy() {
        var t = AutoModeTrigger()
        #expect(t.update(connected: true, inFront: true, busy: true, rules: all, at: at(0)) == [])
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(9)) == [.resume, .open])
    }

    @Test func closesAfterTheCarIsGone() {
        var t = AutoModeTrigger()
        _ = t.update(connected: true, inFront: true, rules: all, at: at(0))
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(100)) == [])
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(116)) == [.close])
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(200)) == [])
    }

    @Test func aCallIsNotANewConnection() {
        var t = AutoModeTrigger()
        _ = t.update(connected: true, inFront: true, rules: all, at: at(0))
        t.changedByHand()
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(100)) == [])
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(104)) == [])
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(200)) == [])
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(300)) == [.resume, .open])
    }

    @Test func openedByHandStays() {
        var t = AutoModeTrigger()
        _ = t.update(connected: true, inFront: true, rules: .init(opens: false, resumes: false, closes: true), at: at(0))
        t.changedByHand()
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(100)) == [])
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(130)) == [])
    }

    @Test func aLinkForTheCarClosesAgain() {
        var t = AutoModeTrigger()
        _ = t.update(connected: false, inFront: true, rules: all, at: at(0))
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(5)) == [.resume, .open])
        #expect(t.openedByLink(rules: all, at: at(6)) == [])
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(100)) == [])
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(116)) == [.close])
    }

    @Test func aLinkBeforeTheFrontResumes() {
        var t = AutoModeTrigger()
        _ = t.update(connected: true, inFront: false, rules: all, at: at(0))
        #expect(t.openedByLink(rules: all, at: at(1)) == [.resume])
        // It is open already, and the music goes on only once.
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(2)) == [])
        _ = t.update(connected: false, inFront: true, rules: all, at: at(100))
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(116)) == [.close])
    }

    @Test func aLinkBeforeTheSoundArrives() {
        // Only the Shortcuts automation opens it, and the car's sound comes a few seconds later.
        let closing = AutoModeTrigger.Rules(opens: false, resumes: false, closes: true)
        var t = AutoModeTrigger()
        #expect(t.openedByLink(rules: closing, at: at(0)) == [])
        #expect(t.update(connected: true, inFront: true, rules: closing, at: at(4)) == [])
        _ = t.update(connected: false, inFront: true, rules: closing, at: at(100))
        #expect(t.update(connected: false, inFront: true, rules: closing, at: at(116)) == [.close])
    }

    @Test func aLinkWithoutTheCarIsByHand() {
        let closing = AutoModeTrigger.Rules(opens: false, resumes: true, closes: true)
        var t = AutoModeTrigger()
        _ = t.update(connected: false, inFront: true, rules: closing, at: at(0))
        #expect(t.openedByLink(rules: closing, at: at(1)) == [])
        // Connected much later: that is another matter.
        #expect(t.update(connected: true, inFront: true, rules: closing, at: at(600)) == [.resume])
        _ = t.update(connected: false, inFront: true, rules: closing, at: at(700))
        #expect(t.update(connected: false, inFront: true, rules: closing, at: at(716)) == [])
    }

    @Test func closedByHandAfterALink() {
        var t = AutoModeTrigger()
        _ = t.openedByLink(rules: all, at: at(0))
        t.changedByHand()
        _ = t.update(connected: true, inFront: true, rules: .init(opens: false, resumes: false, closes: true), at: at(4))
        _ = t.update(connected: false, inFront: true, rules: all, at: at(100))
        #expect(t.update(connected: false, inFront: true, rules: all, at: at(116)) == [])
    }

    @Test func offDoesNothing() {
        var t = AutoModeTrigger()
        let off = AutoModeTrigger.Rules(opens: false, resumes: false, closes: true)
        #expect(t.update(connected: true, inFront: true, rules: off, at: at(0)) == [])
        // Switched on while connected: from the next connection on.
        #expect(t.update(connected: true, inFront: true, rules: all, at: at(5)) == [])
    }

    @Test func oneKeyPerDevice() {
        #expect(AutoModeTrigger.key(uid: "a1:b2:C3:D4:E5:F6-tacl", isCarPlay: false) == "A1:B2:C3:D4:E5:F6")
        #expect(AutoModeTrigger.key(uid: "A1:B2:C3:D4:E5:F6-tsco", isCarPlay: false) == "A1:B2:C3:D4:E5:F6")
        #expect(AutoModeTrigger.key(uid: "Speaker", isCarPlay: false) == "Speaker")
        #expect(AutoModeTrigger.key(uid: "A1:B2:C3:D4:E5:F6-CarAudio", isCarPlay: true) == "carplay")
    }
}
