// swift-tools-version: 6.2
import PackageDescription

// OpenMusic: a native macOS player for YouTube Music and Spotify.
// No third-party dependencies. Everything is built on Apple frameworks.

let mainActorByDefault: [SwiftSetting] = [
    .defaultIsolation(MainActor.self),
]

// Linux (CI, a build server) has no AVFoundation, SwiftUI or AppKit: with SONGLESS_FOUNDATION_ONLY=1 the package holds
// only the Foundation-only targets and their tests, so `SONGLESS_FOUNDATION_ONLY=1 swift test` runs there.
let foundationOnly = Context.environment["SONGLESS_FOUNDATION_ONLY"] == "1"

let foundationTargets: [Target] = [
    // Models and the pure logic: song matching, Flow's plan and mix, the bot-check pause, the play log and its
    // statistics, Songless playlists, downloads' index. OpenMusicCore re-exports it.
    .target(name: "SonglessLogic"),

    // The Songless Hub client (hub/PROTOCOL.md): pairing, pinning, the WebSocket session, discovery.
    .target(name: "SonglessHubKit", dependencies: ["SonglessLogic"]),

    .testTarget(name: "SonglessLogicTests", dependencies: ["SonglessLogic"], resources: [.copy("Fixtures")]),
    .testTarget(name: "SonglessHubKitTests", dependencies: ["SonglessHubKit", "SonglessLogic"]),
]

let package = Package(
    name: "OpenMusic",
    platforms: [.macOS(.v15), .iOS("26.0")],
    products: foundationOnly ? [
        .library(name: "SonglessLogic", targets: ["SonglessLogic"]),
        .library(name: "SonglessHubKit", targets: ["SonglessHubKit"]),
    ] : [
        .executable(name: "OpenMusic", targets: ["OpenMusic"]),
        .executable(name: "openmusic-probe", targets: ["OpenMusicProbe"]),
        // Libraries for the iOS app (iOS/project.yml links these from the local package).
        .library(name: "OpenMusicCore", targets: ["OpenMusicCore"]),
        .library(name: "YouTubeMusicKit", targets: ["YouTubeMusicKit"]),
        .library(name: "SpotifyKit", targets: ["SpotifyKit"]),
        .library(name: "SoundCloudKit", targets: ["SoundCloudKit"]),
        .library(name: "SonglessHubKit", targets: ["SonglessHubKit"]),
        .library(name: "SonglessLogic", targets: ["SonglessLogic"]),
    ],
    targets: foundationOnly ? foundationTargets : foundationTargets + [
        // The provider contract, playback queue and engines, system integration. Re-exports SonglessLogic.
        .target(name: "OpenMusicCore", dependencies: ["SonglessLogic"]),

        // YouTube Music via the InnerTube API (the same API music.youtube.com uses).
        .target(name: "YouTubeMusicKit", dependencies: ["OpenMusicCore"]),

        // Spotify via the Web API (OAuth PKCE) with Spotify Connect / Spotify.app playback.
        .target(name: "SpotifyKit", dependencies: ["OpenMusicCore"]),

        // SoundCloud via the web app's own API (api-v2), with a client_id read from soundcloud.com's scripts.
        .target(name: "SoundCloudKit", dependencies: ["OpenMusicCore"]),

        // The macOS app's hosted sync over Convex (sync/convex): accounts, presence, playback state, handoff, remote
        // commands. Only the Mac app (an upstream leftover) uses it; the iPhone and Windows apps use the Songless Hub.
        .target(name: "OpenMusicSync", dependencies: ["OpenMusicCore"]),

        // The SwiftUI app.
        .executableTarget(
            name: "OpenMusic",
            dependencies: ["OpenMusicCore", "YouTubeMusicKit", "SpotifyKit", "OpenMusicSync"],
            swiftSettings: mainActorByDefault
        ),

        // Command-line probe for exercising providers without the UI (used for live verification).
        .executableTarget(
            name: "OpenMusicProbe",
            dependencies: ["OpenMusicCore", "YouTubeMusicKit", "SpotifyKit", "OpenMusicSync"]
        ),

        .testTarget(name: "OpenMusicCoreTests", dependencies: ["OpenMusicCore"]),
        // App model behavior (search navigation, results, recent searches) against the mock providers.
        .testTarget(name: "OpenMusicTests", dependencies: ["OpenMusic", "OpenMusicCore"]),
        .testTarget(name: "YouTubeMusicKitTests", dependencies: ["YouTubeMusicKit"], resources: [.copy("Fixtures")]),
        .testTarget(name: "OpenMusicSyncTests", dependencies: ["OpenMusicSync", "OpenMusicCore"]),
        .testTarget(name: "SpotifyKitTests", dependencies: ["SpotifyKit"], resources: [.copy("Fixtures")]),
        // api-v2 parsing and the client_id handling, through a stub URLProtocol. Its Fixtures are also the Windows
        // SoundCloud tests' (windows/tests/OpenMusic.Core.Tests links them as Fixtures/soundcloud).
        .testTarget(name: "SoundCloudKitTests", dependencies: ["SoundCloudKit"], resources: [.copy("Fixtures")]),
    ]
)
