# OpenMusic for Windows: agent guide

Read the root [AGENTS.md](../AGENTS.md) first (goals, rules, sync). This folder is the Windows app and the C# core. Build, run and snapshot commands are in [README.md](README.md).

Goals, in order: feels native (a first-party Windows 11 app, not a Mac port), fast (instant UI, no spinners for cached content), light (small, zero idle CPU while paused), full feature coverage of both services.

## Layout

| Path | What |
| --- | --- |
| `OpenMusic.sln`, `Directory.Build.props`, `OpenMusic.Core.slnf` | Solution, shared build settings, the Linux-buildable subset. |
| `src/OpenMusic.Core/Contracts/` | Models, `IMusicProvider`, `IPlaybackEngine`, capabilities, errors. The shared contract, mirroring `Sources/OpenMusicCore/Contracts/`; changes to it are additive. |
| `src/OpenMusic.Core/Playback/` | `PlayerController`, `KnownLengths`, `QueueStore`/`QueuePersistence`, scheduler. A port of the Swift player; keep the semantics identical (see "Porting rules"). |
| `src/OpenMusic.Core/Support/` | JSON (`OpenMusicJson`, Swift-compatible), `LrcLibClient`, `UndoStack`. |
| `src/OpenMusic.Core/Mock/` | `MockProvider`, the sample and demo catalogs, procedural artwork. |
| `src/OpenMusic.Core/Threading/` | `MainThreadContext`, the main actor for tests and console tools. |
| `src/OpenMusic.Providers.YouTube/` | `YouTubeMusicProvider`: InnerTube, sign-in, stream resolution (`IStreamResolver`). `net10.0`, no Windows dependency, so it tests on Linux. See its README. |
| `src/OpenMusic.Probe/` | `openmusic-probe ytm …`: the provider from a terminal (Linux too). |
| `src/OpenMusic.Providers.Spotify/` (not yet) | `SpotifyProvider`. |
| `src/OpenMusic.App/Pages/` | One page per screen (Home/New, Radio, Album, Artist, Playlist, Search, Songs, Library grids, Devices, Settings). |
| `src/OpenMusic.App/Controls/` | Shell pieces: now-playing bar, side pane (Lyrics/Up Next), Now Playing, mini player, `ShelfView`, `TrackList`, `ArtworkView`, `LyricsView`. |
| `src/OpenMusic.App/ViewModels/` | `PlayerViewModel` (shared), one view model per page, row and card items. |
| `src/OpenMusic.App/Styles/` | `Theme.xaml` (sizes, brushes, text and button styles), `Converters`. |
| `src/OpenMusic.App/Services/` | `AppServices` (composition root), `MediaPlaybackEngine` with `HttpRangeStream` and `RemuxedStream`, `HubService` (pairs with a Songless Hub, or runs one), `Dpapi`, `AppSettings`, `MediaMenus` (right-click menus), `Shortcuts` and `Dialogs`, `SystemMediaControls`, `ArtworkLoader`, `MockAudioResolver`, `Snapshotter`, `SelfTest` (Debug), `Log`. |
| `src/OpenMusic.App/Interop/` | Win32: taskbar thumbnail buttons, window subclass. |
| `src/OpenMusic.App/ShellPage.xaml`, `MainWindow.cs`, `MiniPlayerWindow.cs`, `YouTubeSignInWindow.cs`, `Program.cs` | The shell, its InfoBars and account menu; the windows; the WebView2 sign-in; the single-instance entry point. |
| `tests/OpenMusic.Providers.YouTube.Tests/` | xunit on Swift-recorded and live fixtures. |
| `tests/OpenMusic.Core.Tests/` | xunit; `Fixtures/` are written by `scripts/windows-fixtures/generate.sh`. |
| `../scripts/windows-*.{sh,py}` | VM helper, fixture generator, icon generator. |

## What each part builds against

