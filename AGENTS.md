# Songless: notes for coding agents

This file is for coding agents, and anyone changing the code: what Songless is today, the invariants a change must keep, and the rules. Building and testing from a fresh clone is in [CONTRIBUTING.md](CONTRIBUTING.md), releasing in [docs/maintainers.md](docs/maintainers.md), the Windows app's details in [windows/AGENTS.md](windows/AGENTS.md).

## What Songless is today

One music player for YouTube Music, Spotify and SoundCloud, with playlists that mix them. Four things are built, released and supported:

- **Songless for iPhone** (`iOS/`, on the shared Swift packages in `Sources/`): Swift 6, SwiftUI, iOS 26. Sideloaded as an IPA, offered through a SideStore source.
- **Songless for Windows** (`windows/`): C#, .NET 10, WinUI 3. An MSI from GitHub releases that updates itself. Its logic is a port of the Swift code, in `OpenMusic.Core`.
- **Songless for Android** (`android/`): C#, .NET 10, Avalonia. The iPhone's screens on the Windows app's core; an APK from GitHub releases that updates itself ([android/README.md](android/README.md)).
- **Songless Hub** (`hub/`): C#, .NET 10. A relay the listener runs at home, or inside the Windows app. It connects their devices: presence, remote control, moving playback, Play in Sync, parties, and what the devices share (playlists, plays, transitions, suggestions, settings of single songs, downloads at home).

The project runs no accounts and no servers, and there is no telemetry; a listener can run their own ("Songless Server", the hub with an account, [hub/server/](hub/server/)). Goals in priority order: feels native on each platform, fast (instant UI, no spinners for cached content), light (zero idle CPU while paused), and the same features with the same words and numbers on every app.

