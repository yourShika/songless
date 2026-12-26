import Foundation

/// Constants of the Songless Hub protocol, version 1. hub/PROTOCOL.md is the normative description; the hub's own
/// constants are in hub/src/Songless.Hub.Protocol/HubProtocol.cs.
public enum HubProtocol {
    /// The protocol version this library speaks (`hello.protocol`).
    public static let version = 1
    public static let defaultPort = 7843
    /// DNS-SD service type the hub advertises on the LAN.
    public static let serviceType = "_songless._tcp"
    public static let webSocketPath = "/v1/ws"
    public static let infoPath = "/v1/info"
    public static let pairPath = "/v1/pair"
    /// `POST` signs a device in with the hub's account; `GET` answers 204, so an app can ask before it sends a password.
    public static let loginPath = "/v1/login"
    /// Largest text message either side accepts (1 MiB).
    public static let maxMessageBytes = 1024 * 1024
    /// Prefix of every device token.
    public static let tokenPrefix = "slh1_"
    /// The hub waits this long for a target to answer a command.
    public static let commandTimeout: TimeInterval = 20
    /// Queue window around the current track that goes with a published state (section 6, `QueueSnapshot`).
    public static let queueWindowBefore = 20
    public static let queueWindowAfter = 100
    public static let queueWindowAfterPaused = 250
    /// Most songs of a queue in one message.
    public static let maxQueueTracks = 500
}

/// The envelope's `type`.
public enum HubMessageType {
    // Client to hub
    public static let hello = "hello"
    public static let ping = "ping"
    public static let statePublish = "state.publish"
    public static let stateClear = "state.clear"
    public static let commandSend = "command.send"
    public static let commandResult = "command.result"
    public static let transfer = "transfer"
    public static let deviceRename = "device.rename"
    public static let deviceRemove = "device.remove"
    public static let pairingCreate = "pairing.create"
    public static let librarySync = "library.sync"
    public static let libraryPut = "library.put"
    public static let partyOpen = "party.open"
    public static let partyUpdate = "party.update"
    public static let partyAct = "party.act"
    public static let partyResult = "party.result"
    public static let partyClose = "party.close"
    public static let syncStart = "sync.start"
    public static let syncJoin = "sync.join"
    public static let syncLeave = "sync.leave"
    public static let syncSet = "sync.set"
    public static let syncQueue = "sync.queue"
    public static let syncReport = "sync.report"
    public static let songAsk = "song.ask"
    /// From the asked device; `song.ask` is answered with it.
    public static let songPart = "song.part"
    // Hub to client
    public static let welcome = "welcome"
    public static let ok = "ok"
    public static let error = "error"
    public static let deviceUpdated = "device.updated"
    public static let deviceRemoved = "device.removed"
    public static let stateChanged = "state.changed"
    public static let activeChanged = "active.changed"
    public static let command = "command"
    public static let revoked = "revoked"
    public static let libraryChanged = "library.changed"
    public static let libraryComing = "library.coming"
    public static let partyChanged = "party.changed"
    public static let partySearch = "party.search"
    public static let partyEnded = "party.ended"
    public static let syncChanged = "sync.changed"
    public static let songAsked = "song.asked"
}

/// What a hub can do beyond protocol 1's core (`welcome.features`).
public enum HubFeature {
    /// Shared records (section 7a): `library.sync`, `library.put`, `library.changed`.
    public static let library = "library"
    /// The hub keeps to `maxBytes` in `library.sync`, and tells of a large message before it (`library.coming`).
    public static let pages = "pages"
    /// A party (section 7b): the hub serves a page where guests in the same Wi-Fi wish for songs.
    public static let party = "party"
    /// Several devices play the same song at the same time (section 7c).
    public static let sync = "sync"
    /// Song files from device to device (section 7d).
    public static let songFiles = "songFiles"
}

/// What a connection may do (`welcome.access`). Missing means everything.
public enum HubAccess {
    /// It only syncs the shared records: no playback, no commands, nothing about the other devices.
    public static let library = "library"
}

