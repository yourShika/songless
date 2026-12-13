# Songless for Windows

Songless for Windows (`Songless.exe`) plays YouTube Music, Spotify and SoundCloud on Windows 10 (2004 or later) and Windows 11. It is built with WinUI 3 (Windows App SDK 1.8) on .NET 10 and shares its logic with the iPhone app through a cross-platform C# core, `OpenMusic.Core`, which builds and tests on Linux too. It is local first: there's no Songless account and no hosted server. Devices see each other only through your own Songless Hub (Settings › Devices & Hub; the app can run the hub itself). It began as OpenMusic for Windows, and the projects keep that name.

- **Look.** The sidebar has Home, Search, Library, History and Songless playlists. The bottom bar shows the service mark and a scrubber in the song's color. Now Playing has a mesh backdrop, a skip slide and, in place of the cover, a lyrics card; the navigation and the queue open beside it. The pages have a color glow, and the app opens with a launch splash.
- **Playlists, history and backup.** Songless playlists can mix services. They are saved to `%LOCALAPPDATA%\Songless\mixes.json` in the iPhone's MixStore format. Settings › Backup writes and reads the iPhone's backup file (playlists, history, every play for Stats, and the settings both apps share: [docs/backup.md](../docs/backup.md)).
  - A Songless playlist can have its own cover photo (a square JPEG of at most 600 px), a description and a pin (Edit Details…, Pin to Top in its menu); pinned ones come first. Deleted playlists are remembered for a month in `mixes-removed.json`, so sync doesn't bring them back, and Delete Playlist can be undone (Ctrl+Z).
  - **Convert Playlist** (a playlist's menu) shows its matches on a page of its own before it creates anything: songs to check come first, each with other matches, a search, a preview and Skip. What you pick is remembered (`convert-choices.json`, the iPhone's format) and offered next time. A conversion that broke off keeps its place in `convert-pending.json` for 30 days, for the account it was made on; its review page, and Convert Playlist for the same playlist and service, offer to continue it, to delete the half-filled playlist, or to leave that one and make a new one. Continuing compares the songs of a batch that got no answer with what is in the playlist.
  - Every play is counted in `play-log.json` (the iPhone's PlayLog, merged through the hub). History › Stats shows a week, a month, a year or all time from it, and the yearly Recap is a full-window story of the year (from 10 plays in a year).
  - Private Session (the account menu or Settings) leaves plays out of History, Stats and Discord for an hour, three hours, until 6:00 tomorrow or until turned off. A badge in the title bar shows it. `private-session.json` keeps the end time and the last 31 days of private windows.
  - Search › Your Music looks only through your own music: Songless playlists and their songs, liked songs and saved playlists, albums and artists of each signed-in service (their first page), and everything you played.
  - `hub-library\library-<hub>.json` remembers, per paired hub, which version of each playlist and transition and which plays the hub already has, so only changes go out. When each of Flow's transitions last changed here and which were reset is in settings.json (`transitionSync`), so transitions sync both ways (newest wins, a reset resets them on the other devices).
- **Settings.** They are organized like the iPhone app: Services, Playback, Transitions, Equalizer, Now Playing, Downloads, Shortcuts, Devices & Hub, Discord Status, Appearance, Language, Backup, Diagnostics Log, About.
  - Transitions: the crossfade runs on two MediaPlayers, with the iPhone's four curves and Gapless Albums.
  - The languages are English, German and Polish. They are generated from the iPhone's `Localizable.strings` by `scripts/windows-strings.py`. Windows-only text comes from `scripts/windows-strings-extra.json`.
- **Discord Status via Overtone.** The app speaks the Overtone extension's protocol on `127.0.0.1:8787`. It sends source `songless` when the agent lists that source; that needs the Overtone branch `songless-source`. Older agents get `ytmusic`. Demo runs only connect with `--overtone [--overtone-port N]`.
- **Devices (Songless Hub, `../hub`).** Settings › Devices & Hub pairs this PC with a hub. You enter its address and 8-digit code, paste its `songless://pair` link, or find it on the network over mDNS; a link that opens the app is filled in there. Check Hub reads the certificate fingerprint and shows where the pairing leads and which pairing it replaces; only Pair pairs. A certificate that does not match the link's fingerprint stops there on every click, and a link's pairing pins the fingerprint the link carries. The credentials are sealed with DPAPI.
  - Sharing the Songless playlists, plays and Flow's transitions with the hub is the user's choice per hub ("Share Playlists, Plays and Transitions", off for a new pairing, a switch under the hub's card later; `hubShareLibrary` in settings.json). Pairings from before that choice and the hub this app hosts share.
  - This PC publishes what it plays, and other devices can run play, pause, next, previous, seek, volume and playTrack on it.
  - The Devices flyout lists your devices and offers Continue on This PC, Play on … and remote controls.
  - While another device is the active one and this PC is paused, the bottom bar becomes that device's remote. Overtone then shows that device's song.
  - "Run the hub on this PC" hosts the hub in the app (Kestrel, self-signed TLS, port 7843). The first start brings up the Windows Firewall prompt, and the page explains it. "Pair a New Device" shows the code and a QR code.
  - Demo runs use the hub only with `--hub`. There it binds to loopback, without mDNS.

## What's here

| Project | What |
| --- | --- |
| `src/OpenMusic.Core` | `net10.0`, no Windows dependency, no packages. Models, `IMusicProvider`, `IPlaybackEngine`, `PlayerController` (a port of the Swift one), queue persistence, LRCLIB, `MockProvider` with the demo catalog. |
| `tests/OpenMusic.Core.Tests` | xunit. PlayerController, history, durations, sleep timer, persistence, LRCLIB, wire fixtures written by the Swift encoder, mock catalog parity with Swift, Spotify and SoundCloud against saved answers, Convert/Import matching, the downloads queue, hub library records (playlists, plays, transitions). |
| `src/OpenMusic.Providers.YouTube` | `net10.0`. YouTube Music over InnerTube: browse, search, library, likes, playlists, lyrics, stream resolution, Google sign-in pieces for WebView2. |
| `tests/OpenMusic.Providers.YouTube.Tests` | xunit on recorded fixtures. |
| `src/OpenMusic.Providers.Spotify` | `net10.0`. Spotify's Web API, sign-in with the listener's own Client ID, playback through Spotify Connect. |
| `src/OpenMusic.Providers.SoundCloud` | `net10.0`. SoundCloud's api-v2, streams, sign-in pieces for WebView2. |
| `src/OpenMusic.Probe` | `openmusic-probe ytm …` CLI. |
| `src/OpenMusic.App` | The WinUI 3 app: unpackaged, self-contained, x64 and arm64. |

## Build and test

On any OS with the .NET 10 SDK (Linux and macOS included), the core, the YouTube provider and their tests, from the repository root:

```bash
dotnet test windows/OpenMusic.Core.slnf
```

`OpenMusic.sln` also holds the app, which only builds on Windows (the XAML compiler is a Windows program), so use the `.slnf` on Linux.

On Windows, from the `windows` folder (the app needs the .NET 10 SDK, nothing else: the Windows App SDK comes from NuGet and is bundled, and Visual Studio isn't needed):

```powershell
dotnet build src\OpenMusic.App\OpenMusic.App.csproj -c Debug -p:Platform=x64
dotnet publish src\OpenMusic.App\OpenMusic.App.csproj -c Release -r win-x64 -p:Platform=x64 -o publish
dotnet publish src\OpenMusic.App\OpenMusic.App.csproj -c Release -r win-arm64 -p:Platform=ARM64 -o publish-arm64
```

**Installer:** `powershell -File windows\scripts\build-msi.ps1` publishes x64, writes `THIRD-PARTY-NOTICES.txt` (it stops if a published file's license can't be traced) and packs it, `LICENSE` and the app into `windows\dist\Songless-<version>-x64.msi` with WiX 6 (`dotnet tool install --global wix --version 6.0.2`, `wix extension add -g WixToolset.UI.wixext/6.0.2`; Python 3 for the notices). The file name carries the version as Songless counts it (1.35.00); the MSI's ProductVersion is mapped from it to stay inside MSI's limits (1.35.00 → 1.100.3500, [docs/maintainers.md](../docs/maintainers.md#releasing)). It installs per user to `%LOCALAPPDATA%\Programs\Songless` without admin rights, with Start menu and desktop shortcuts (`DESKTOPSHORTCUT=0` skips the desktop one), and upgrades in place. The dialog pictures and license page come from `windows/scripts/msi-art.py`.

**Updates:** the app updates itself from this repository's GitHub releases (`Services/AppUpdater.cs`, the logic in `OpenMusic.Core/Support/AppUpdates.cs`). For a release to be found, attach the MSI exactly as `build-msi.ps1` names it, `Songless-<version>-x64.msi` (the version from `Directory.Build.props`, three parts), to a published, non-draft release in `yourShika/songless`, tagged `windows-v<version>` (`windows-v1.35.00`; the version is read from the file name, not the tag); releases without an MSI and the iPhone's (`ios-v…`) are skipped. A release marked as prerelease is offered only with Settings › About › Include Prereleases. The app asks `api.github.com/repos/yourShika/songless/releases` (no token, user agent `Songless-Windows/<version>`) at launch at most every six hours (Check for updates automatically, on by default) and from Check for Updates. Update downloads the MSI to `%TEMP%\Songless-update`, checks its size and the SHA-256 GitHub lists for the asset, runs `msiexec /i … /passive /norestart` and quits; a hidden `cmd` waits for msiexec and opens Songless again. Only `https://github.com/yourShika/songless/releases/download/…` URLs (redirected to GitHub's download hosts) are downloaded. `openmusic-probe updates [--prereleases] [<version>]` shows what the app would offer.

The publish folder runs as is on Windows 10 2004 (build 19041) or later and Windows 11: `publish\Songless.exe`. Release publishes are trimmed and ReadyToRun-compiled for a fast start, except the three biggest projection and crypto assemblies; 99.9 MB for x64 (41.5 MB zipped). See AGENTS.md "Publish size" for what was tried. `EnableMsixTooling` stays on even though the app is unpackaged: without it `dotnet publish` leaves out the app's `.pri`, which holds the compiled XAML, and the window fails to load.

Building and packaging from Linux in a Windows VM (`scripts/windows-vm.sh`, `scripts/package-windows.sh`) is described in [docs/upstream/maintainers.md](../docs/upstream/maintainers.md#windows-vm).

## Run

```text
Songless.exe [--demo [--demo-sync] [--hub] [--overtone]] [--data-dir <dir>] [--onboarding] [--self-test <file>] [--device-name <name>]
           [--screen album:<id>|artist:<id>|playlist:<id>|search:<query>| home|new|radio|album|artist|playlist|search|songs|albums|artists|liked|recent|nowplaying|devices|settings]
           [--pane lyrics|queue] [--mini] [--play] [--position <seconds>] [--theme light|dark] [--size 1280x800]
           [--dataset demo|sample] [--demo-art <dir>] [--mock-audio-url <url>] [--no-restore]
           [--snapshot <dir>] [--update-check] [--update-feed <releases.json>]
```

- Without `--demo` (and outside `--snapshot`) the app is live: YouTube Music, its sign-in sealed with DPAPI in `%LOCALAPPDATA%\Songless\secrets`, Home and New cached per account in `%LOCALAPPDATA%\Songless\cache\browse`. `--demo-sync` adds made-up hub devices to the Devices flyout, for screenshots. `--onboarding` shows the first-run setup (Welcome, Your music, Connect to your iPhone) even when it was finished; it otherwise shows once, on a new install only (no settings file and no app data besides `logs`).
- `--data-dir <dir>` (with `--demo` or `--snapshot`) keeps settings, log, caches and secrets in that folder and leaves the registry and the media flyout alone. Always use it on a PC whose Songless someone uses. A demo run calls the PC "Riley's PC" unless `--device-name` says otherwise; `--hub` turns Devices & Hub on in it, on the loopback address only.
- Debug builds only: `--self-test <file>` runs commands appended to the file (`screen`, `theme`, `pane`, `nowplaying`, `mini`, `devices`, `menu track`, `play-search q | title`, `state`, `memory`, …; see `Services/SelfTest.cs`; Stats, Recap, Private Session, Your Music and playlist details have `recap [year] [page]`, `private hour|off`, `search-yours q`, `edit-mix`, `snap-popup <png>`, … in `Services/SelfTestData.cs`; `backup-restore <file>` and `backup-save <file>`, `convert <n>` (converts the n-th playlist) and `add-fails <n>` (the demo service refuses to add songs after n) in `Services/SelfTestParity.cs`). `scripts/windows-uia.ps1` clicks and types by AutomationId in the VM's desktop session.
- Demo runs don't look for updates unless `--update-check` asks (against GitHub, read only; they never install one). Debug builds: `--update-feed <file>` reads a saved GitHub releases answer instead, to show the update notice.
- `--dataset sample` is the invented catalog with procedural covers; use it for anything published. The demo dataset (default with `--demo`) is real chart albums with a made-up listener. Its covers come from `scripts/demo-art.sh <dir>` (Apple's artwork CDN; never committed). Put them in `%LOCALAPPDATA%\Songless\demo-art`, next to `Songless.exe` in `demo-art\`, or pass `--demo-art`. Without them every cover is drawn procedurally.
- Mock songs play as a generated arpeggio as long as the song (a WAV written once to `%LOCALAPPDATA%\Songless\mock-audio`), so playback, the scrubber, synced lyrics, the media keys and the Windows media flyout all work with no network. `--mock-audio-url` plays a URL instead.
- The queue is saved to `%LOCALAPPDATA%\Songless\queue.json` (the Swift app's format) and restored paused at launch.
- The log is `%LOCALAPPDATA%\Songless\logs\songless.log`: launches, player state changes, errors, and the position every 5 s while playing.

Keyboard shortcuts are one list (`Services/Shortcuts.cs`), shown in Help › Keyboard Shortcuts (Ctrl+/ or F1): Space or Ctrl+P play/pause, Ctrl+Left/Right previous/next, Ctrl+Up/Down volume, Ctrl+S shuffle, Ctrl+R repeat, Ctrl+F search, Ctrl+L lyrics, Ctrl+U Up Next, Ctrl+N Now Playing, Ctrl+M mini player, Ctrl+D devices, Alt+Left back, Ctrl+1/2/3 Home/New/Radio, Ctrl+, Settings, Esc closes Now Playing.

### Snapshots

`Songless.exe --snapshot <dir>` opens each main screen in the real window at 1440x900, in light and dark, writes `light-home.png`, `dark-album.png`, … plus `light-mini.png`/`dark-mini.png` (the mini player at 320x320), logs each file, and exits (exit code 1 if anything failed). Screens: home, new, album, artist, playlist, search, songs, albums, lyrics, queue, nowplaying, settings. The window is rendered with `RenderTargetBitmap` over Mica Alt's base color, since that API can't see the backdrop; for pixel-exact screenshots with Mica and the title bar, take a VM screenshot of the running window (`scripts/windows-vm.sh shot`).

On a live launch the app registers its AppUserModelID and, unless the MSI made one, a Start menu shortcut, so the media flyout says "Songless", and the `songless:` link handler in `HKEY_CURRENT_USER\Software\Classes\songless`. [Troubleshooting](../docs/troubleshooting.md#uninstalling) says what to remove when uninstalling.