**Not part of Songless:** the macOS app (`Sources/OpenMusic/`, `Resources/`) and the hosted Convex/Clerk sync (`Sources/OpenMusicSync/`, `sync/`) came with the fork from [OpenMusic](https://github.com/opencoredev/openmusic). They are neither released nor deployed; CI builds and tests the Mac package because the iPhone shares its packages. Don't add features there, and don't break its build. Their old chapters and design documents are in [docs/upstream](docs/upstream/README.md): read [mac-app.md](docs/upstream/mac-app.md) before touching that code. In docs and UI text "hub" always means the Songless Hub (the Mac's `SyncHub` is something else).

If `AGENTS.local.md` exists at the repo root (gitignored), read it too: it holds notes for one person's machines and devices. Machine-specific values for the scripts live in `scripts/local.env` (gitignored; documented in `scripts/local.env.example`).

## Decisions that stand

Don't undo these, and don't offer them as improvements:

- Windows full screen: the cover is always on the left.
- A leading "Artist - " stays in song titles; only noise like "(Official Video)" is cleaned (`TitleNoise`).
- No scrobbling.
- No way around YouTube's bot check or anyone's DRM, and no playback with the listener's YouTube account ([why](docs/youtube-playback.md)).
- Discord only through its Social SDK (iPhone and Windows) or Overtone (Windows): no user tokens, no self-bot, no client secret.
- The bundle id `dev.openmusic.OpenMusicMobile` and the Spotify redirects (`openmusic://spotify-callback`, `http://127.0.0.1:43827/callback`) stay: changing them would lose people's data and break the Spotify apps they registered.

## Names

The code keeps the OpenMusic names: Swift modules (`OpenMusicCore`, the `OpenMusic` app target), C# namespaces and projects (`OpenMusic.*`), `OPENMUSIC_*` environment variables and `-OpenMusic*` launch arguments. New shared parts are called Songless (`SonglessLogic`, `SonglessHubKit`, `Songless.Hub`). What people see takes the name from `ProductInfo` (`Sources/OpenMusicCore/Support/ProductInfo.swift`, `windows/src/OpenMusic.Core/Support/ProductInfo.cs`), never spelled out in code.

Some strings keep an old name because existing installs depend on them. Never rename: Windows' DPAPI entropy (`Services/Dpapi.cs`), the iPhone's Keychain accounts and UserDefaults keys (`MedleySyncDeviceName` is still read as the name a new hub pairing suggests), the `medley.*` crypto strings and headers of the Mac's hosted sync with their test vectors, and everything in `Resources/KeychainService/`. The old `MEDLEY_*` and `-Medley*` spellings still work as fallbacks (`LaunchEnvironment`, `scripts/env.sh`).

## Layout

| Path | What |
| --- | --- |
| `Package.swift` | Swift targets. macOS 15+, iOS 26+; with `SONGLESS_FOUNDATION_ONLY=1` only what builds on Linux. |
| `Sources/SonglessLogic/` | Foundation-only logic: the models (`Track`, `QueueEntry`, `Mix`, …), song, upload and Canvas matching, Flow's plan and mix math, Shuffle & Discover, smart and linked playlists, the suggestions, lyrics (timing, search, translation), playlist files, `SonglessCommand` (the `songless://` links), `YouTubeBotCheck`, the play log record, the downloads index. `OpenMusicCore` re-exports it, so app code imports only `OpenMusicCore`. |
| `Sources/OpenMusicCore/` | `Contracts/` (`MusicProvider`, `PlaybackEngine`; changes are additive and ported to C#), `Playback/` (`PlayerController`, `AVPlaybackEngine`, Flow's audio, the equalizer, downloads), `System/` (Now Playing, queue persistence, audio session), `Support/` (HTTP, Keychain, `SafeJSONFile`, `ProductInfo`), `Mock/` (`MockProvider`). |
| `Sources/YouTubeMusicKit/` | InnerTube API, Google sign-in, stream resolution. |
| `Sources/SpotifyKit/` | Web API, OAuth PKCE, Spotify Connect ([docs/spotify.md](docs/spotify.md)). |
| `Sources/SoundCloudKit/` | api-v2 (the web app's API) with a `client_id` read from soundcloud.com's scripts at run time, sign-in through soundcloud.com in a web view (its `oauth_token` cookie), HLS/MP3 streams. |
| `Sources/SonglessHubKit/` | The iPhone's hub client and the records devices share (`SharedRecordStore`). Foundation only. |
| `Sources/OpenMusicProbe/` | `openmusic-probe`: the providers from a terminal. |
| `iOS/OpenMusic/` | The iPhone app ([iOS/README.md](iOS/README.md) has the folders). |
| `windows/` | The Windows app and C# core ([windows/AGENTS.md](windows/AGENTS.md)). |
| `android/` | The Android app: the iPhone's screens on Avalonia, on the C# core from `windows/` ([android/README.md](android/README.md)). |
| `hub/` | The hub, its .NET client and tests. [hub/PROTOCOL.md](hub/PROTOCOL.md) is the contract. |
| `Tests/` | Swift Testing, one folder per target. Provider tests run against saved JSON (`SoundCloudKitTests` through a stub `URLProtocol`). |
| `docs/own-files.md` | Your Files: the contract for the listener's own music files in all three apps, and its test cases. |
| `scripts/` | `version.py`, `check-strings.py`, `windows-strings.py`, `app-intents.py`, `server-ios.sh`/`.py`, `check-public.sh`, `windows-notices.py`; the rest are mostly the fork's Mac and VM helpers. |
| `docs/versions.json`, `CHANGELOG.md`, `sidestore/source.json` | Versions and the iPhone's update source; written when releasing. |

## Building and checking

| What | How |
| --- | --- |
| Shared Swift logic | `SONGLESS_FOUNDATION_ONLY=1 swift test` (Linux or Mac, Swift 6.2+) |
| iPhone app | Xcode through `iOS/project.yml` (XcodeGen), or on Linux `scripts/server-ios.sh` with xtool. The workflow `ios-build.yml`, started by hand, compiles it with Xcode. |
| All Swift tests | `swift test` on a Mac with Xcode 27; CI's macOS job runs them. |
| Windows core and providers | `dotnet test windows/OpenMusic.Core.slnf` on any OS |
| Windows app | `dotnet build windows/src/OpenMusic.App/OpenMusic.App.csproj -c Debug -p:Platform=x64` on Windows; the MSI with `windows/scripts/build-msi.ps1` |
| Hub | `dotnet test hub/tests/Songless.Hub.Tests` |
| Texts | `python -I scripts/check-strings.py`, `python -I scripts/windows-strings.py` (`--check` in CI) |
| Test music files | `python -I scripts/own-audio-fixtures.py` (`--check`) after a change in it: it writes `Fixtures/own-audio`, `own-tags.json` and `own-prints.json` ([docs/own-files.md](docs/own-files.md)) |
| Siri's index | `python3 scripts/app-intents.py` after a change in `iOS/OpenMusic/Intents` (`--check` in CI), and commit `iOS/AppIntents` ([docs/siri.md](docs/siri.md)) |
| Private text | `scripts/check-public.sh` before every commit; it needs the gitignored `scripts/private-patterns.txt` and warns when there is none ([docs/maintainers.md](docs/maintainers.md#before-anything-goes-public)) |

- Code that should be testable without a Mac goes into `SonglessLogic`: no Apple-only frameworks, no `String(localized:)` with interpolation (Linux Foundation lacks it), and nothing called per audio sample (a cross-module call costs in the realtime filters, so `BeatAnalyzer` and `Biquad` stay in `OpenMusicCore`).
- The shared targets build for macOS and iOS. Put AppKit-only code behind `#if os(macOS)` and give iOS its own path.
- The iPhone's release comes from Linux: strings files stay UTF-8, and anything Xcode does implicitly (asset catalog, Info.plist keys) must work in `scripts/server-ios.py` too.
- Check playback through player state and time advancing, not by listening, and keep test runs silent.
- A run for tests or screenshots never uses a real install's data: `--demo --data-dir <dir>` on Windows, `-OpenMusicMock YES` on the iPhone. `--demo` keeps the hub, Discord and updates off unless a switch asks for them.
- On a shared Mac make your own simulator, address it by UDID, delete it when you finish, and never `simctl shutdown all`, `erase all` or `killall Simulator`.

## Keeping the apps in step

- `windows/src/OpenMusic.Core` mirrors the Swift sources. When a Swift model, `PlayerController`, a matching rule or Flow changes, port the change and its tests. `Tests/SonglessLogicTests/Fixtures` and `Tests/SoundCloudKitTests/Fixtures` are read by the tests of both sides: change a rule's cases there, once.
- The saved formats are shared: playlists (`mixes.json`), the play log, the downloads index, transition choices, Convert Playlist's remembered choices, `.songless` files ([docs/songless-file.md](docs/songless-file.md)), the backup. New fields are optional, and old files must keep opening. Only the hub's shared records carry fields a side doesn't know; playlists, songs, the play log, the downloads index and transition choices drop them when they are written back. So a new field is first read on every app (iPhone, Windows, Android) and written only once all of them read it, and every field one side has, the other has too.
- **Backup** ([docs/backup.md](docs/backup.md)): a setting that should survive a backup goes into both key lists (`BackupService` on the iPhone, `BackupSettings` in `windows/src/OpenMusic.Core/Library/Backup.cs`: same key, same kind, same place), the table in docs/backup.md and both mappings. `BackupTests` fails when the lists differ. A restore applies at once, without a restart.
- **Texts** exist in English, German (du) and Polish (neutral, no gendered past tense). Shared and iPhone texts are in `iOS/OpenMusic/{en,de,pl}.lproj/Localizable.strings`, Windows-only ones in `scripts/windows-strings-extra.json`; `scripts/windows-strings.py` writes the `.resw` files, which nobody edits by hand.
- **First run** has the same steps on both ([docs/onboarding.md](docs/onboarding.md)).

## Saved data and sign-ins

- The apps' own files (playlists, play log, queue and History, downloads index; `settings.json` on Windows) go through `SafeJSONFile` (`Sources/OpenMusicCore/Support/`) and its twin `JsonFileStore`: atomic saves with a `.bak` of the last version, a file that doesn't decode is set aside as `<name>.broken-<time>.json` and never written over, and the listener is told once. Details: [windows/AGENTS.md](windows/AGENTS.md#saved-files).
- Never log or commit tokens, cookies or account data. Sign-ins live in the Keychain (`OpenMusicCore.Keychain`) and, on Windows, sealed with DPAPI. They are never in a backup and never go to the hub.
- Saving and deleting a sign-in report failure: `Keychain.store`/`storeCodable` throw, `set` returns false, and the copy in memory changes only after the write succeeded. A sign-in whose credentials couldn't be saved fails and changes nothing; a sign-out that couldn't delete them stays signed in. Cookie and token rotations stay best effort.
- The iPhone reaches the Keychain directly. The Mac app goes through the XPC service in `Resources/KeychainService/`, which has a list of allowed accounts that must match `Keychain.accounts` (a test compares them): prefer a name inside an existing family over a new account.

## Providers and accounts

- Every operation a service doesn't support throws `ProviderError.notSupported`, and `capabilities` says what is supported so the UI can hide it.
- Network and JSON parsing stay off the main actor; results are published on it.
- **YouTube requests are scarce.** After roughly 25 stream requests in a few minutes YouTube asks "Sign in to confirm you're not a bot" and refuses the network for a while. `YouTubeBotCheck` (Swift and C#) then holds back everything that can wait (Canvas, downloads, Flow's measuring, looking ahead) and lets one song through every 3 minutes. Anything new that asks YouTube goes through it, reuses what is cached, and needs a good reason. Songs YouTube refused aren't asked again for 30 minutes. Tests and tools never ask a live service.
- Streams are asked for without the account. The sign-in is only for the library, likes, playlists and history.
- **Which account:** key anything personal (caches, edits) by the provider's `session` (`ProviderSession`), not by `authStatus`: while a sign-in replaces an account, `authStatus` is `.signingIn` but requests still carry the old credentials. A result whose session changed on the way is neither shown nor saved. `AccountInfo.id` is the service's own id (YouTube: `datasync:<id>`), never a name or an email; without an id nothing personal goes on disk.
- Credentials never change owner inside a session. YouTube's client applies a response's `Set-Cookie` only when the request went out in the current credential generation; Spotify takes over a recovered token only after `/me`, uncached, named the session's own user, and a check that couldn't be made is a retryable failure, not a sign-out.
- **Playlist writes** go through the calls that name the account (`add/remove/insert/createPlaylist(…, as: PlaylistWriteAccount)`): the provider checks it again where it picks the credentials, for every chunk and retry, and a mismatch sends nothing. Reads an edit depends on use `uncachedPlaylist`/`uncachedPlaylistTracks`, which touch neither the provider's nor the HTTP cache. After a write that may have landed anyway (a timeout, a 5xx), read the playlist again before sending the rest, so nothing is added twice.
- Removing a song from a service playlist removes every copy of it, and the text says so. YouTube's parser leaves `trackCount` nil rather than passing the first page off as the whole; a list that couldn't be read to its end is never treated as complete.

## Player

- `PlayerController` is the one player: queue, shuffle (off, on, Discover), repeat, autoplay, crossfade and Flow hang on it, and its behavior is the same in Swift and C#, since moving playback between devices depends on that.
- A playlist that still loads its later pages adds them only while what plays is still that choice (`AppModel.playGeneration` on the iPhone): anything slow that ends in playback or in the queue checks that nothing newer was picked meanwhile.
- When a song can't play on its service, a stand-in from another one plays instead if the listener's settings allow it. It carries the song it stands for in `extra` (`substituteFor`, `substituteFrom`), so Now Playing can say where it comes from, and downloads and Canvas stay with the original.
- That happens while the song before still plays: the engine says when the next song can't be opened (`IPrepareReportingEngine`, `PrepareReportingEngine`), `LoadFailures` tells an answer for good from one that may pass, `StandInRules` takes the same recording or none, and without one the entry is passed over (`PassedOver`, `PlayerAhead.cs`) and the song after it prepared. What plays next has one place, `nextIndex`/`NextIndex`: passed-over entries aren't it, and while a playlist repeats (`PlaylistRepeat`) neither is anything Autoplay picked. The rules' cases are shared: `stand-in-rules.json` in `Tests/SonglessLogicTests/Fixtures`.
- Flow's audio: the rules measured on each platform (how early the next song starts, that its tempo never changes while heard) are in the comments of `AVPlaybackEngine`/`FlowAudio.swift` and in [windows/AGENTS.md](windows/AGENTS.md#live-app-notes). Change both or neither.
- Nothing may animate through the UI framework for as long as music plays: a SwiftUI animation that runs every frame lays out the whole window each time. Use Core Animation (or Composition on Windows), or a value that changes rarely. No polling timers while paused, no hidden web views.
- Every motion respects Reduce Motion: a crossfade or an immediate change instead.

### iPhone: frame timing

`scripts/ios.sh <slot> perf` (a Mac; Debug, sample data) runs `PerfSelfTest`: it opens and closes Now Playing, lyrics and Playing Next, switches tabs, pushes an album, scrolls Home and searches as the UI does, and logs per run the longest frame gap, hitch time, dropped frames, main-thread time and the layers that need an offscreen pass. Compare runs taken back to back. What it taught us for lyrics: lazy rows, the playback time read only by the `LyricsClock` leaf, view opacity instead of an animated text color, and no animated scroll while the pane appears.

## The hub

- [hub/PROTOCOL.md](hub/PROTOCOL.md) is the contract between the hub, the C# client (`Songless.Hub.Client`) and the Swift client (`SonglessHubKit`). A change on the wire goes into all of them and their tests; readers ignore fields and message types they don't know, so old and new versions work together. What a device writes back to the shared library must carry the fields it got.
- A pairing code works once and for 5 minutes. A pairing link asks before it pairs, shows the certificate's fingerprint, and pins it: a certificate that doesn't match stops there. The iPhone allows plain `http` only to local addresses.
- "Songless Server" is the same hub with one account and a second port for the internet. What comes in there only syncs; the engine decides that by the port, never by a header. The internet address is always checked by the system's trust, never by the pin, and never counts as the own network.
- The device token is a secret: the hub keeps only its HMAC, the apps keep it with the other sign-ins.
- What the devices share is the listener's choice per hub (Share Playlists, Plays and More), off for a new pairing. Newest change wins; a deleted playlist is remembered for a month so it doesn't come back. What is shared and stored is listed in [hub/README.md](hub/README.md#what-the-hub-stores) and [docs/privacy.md](docs/privacy.md#the-hub): keep both true.
- Downloads pass from device to device only encrypted and in the local network, and the hub keeps none. A party's page shows what plays, the next songs and the wishes, nothing else of the listener's.

## Rules

- **No dependencies.** The Swift code uses Apple frameworks only (Discord's SDK is optional and stays outside the repository). Windows: CommunityToolkit.Mvvm, the CommunityToolkit.WinUI controls and QRCoder (pairing and party codes); the C# core, the local interface and the hub take no packages.
- What works keeps working: a change doesn't alter a default, a look or a saved file beyond what it is for. Keep diffs focused.
- A fixed bug gets a test where one is possible.
- Every user-visible change counts a version: `scripts/version.py`, once per change, when it is released ([docs/maintainers.md](docs/maintainers.md#releasing)).
- The repository is public: made-up names, addresses and fingerprints only, screenshots only from demo runs, no real album art in the repository. CI scans every commit with gitleaks.
