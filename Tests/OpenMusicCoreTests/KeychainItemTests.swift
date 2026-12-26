import Foundation
import Security
import Testing
@testable import OpenMusicCore

/// The attributes a new Keychain item gets. Nothing here is saved.
@Suite struct KeychainItemTests {
    private func accessibility(_ key: String) -> String? {
        DirectKeychain().newItem(Data("v".utf8), for: key)[kSecAttrAccessible as String] as? String
    }

    @Test func theHubInstallIdStaysOnItsDevice() {
        #expect(accessibility(Keychain.hubInstallAccount) == kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly as String)
    }

    @Test func signInsMoveToANewDevice() {
        for key in ["spotify.token", "ytm.credentials", "soundcloud.token", "sync.credentials.state.hub"] {
            #expect(accessibility(key) == kSecAttrAccessibleAfterFirstUnlock as String, "\(key)")
        }
    }

    @Test func theHubInstallIdIsInTheServedFamily() {
        #expect(Keychain.isServed(Keychain.hubInstallAccount))
    }
}