/// Error codes in `error` messages and HTTP error bodies. Unknown codes may appear.
public enum HubErrorCode {
    public static let badRequest = "badRequest"
    public static let unsupportedProtocol = "unsupportedProtocol"
    public static let notAuthenticated = "notAuthenticated"
    public static let unauthorized = "unauthorized"
    public static let unknownType = "unknownType"
    public static let notFound = "notFound"
    public static let targetOffline = "targetOffline"
    public static let targetIsSelf = "targetIsSelf"
    public static let nothingPlaying = "nothingPlaying"
    public static let commandFailed = "commandFailed"
    public static let timeout = "timeout"
    public static let rateLimited = "rateLimited"
    public static let invalidCode = "invalidCode"
    public static let tooManyDevices = "tooManyDevices"
    /// Another device has a party on this hub.
    public static let partyBusy = "partyBusy"
    /// This device has no party (any more).
    public static let noParty = "noParty"
    /// No home network or no free port for the page.
    public static let partyUnavailable = "partyUnavailable"
    /// Other devices play in sync already.
    public static let syncBusy = "syncBusy"
    /// Nobody plays in sync, or this device doesn't.
    public static let noSync = "noSync"
    /// The group has moved on.
    public static let syncStale = "syncStale"
    public static let `internal` = "internal"
    /// Signing in: wrong name or password, and also when the hub has no account.
    public static let invalidCredentials = "invalidCredentials"
    /// This connection only syncs (`HubAccess.library`).
    public static let libraryOnly = "libraryOnly"
    /// Only at home, also when the hub lets devices be controlled from the internet.
    public static let homeOnly = "homeOnly"
    /// `library.put`: the shared records would get larger than the hub keeps. Nothing of the put was taken.
    public static let libraryFull = "libraryFull"
    /// Not from the hub: the connection isn't up, or closed while a request waited.
    public static let disconnected = "disconnected"
    /// Not from the hub: the hub's certificate doesn't carry the pinned key.
    public static let pinMismatch = "pinMismatch"
    /// The address isn't one this app may talk to (plain http outside the local network). When signing in the hub says it too.
    public static let insecureAddress = "insecureAddress"

    // Not from the hub: signing in (`HubSignIn`).
    /// What was typed is no address.
    public static let badAddress = "badAddress"
    /// No hub answers there.
    public static let unreachable = "unreachable"
    /// Something answered with a certificate nobody vouches for. The password wasn't sent.
    public static let untrustedCertificate = "untrustedCertificate"
    /// The hub has no account yet.
    public static let noAccount = "noAccount"
    /// A hub from before accounts.
    public static let signInUnsupported = "signInUnsupported"
}

/// WebSocket close codes the hub uses.
public enum HubCloseCode {
    public static let normal = 1000
    public static let goingAway = 1001
    public static let tooLarge = 1009
    public static let protocolError = 4000
    public static let helloTimeout = 4001
    /// Unknown token: forget the credentials, pair again.
    public static let unauthorized = 4401
    /// This device was removed: forget the credentials, pair again.
    public static let revoked = 4403
    /// No message for the presence timeout: reconnect at once.
    public static let presenceTimeout = 4408
    /// A newer connection of this device replaced this one.
    public static let replaced = 4409
    /// The hub doesn't speak this protocol version.
    public static let unsupportedProtocol = 4426
    public static let rateLimited = 4429

    /// A client must not reconnect after these without someone doing something.
    public static func isTerminal(_ code: Int) -> Bool {
        code == unauthorized || code == revoked || code == replaced || code == unsupportedProtocol
    }
}

/// `HubCommand.kind`.
public enum HubCommandKind {
    public static let play = "play"
    public static let pause = "pause"
    public static let next = "next"
    public static let previous = "previous"
    public static let seek = "seek"
    public static let setVolume = "setVolume"
    public static let playTrack = "playTrack"
    /// The kinds every device runs (or refuses itself with `unsupported`).
    public static let basic: Set<String> = [play, pause, next, previous, seek, setVolume, playTrack]

    // Only for devices that announce them (`HubDeviceView.commands`).
    public static let setShuffle = "setShuffle"
    public static let setRepeat = "setRepeat"
    public static let like = "like"
    public static let queueNext = "queueNext"
    public static let queueAdd = "queueAdd"
    public static let playIndex = "playIndex"
    public static let queueRemove = "queueRemove"
    /// Play along with the group (section 7c), or stop.
    public static let syncJoin = "syncJoin"
    public static let syncLeave = "syncLeave"
    /// The kinds a device has to announce before anyone sends them to it, in the order they're announced.
    public static let announced = [setShuffle, setRepeat, like, queueNext, queueAdd, playIndex, queueRemove, syncJoin, syncLeave]
}

/// `command.result.reason` when a target can't run a command.
public enum HubCommandFailure {
    public static let unsupported = "unsupported"
    public static let nothingToPlay = "nothingToPlay"
    public static let providerUnavailable = "providerUnavailable"
    public static let playbackFailed = "playbackFailed"
    /// `playIndex`, `queueRemove`: the song isn't in the queue any more.
    public static let notInQueue = "notInQueue"
    public static let failed = "failed"
}

/// `DeviceView.kind`. Unknown kinds may appear.
public enum HubDeviceKind {
    public static let iPhone = "iphone"
    public static let iPad = "ipad"
    public static let mac = "mac"
    public static let pc = "pc"
    public static let android = "android"
    public static let other = "other"
}

/// `Track.provider`. Unknown providers may appear.
public enum HubProvider {
    public static let youtubeMusic = "youtubeMusic"
    public static let spotify = "spotify"
    public static let soundcloud = "soundcloud"
}