- **Providers** implement `IMusicProvider` (Contracts/IMusicProvider.cs). Network and parsing off the UI thread (`ConfigureAwait(false)`), results returned to the awaiting caller on the UI thread, `PropertyChanged` for `AuthStatus` raised on the UI thread. Unsupported calls throw `ProviderException.NotSupported(...)` and `Capabilities` says what works. For playback, implement `IStreamResolver` and give the provider a `MediaPlaybackEngine(resolver, dispatcher)` (in the app, or inject `IPlaybackEngine` into the provider's constructor as `MockProvider` does). Streams needing headers (YouTube) will need `MediaSource.CreateFromStream` over an HTTP stream; extend `MediaPlaybackEngine` for that. Sign-in UI (WebView2 for Google is allowed) lives in the app: add a `Pages/SignIn` page or dialog per provider; the core has no UI types. Use `LrcLibClient` as the lyrics fallback.
- **Devices** go through the Songless Hub only (`Services/HubService.cs`, `hub/PROTOCOL.md`): presence, remote control and moving playback, on `PlayerController` (`Load(entries, index, position, shuffle, repeat, autoplay)` for a handoff, `Snapshot()`, `AddChangeHandler`). The hosted Convex/Clerk sync (`OpenMusic.Sync`) was removed from Windows; only the macOS app still has it. All JSON goes through `OpenMusicJson.Serialize(value, OpenMusicJsonContext.Default.X)`, which writes what Swift's JSONEncoder writes. Secrets: DPAPI (`ProtectedData`, CurrentUser) or Windows Credential Locker, never files in plain text.
- **UI** deepens the pages. Every screen is a `Page` with its own view model; shared look goes in `Styles/Theme.xaml`; long lists stay virtualized (`TrackList` with a `Header` is the page's scroller). Navigation goes through `ShellPage.Current.Navigate(tag, parameter)` and `Open(MediaItem)`. Artwork goes through `ArtworkView` (cached, decoded at display size). Check every change with `--snapshot` in light and dark, at 1440 and at 800 px wide (`--size 800x700`).

## Porting rules

- The C# core mirrors the Swift sources file for file. When the Swift `PlayerController` changes, port the change and its tests; behavior must stay the same on both platforms (the sync handoff depends on it).
- `PlayerController` is single-threaded like Swift's main actor: drive it from the UI thread (or `MainThreadContext.Run` in tests and tools). Loads and radio fetches start on a later turn (`Task.Yield`), as Swift's `Task { }` does; tests depend on that ordering.
- Wire types: no `[JsonPropertyName]` drift, nil optionals omitted, UUIDs uppercase, URLs as strings, `Date` as seconds since 2001. After changing a Swift model, rerun `scripts/windows-fixtures/generate.sh` (Linux `swiftc`) and fix the C# side until `WireFormatTests` pass. The same script regenerates `DemoCatalogData.json` from the Swift demo catalog; `MockCatalogParityTests` check the C# catalogs against Swift bit for bit.
- Types that XAML sees must have a public parameterless constructor without `required` members (the XAML compiler generates `new T()`); keep such properties `internal` or wrap them, as `TrackList.Context` does.

## Live app notes

- Playback: YouTube's direct audio (itag 140) is a DASH fragmented MP4, which Media Foundation ends at once. `MediaPlaybackEngine` plays its flat view (`OpenMusic.Providers.YouTube/Playback/FragmentedMp4`, `Services/RemuxedStream`): the sidx and every fragment's moof are read first (about 100 to 200 ms), the audio itself streams through `HttpRangeStream`, which sends the stream's headers and asks for 4 MB ranges. Media Foundation clones the byte stream it's given, so `HttpRandomAccessStream` implements `IRandomAccessStream` itself (.NET's `AsRandomAccessStream` can't clone). HLS through `AdaptiveMediaSource` never opened in the VM; Settings keeps the stream format choice, Direct is the default.
- Equalizer (Settings › Equalizer, like the iPhone's): the DSP is `OpenMusic.Core/Playback/Equalizer.cs` (tested in `EqualizerTests`); `Services/EqualizerEffect.cs` puts it into Media Foundation as an `IBasicAudioEffect` that `MediaPlaybackEngine.MakePlayer` adds to both players, once each, for good. A `MediaPlayer` builds its effects when it opens a source, so adding or removing one mid-song does nothing; the effect stays attached and settings reach it through one packed word (`EqualizerHost.Publish`), off is a true bypass (the input frame passes untouched). An unpackaged app can't register a WinRT class at run time (`RoRegisterActivationFactories` gives 0x80040154), so activation goes through the manifest (`app.manifest`, `Songless.Equalizer` in `SonglessEq.dll`): that DLL is a 1.5 KB shim written at build time by `Interop/EqualizerShim.targets` (no imports, x64 or arm64 code), whose `DllGetActivationFactory` hands out a factory the app writes into it at start. Media fails to open if an effect can't be made, so the host probes activation first and adds nothing if it fails. `OPENMUSIC_NO_EQ=1` leaves it out; `OPENMUSIC_EQ_METER=1` logs input and output levels once a second; the Debug self-test has `eq on|off|<preset>|band <i> <dB>`. Spotify isn't affected (the Spotify app plays it).
- Updates (Settings › About, the update InfoBar): `Services/AppUpdater.cs` on `OpenMusic.Core/Support/AppUpdates.cs` (tested in `AppUpdateTests`, no network). The version is `ProductInfo.Version`, the assembly's major.minor.build from `Directory.Build.props` (MSI ignores a fourth field, so the updater does too); a release counts only through an asset named `Songless-<version>-x64.msi` whose `browser_download_url` is this repository's, and the download must end on GitHub's hosts over https with the listed size and SHA-256. The newer release is remembered in settings (`availableUpdate`), so its notice comes back at the next launch without asking. Demo runs never install (`--update-check`, Debug `--update-feed <file>` to see the notice); never run the real installer on a PC whose Songless someone uses.
- Flow (the iPhone's DJ transitions, `OpenMusic.Core/Playback/Flow/`, tested in `FlowTests`): `BeatGrid`/`BeatAnalyzer`, `FlowPlanner`/`FlowPlan.Fx`, `FlowProcessor` and `FlowSettings` are ports of BeatGrid.swift, FlowPlan.swift, FlowAudio.swift and PlaybackSettings' flow keys, same numbers and JSON (settings.json `flowSettings`, beats in `flow-beats.json`). Songs are decoded for measuring by `Services/FlowDecoder.cs` (MediaTranscoder to 11 kHz mono WAV in memory; network streams only their first 45 s and last 60 s). Flow's effects ride on the equalizer's effect: each player passes its slot (`FlowHost`, 0/1 engine, 2/3 the editor's preview) when the effect is added, and the engine sets that slot's `FlowFXControl` 60 times a second (`MediaPlaybackEngine.Flow.cs`). MediaPlayer can't start at a clock time and holds a song up about 0.12 s at every `PlaybackRate` change (measured, with and without the effect), so the next song gets its bent rate before it starts, starts up to 2 s early silently timed against the ending song's position (the Play-to-sound delay is learned), and is never steered or eased while heard: the tempo goes back to 1 in one step when the transition ends. Debug self-test: `flow on|off`, `flow-audio <bpm> …` (drum tracks for the test playlist's first songs, 0 = no beat), `flow-play`, `flow-playlist`, `flow-pair`, `flow-open`, `flow-edit <i>`, `flow-editor …`, `flow-menu`, `flow-ratetest`.
- A network stream reports a short Paused right after its first Buffering; the engine counts a pause from outside only after 600 ms.
- Threading: the player, `HubService` and the providers' property changes arrive on the UI thread. The YouTube provider's account work runs on its own executor and resumes awaiting callers there.
- First run: `Controls/OnboardingView` (Welcome, Your music with YouTube Music, Spotify and SoundCloud, Connect to your iPhone with the hub, optional). `ShellPage.ShowsOnboardingAtLaunch` shows it once, on a new install only (`AppSettings.IsNew`: no settings file and nothing in the data folder besides `logs`); an existing install without `WelcomeDone` is marked done without seeing it. `--onboarding` shows it anyway; demo and snapshot runs never show it unasked.
- Secrets: `Services/Dpapi.cs` (CryptProtectData, CurrentUser, with the app's own entropy, still the pre-rename string, which must stay so secrets saved by earlier builds still open) seals the sign-ins (YouTube's `ytm.credentials`, `ytm.account`, Spotify's and SoundCloud's) and the hub pairing, one file each in the app's `secrets` folder. `Log` and the InfoBars run text through `Log.Redact`. Secret files an older build wrote for the removed hosted sync stay where they are, unread.
- `openmusic:` is registered per user in HKCU at each live launch (`Software\Classes\openmusic`); the process's AppUserModelID is `OpenMusic`, with a Start menu shortcut `OpenMusic.lnk` carrying it, and the single-instance key is `OpenMusic.Main`; `Program.cs` keeps one instance and hands a second launch or a link to the running one (Google sign-in through the browser comes back this way).

## Publish size

99.9 MB self-contained x64 (41.5 MB as a zip), from 182.6 MB: Release publishes are trimmed (`TrimMode=partial`, so the framework, the Windows and WinUI projections and the trimmable libraries; the app keeps everything, with built-in COM and reflection JSON on). ReadyToRun leaves out the Windows SDK projection and WinUI's projection (OpenMusic calls a little of each), and the publish drops the Windows AI and ML components, Widgets, Workloads, the PDB reader and PDBs, none of which OpenMusic activates. Launch to window: about 0.7 s warm in the VM.

Checked in the VM on a trimmed build: every screen draws, live playback advances, the media flyout shows the song, art and an advancing timeline, the taskbar and app identity work, and the YouTube sign-in window. (That check predates the hosted sync's removal, which also took BouncyCastle out of the app; the next trimmed publish should be checked again.)

Why trimming once broke playback: `YouTubeStreamResolver.ResolveAsync` started its lookup inside its `lock`, and the lookup's first step posted to the UI thread's synchronization context while the lock was held. In a trimmed build the lock was left held by a thread that had exited (a dump showed the UI thread waiting in `Lock.EnterScope` from `PrepareNext`, owner thread gone), so the UI thread blocked as playback started: Media Foundation kept reading and the audio played, but no tick or player event ran again. The lookup now starts outside the lock, on the thread pool. When a trimmed build misbehaves: `OPENMUSIC_TRACE_EXCEPTIONS=1` logs every first-chance exception, and `dotnet-dump collect` / `analyze -c "clrstack -all"` in the VM shows where the UI thread waits.

Tried and not used:
- Single file with compression (96 MB): eight seconds to unpack at launch, then no window.

## Known gaps

- Memory, live Home in the VM (Debug, `--self-test` `memory` after `scroll all`): about 290 MB working set (140 MB private) at launch, 310 MB (155 MB private) after scrolling every shelf, 380 MB (220 MB private) after New as well. The floor is the shell: Settings alone is 213 MB working set (77 MB private), of which about 110 MB are DLL pages shared with other processes and much of the rest is WARP (the VM has no GPU, so every surface is in system memory). Art is decoded at the size shown and its caches are bounded (12 MB decoded, 8 MB of files); a 172 px card still costs several times its pixels in WARP. `OPENMUSIC_NO_ART=1` (Debug) leaves art out, for comparisons.
- Mica Alt is set; in the VM (no GPU) Windows draws its fallback color.
- Crossfade and Sound Check are accepted by `MediaPlaybackEngine` but not applied yet.
- Playback, queues, takeovers and settings are sealed with the vault key. A PC that isn't approved yet sees that another device plays and where, not the song ("Playing on Riley's Mac · 2:13"), and Play Here tells it to get approved first.
- Flyout and menu items can't be found by the VM's UI Automation script; the Debug self-test's `click <AutomationId>` presses them through their automation peer.

## Rules

- No Electron, no web views for UI (WebView2 only for Google sign-in). Packages: CommunityToolkit.Mvvm and CommunityToolkit.WinUI controls are fine; ask before adding anything else. The core takes no packages.
- Zero idle CPU: no timers while paused (the engine's 250 ms ticker runs only while playing), no polling.
- Never log tokens, cookies or account data (`Services/Log.cs` writes a plain file).
- Verify in the VM, not just by building: run the app, take a screenshot, read the log. Leave nothing running when you finish (`scripts/windows-vm.sh kill`).
