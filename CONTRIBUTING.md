# Contributing to Songless

Thanks for helping. This page gets you from a fresh clone to a build and a passing test run of each part, and lists what to check before you open a pull request. Everything here runs on your own machine.

Songless is an iPhone app, a Windows app and a small relay between them, the Songless Hub. The repository also holds a macOS app and a hosted sync from [OpenMusic](https://github.com/opencoredev/openmusic), which Songless was forked from; Songless doesn't release those ([docs/upstream](docs/upstream/README.md)).

## Repository map

| Path | What it holds |
| --- | --- |
| `iOS/` | The iPhone app: its sources and the XcodeGen spec `project.yml`. See [iOS/README.md](iOS/README.md). |
| `Sources/SonglessLogic/` | Shared Swift logic that needs only Foundation: models, matching, Flow, smart and linked playlists, suggestions, lyrics, playlist files, `songless://` links. Builds and tests on Linux. |
| `Sources/SonglessHubKit/` | The iPhone's client for the Songless Hub, and the records the devices share. Also builds and tests on Linux. |
| `Sources/OpenMusicCore/` | The `MusicProvider` and `PlaybackEngine` contracts, the player (queue, shuffle, autoplay, crossfade, Flow), Now Playing, Keychain, and `MockProvider` with sample data. |
| `Sources/YouTubeMusicKit/`, `SpotifyKit/`, `SoundCloudKit/` | One provider per service. |
| `windows/` | The Windows app (WinUI 3, .NET 10), `OpenMusic.Core`, the C# port of the shared logic, and `OpenMusic.LocalApi`, the local interface for a Stream Deck and OBS. See [windows/README.md](windows/README.md). |
| `hub/` | The Songless Hub (C#): protocol, server, .NET client, tests. See [hub/README.md](hub/README.md) and [hub/PROTOCOL.md](hub/PROTOCOL.md). |
| `Tests/` | Swift Testing suites, one folder per target. Provider tests run against saved answers, never the network. |
| `scripts/` | Versions, strings, the IPA on Linux, checks; also the fork's Mac and VM helpers. |
| `sidestore/` | The SideStore source for the iPhone app. |
| `docs/` | User guides and design notes, listed in [docs/README.md](docs/README.md). |
| `Sources/OpenMusic/`, `Sources/OpenMusicSync/`, `Resources/`, `sync/` | Upstream's macOS app and hosted sync. |

Internal names still say OpenMusic (modules, namespaces, project files); the apps are called Songless. [AGENTS.md](AGENTS.md) explains the architecture, the invariants and which names must never change. It is written for coding agents and worth reading before a larger change.

## iPhone

On a Mac with Xcode 26 or later and [XcodeGen](https://github.com/yonaskolb/XcodeGen):

```bash
git clone https://github.com/yourShika/songless.git
cd songless
brew install xcodegen
xcodegen generate --spec iOS/project.yml
open iOS/OpenMusic.xcodeproj
```

The project builds for the Simulator without a team. To run it on your iPhone, follow [Install on your iPhone](iOS/README.md#build-it-yourself-and-run-it-on-your-iphone). `swift build` and `swift test` build the packages and run all Swift tests; they need Xcode 27.

**Without a Mac:** the Foundation-only targets build and test on Linux with Swift 6.2 or later:

```bash
SONGLESS_FOUNDATION_ONLY=1 swift test
```

CI doesn't compile the app itself on a push; the "iOS build" workflow (Actions › iOS build › Run workflow, also in your fork) does it with Xcode. How the released IPA is made on Linux is in [docs/maintainers.md](docs/maintainers.md#the-iphone-app-on-linux).

## Windows

The app builds on Windows 10 2004 or later, or Windows 11, with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Visual Studio isn't needed. From the repository root:

```powershell
dotnet build windows\src\OpenMusic.App\OpenMusic.App.csproj -c Debug -p:Platform=x64
windows\src\OpenMusic.App\bin\x64\Debug\net10.0-windows10.0.22621.0\win-x64\Songless.exe --demo --dataset sample --data-dir $env:TEMP\songless-demo
```

`--demo --dataset sample` runs on invented music with no network; `--data-dir` keeps the run away from an installed Songless. Without `--demo` the app is live. [windows/README.md](windows/README.md) lists the options, snapshots and the installer.

The C# core and the providers build and test on any OS (the app itself only on Windows, so use the `.slnf`):

```bash
dotnet test windows/OpenMusic.Core.slnf
```

## Songless Hub

```bash
dotnet test hub/tests/Songless.Hub.Tests
dotnet run --project hub/src/Songless.Hub.Server -- run --data ./hub-data
```

## Before you open a pull request

Run the checks for what you changed:

| You changed | Run |
| --- | --- |
| Swift (`Sources/`, `Tests/`, `iOS/`) | On a Mac `swift build`, `swift test` and the iPhone app in Xcode; elsewhere `SONGLESS_FOUNDATION_ONLY=1 swift test`, the "iOS build" workflow for the app, and CI for the rest |
| C# (`windows/`) | `dotnet test windows/OpenMusic.Core.slnf`; for the app, build it on Windows and run it |
| The hub (`hub/`) | `dotnet test hub/tests/Songless.Hub.Tests`; a change on the wire also goes into [PROTOCOL.md](hub/PROTOCOL.md) and both clients |
| UI text (`.lproj`, `scripts/windows-strings-extra.json`) | `python -I scripts/check-strings.py` and `python -I scripts/windows-strings.py`, which writes the Windows resources |
| Siri's actions (`iOS/OpenMusic/Intents`, `AppShortcuts.strings`) | `python3 scripts/app-intents.py`, and commit `iOS/AppIntents` ([docs/siri.md](docs/siri.md#the-index-metadataappintents)) |
| Docs | Check that links resolve and commands work as written |

CI runs on every pull request: the C# core and hub tests and a secrets scan, the checks of the strings and of Siri's index and the Foundation-only Swift tests on Linux, `swift build` and `swift test` on macOS, and the MSI on Windows. The iPhone app is compiled by the "iOS build" workflow, which is started by hand. For UI changes, attach screenshots in light and dark, taken with demo data.

Never commit tokens, cookies, keys or personal data, in code, fixtures, logs or screenshots. gitleaks (`.gitleaks.toml`) fails on anything that looks like a secret; if it flags a value that is public by design, add the narrowest allowlist entry you can and say why.

## Code style

- **The apps stay in step.** A feature or setting that makes sense on all of them goes into each, with the same words, the same numbers and the same saved format.
- **Swift:** Swift 6 with strict concurrency; app targets are main-actor isolated by default. Network and JSON parsing stay off the main actor. Apple frameworks only.
- **C#:** follows `windows/Directory.Build.props` (nullable on, nullable warnings are errors). The core mirrors the Swift sources; port a change to a Swift model or the player together with its tests ([windows/AGENTS.md](windows/AGENTS.md#porting-rules)).
- **Behavior:** an operation a service doesn't support throws `ProviderError.notSupported` and its `capabilities` say so, so the UI can hide it. No polling timers while paused. YouTube requests are scarce: don't add one that isn't needed, and none to a test.
- **Text people see** exists in English, German and Polish, and takes the product's name from `ProductInfo`.
- **Docs and comments:** plain and specific. Say what the code does and why, not what it used to do.

## Questions and bugs

Open an [issue](https://github.com/yourShika/songless/issues/new/choose). Security problems go through [private reporting](SECURITY.md). Everyone taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md).
