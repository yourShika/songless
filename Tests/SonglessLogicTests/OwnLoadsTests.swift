import Testing
@testable import SonglessLogic

/// When Songless loads something by itself. The same cases as windows/tests/OpenMusic.Core.Tests/OwnLoadsTests.cs.
@Suite struct OwnLoadsTests {
    @Test func nothingIsLoadedByItselfWhenItDoesntFit() {
        #expect(OwnLoads(isOnline: true).mayLoad)
        #expect(OwnLoads(isOnline: false).obstacle == .offline)
        #expect(OwnLoads(isOnline: true, savesPower: true).obstacle == .lowPower)
        #expect(OwnLoads(isOnline: true, isMetered: true).obstacle == .metered)
        #expect(OwnLoads(isOnline: true, isPrivate: true).obstacle == .privateSession)
    }

    /// Another device of the group is in a Private Session, this one isn't: its records aren't kept then, so no radio is
    /// asked for a mix either.
    @Test func aPrivateGroupCountsAsThisDevicesOwn() {
        let group = OwnLoads(isOnline: true, isGroupPrivate: true)
        #expect(group.obstacle == .privateSession && !group.mayLoad && !group.mayLoadByHand)
    }

    @Test func whatTheListenerAsksForIsntHeldBack() {
        #expect(OwnLoads(isOnline: true, savesPower: true, isMetered: true).mayLoadByHand)
        #expect(!OwnLoads(isOnline: false).mayLoadByHand)
        #expect(!OwnLoads(isOnline: true, isPrivate: true).mayLoadByHand)
    }
}
