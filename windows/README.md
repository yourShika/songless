# Songless for Windows

Songless for Windows (`Songless.exe`) plays YouTube Music, Spotify and SoundCloud on Windows 10 (2004 or later) and Windows 11. It is built with WinUI 3 (Windows App SDK 1.8) on .NET 10 and shares its logic with the iPhone app through a cross-platform C# core, `OpenMusic.Core`, which builds and tests on Linux too. It is local first: there's no Songless account and no hosted server. Devices see each other only through your own Songless Hub (Settings › Devices & Hub; the app can run the hub itself). It began as OpenMusic for Windows, and the projects keep that name.

What the app can do for a listener is in the [main README](../README.md#what-it-does). This page is about how it works and how to build and run it.

- **Look.** The sidebar has Home, Search, Library, History, and your playlists with their folders and pins; playlists can be dragged into folders. The bottom bar shows the service mark and a scrubber in the song's color. Now Playing has a mesh backdrop, a skip slide and, in place of the cover, a lyrics card; the navigation and the queue open beside it. The pages have a color glow, and the app opens with a launch splash.
- **Playlists, history and backup.** Songless playlists can mix services. They are saved to `%LOCALAPPDATA%\Songless\mixes.json` in the iPhone's MixStore format. Settings › Backup writes and reads the iPhone's backup file (playlists, history, every play for Stats, and the settings both apps share: [docs/backup.md](../docs/backup.md)).
  - A Songless playlist can have its own cover photo (a square JPEG of at most 600 px), a description and a pin (Edit Details…, Pin to Top in its menu); pinned ones come first. Deleted playlists are remembered for a month in `mixes-removed.json`, so sync doesn't bring them back. Delete Playlist can be undone (Ctrl+Z), and for 30 days Library › Recently Deleted brings the playlist back. Restore Earlier Version in a playlist's menu does the same for one that another device or a backup replaced. Both are kept in `mixes-kept.json`.
  - Smart playlists keep their rules in `smart-playlists.json`. Keep Linked compares a Songless playlist with the service's playlist when you open it (`linked-checks.json`). Sort for Flow and Clean Up each show a page with the result first, and can be undone.
  - A Songless playlist is shared as a `.songless` file ([docs/songless-file.md](../docs/songless-file.md)), which opens in the app with a preview, or as M3U8 or CSV. A playlist can be made from such a file, from pasted text or from a screenshot of a list, which is read on the PC.
  - **Convert Playlist** (a playlist's menu) shows its matches on a page of its own before it creates anything: songs to check come first, each with other matches, a search, a preview and Skip. What you pick is remembered (`convert-choices.json`, the iPhone's format) and offered next time. A conversion that broke off keeps its place in `convert-pending.json` for 30 days, for the account it was made on; its review page, and Convert Playlist for the same playlist and service, offer to continue it, to delete the half-filled playlist, or to leave that one and make a new one. Continuing compares the songs of a batch that got no answer with what is in the playlist.
  - Every play is counted in `play-log.json` (the iPhone's PlayLog, merged through the hub). History › Stats shows a week, a month, a year or all time from it, and the yearly Recap is a full-window story of the year (from 10 plays in a year). A Recap of the last week and of the last month is there too, and Home shows a new one until you close it (the year's only in December, with a mix of the year's most played songs). Import Listening History… in Stats reads Spotify's data export and Google Takeout's YouTube Music history (`play-imports.json`) and can take them out again.
  - Private Session (the account menu or Settings) leaves plays out of History, Stats and Discord for an hour, three hours, until 6:00 tomorrow or until turned off. A badge in the title bar shows it. `private-session.json` keeps the end time and the last 31 days of private windows.
  - Search › Your Music looks only through your own music: Songless playlists and their songs, liked songs and saved playlists, albums and artists of each signed-in service (their first page), and everything you played. Search also finds a song by a line of its lyrics, among the lyrics kept on this PC.
  - `hub-library\library-<hub>.json` remembers, per paired hub, which version of each playlist and transition and which plays the hub already has, so only changes go out. When each of Flow's transitions last changed here and which were reset is in settings.json (`transitionSync`), so transitions sync both ways (newest wins, a reset resets them on the other devices).
- **Made for you.** Home shows Continue Listening, Your Mix (a new one every day), Finds and Release Radar. Settings › Suggestions turns each off and lists what you don't want suggested.
- **The player.** Earlier Queues in Playing Next brings back a queue that was replaced (`earlier-queues.json`). A song can have its own start and end (`trim.json`), its own tempo (`speed.json`) and its own Canvas (`canvas-choices.json`). Stream Info (Ctrl+I) shows how the playing song plays: service, codec, bitrate, loudness, output device.
- **Lyrics.** Lyrics Options moves lyrics that run early or late, picks another version and turns on translations. The lyrics of the last 1000 songs heard are kept in `lyrics\`. Windows makes no translations itself: it shows those the lyrics bring and those your iPhone made and shared over the hub.
- **Downloads.** Keep Downloaded follows an album or a playlist. Smart Downloads (off by default, Settings › Downloads) saves songs you'll probably play, up to a limit. At home, with a hub, a download comes from another of your devices when the song is already saved there (Get Downloads From Your Devices).
- **Settings.** General, Services, Playback, Transitions, Equalizer, Now Playing, Suggestions, Downloads, Devices & Hub, Discord Status, Appearance, Language, Shortcuts & Links, Stream Deck & OBS, Backup, Diagnostics Log, About Songless.
  - General: the tray, Start with Windows, song notifications (with Like and Next buttons), the overlay that shows the new song over games, Game Mode (downloads and animations rest while a full-screen game runs) and the global hotkeys. Only song notifications are on from the start.
  - Playback: Sound Check evens out the loudness (on by default), Main Service and When a Song Can't Play choose, service by service, where a song comes from and what plays in its place (the queue shows the ones that will be skipped), Output Device the speakers or headphones, and When Someone Speaks lowers the music while a voice program is heard (off by default).
  - Transitions: the crossfade runs on two MediaPlayers, with the iPhone's four curves and Gapless Albums.
  - Stream Deck & OBS: the local interface on `127.0.0.1:7845` and the text files for OBS, both off by default ([docs/local-api.md](../docs/local-api.md)).
  - Backup: Automatic Backup (off by default) writes a backup every week into a folder you choose and keeps the last five.
  - The languages are English, German and Polish. They are generated from the iPhone's `Localizable.strings` by `scripts/windows-strings.py`. Windows-only text comes from `scripts/windows-strings-extra.json`.
- **Discord Status.** Through Discord's Social SDK and the Discord app on the same PC, without a sign-in (`DiscordPresence.cs`; the SDK and the rules for sending are in `OpenMusic.Core/Discord`, shared with Android). Off until it's turned on. Nothing is sent while paused or in a Private Session. The SDK isn't in this repository ([maintainers.md](../docs/maintainers.md)). Demo runs send nothing; `--discord-log` writes to the log what they would send.
- **Discord Status via Overtone.** The other way; only one of the two is on at a time. The app speaks the Overtone extension's protocol on `127.0.0.1:8787`. It sends source `songless` when the agent lists that source; that needs the Overtone branch `songless-source`. Older agents get `ytmusic`. Demo runs only connect with `--overtone [--overtone-port N]`.
- **Devices (Songless Hub, `../hub`).** Settings › Devices & Hub pairs this PC with a hub. You enter its address and 8-digit code, paste its `songless://pair` link, or find it on the network over mDNS; a link that opens the app is filled in there. Check Hub reads the certificate fingerprint and shows where the pairing leads and which pairing it replaces; only Pair pairs. A certificate that does not match the link's fingerprint stops there on every click, and a link's pairing pins the fingerprint the link carries. The credentials are sealed with DPAPI.
  - What the devices have in common through the hub is the user's choice per hub: the checkbox "Share Playlists, Plays and More" when pairing (off at first), the switch of the same name under the hub's card later (`hubShareLibrary` in settings.json). It covers the Songless playlists with their folders and pins, plays, Flow's transitions, suggestions, and the settings of single songs ([the whole list](../hub/README.md#what-the-hub-stores)). Pairings from before that choice and the hub this app hosts share.
  - This PC publishes what it plays, and other devices can run play, pause, next, previous, seek, volume and playTrack on it.
  - The Devices flyout chooses the speakers or headphones Songless plays on (also without a hub), lists your devices and offers Continue on This PC, Play on … and remote controls.
  - While another device is the active one and this PC is paused, the bottom bar becomes that device's remote, with its queue, its lyrics, shuffle, repeat and like. While it plays, songs picked on this PC start there; paused, they start here. Overtone then shows that device's song.
  - Locking This PC can pause the music, offer it to the other devices or move it to one of them, and ask or continue here after unlocking (Keep playing and Do nothing by default).
  - Play in Sync (Devices › Play in Sync) lets paired devices play the same song at the same time. It needs a hub that is up to date.
  - A party (Devices › Party) needs no hub: the app serves the guests' page itself, on port 7847 or one of the next four, only while the party runs. The first one brings up the Windows Firewall prompt.
  - "Run the hub on this PC" hosts the hub in the app (Kestrel, self-signed TLS, port 7843). The first start brings up the Windows Firewall prompt, and the page explains it. "Pair a New Device" shows the code and a QR code.
  - Songless Server (Settings › Devices & Hub › Songless Server) signs in to a hub that runs elsewhere, with its address, a username and a password. The password is only sent, never kept; the device token it brings is sealed with DPAPI. Signing in shares the library, replaces an earlier pairing and stops the hub on this PC, which can't run while signed in. Over the internet the server only syncs: no remote control, no Continue, no songs from other devices. At home the app goes back to the full connection by itself (network change, waking up, coming to the window).
  - Last Synced moves only once everything has reached the server; a refused or full library doesn't count.
  - Demo runs use the hub only with `--hub`. There it binds to loopback, without mDNS. The self-test commands `server …` (Services/SelfTestServer.cs, Debug only) put a made-up server with an account on loopback.

## What's here

| Project | What |
| --- | --- |
| `src/OpenMusic.Core` | `net10.0`, no Windows dependency, no packages. Models, `IMusicProvider`, `IPlaybackEngine`, `PlayerController` (a port of the Swift one), queue persistence, playlists, suggestions, lyrics, LRCLIB, `MockProvider` with the demo catalog. |
| `src/OpenMusic.LocalApi` | `net10.0`, ASP.NET Core. The local interface for a Stream Deck, OBS and other programs, the OBS overlay's page and the text files ([docs/local-api.md](../docs/local-api.md)). |
| `tests/OpenMusic.Core.Tests` | xunit. PlayerController, history, durations, sleep timer, persistence, LRCLIB, wire fixtures written by the Swift encoder, mock catalog parity with Swift, Spotify and SoundCloud against saved answers, Convert/Import matching, the downloads queue, hub library records, suggestions, the local interface. |
| `src/OpenMusic.Providers.YouTube` | `net10.0`. YouTube Music over InnerTube: browse, search, library, likes, playlists, lyrics, stream resolution, Google sign-in pieces for WebView2. |
| `tests/OpenMusic.Providers.YouTube.Tests` | xunit on recorded fixtures. |
| `src/OpenMusic.Providers.Spotify` | `net10.0`. Spotify's Web API, sign-in with the listener's own Client ID, playback through Spotify Connect. |
| `src/OpenMusic.Providers.SoundCloud` | `net10.0`. SoundCloud's api-v2, streams, sign-in pieces for WebView2. |
| `src/OpenMusic.Probe` | `openmusic-probe ytm …` CLI. |
| `src/OpenMusic.App` | The WinUI 3 app: unpackaged, self-contained, x64 and arm64. |

## Build and test

On any OS with the .NET 10 SDK (Linux and macOS included), the core, the local interface, the providers and their tests, from the repository root:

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

**Updates:** the app updates itself from this repository's GitHub releases (`Services/AppUpdater.cs`, the logic in `OpenMusic.Core/Support/AppUpdates.cs`). For a release to be found, attach the MSI exactly as `build-msi.ps1` names it, `Songless-<version>-x64.msi` (the version from `Directory.Build.props`, three parts), to a published, non-draft release in `yourShika/songless`, tagged `windows-v<version>` (`windows-v1.35.00`; the version is read from the file name, not the tag); releases without an MSI and the iPhone's (`ios-v…`) are skipped. A release marked as prerelease is offered only with Settings › About › Include Prereleases. The app asks `api.github.com/repos/yourShika/songless/releases` (no token, user agent `Songless-Windows/<version>`) when it starts or its window comes to the front, at most every six hours (Check for updates automatically, on by default), and from Check for Updates. Update downloads the MSI to `%TEMP%\Songless-update`, checks its size and the SHA-256 GitHub lists for the asset, runs `msiexec /i … /passive /norestart` and quits; a hidden `cmd` waits for msiexec and opens Songless again. Only `https://github.com/yourShika/songless/releases/download/…` URLs (redirected to GitHub's download hosts) are downloaded. `openmusic-probe updates [--prereleases] [<version>]` shows what the app would offer.

The publish folder runs as is on Windows 10 2004 (build 19041) or later and Windows 11: `publish\Songless.exe`. Release publishes are trimmed and ReadyToRun-compiled for a fast start, except the three biggest projection and crypto assemblies; 99.9 MB for x64 (41.5 MB zipped). See AGENTS.md "Publish size" for what was tried. `EnableMsixTooling` stays on even though the app is unpackaged: without it `dotnet publish` leaves out the app's `.pri`, which holds the compiled XAML, and the window fails to load.

Building and packaging from Linux in a Windows VM (`scripts/windows-vm.sh`, `scripts/package-windows.sh`) is described in [docs/upstream/maintainers.md](../docs/upstream/maintainers.md#windows-vm).

## Run

```text
Songless.exe [--demo [--demo-sync] [--hub] [--overtone [--overtone-port N]]] [--data-dir <dir>] [--onboarding] [--self-test <file>] [--device-name <name>]
           [--screen <tag>|album:<id>|artist:<id>|playlist:<id>|search:<query>|settings:<page>]
           [--pane lyrics|queue] [--mini] [--play] [--position <seconds>] [--theme light|dark] [--size 1280x800] [--lang en|de|pl]
           [--dataset demo|sample] [--demo-art <dir>] [--mock-audio-url <url>] [--no-restore]
           [--snapshot <dir>] [--update-check] [--update-feed <releases.json>]
```

- `--screen` takes the tags of `ShellPage.Navigate`: `home`, `search`, `library`, `history`, `stats`, `radio`, `album`, `artist`, `playlist`, `mix`, `songs`, `albums`, `artists`, `liked`, `recent`, `deleted`, `yourmix`, `finds`, `radar`, `downloads`, `devices`, `party`, `sync`, `nowplaying`, `settings` and more. The pages of `settings:<page>` are in `SettingsPage.xaml.cs`.
- Without `--demo` (and outside `--snapshot`) the app is live: YouTube Music, its sign-in sealed with DPAPI in `%LOCALAPPDATA%\Songless\secrets`, Home and New cached per account in `%LOCALAPPDATA%\Songless\cache\browse`. `--demo-sync` adds made-up hub devices to the Devices flyout, for screenshots. `--onboarding` shows the first-run setup (Welcome, Your music, Connect to your iPhone) even when it was finished; it otherwise shows once, on a new install only (no settings file and no app data besides `logs`).
- `--data-dir <dir>` (with `--demo` or `--snapshot`) keeps settings, log, caches and secrets in that folder and leaves the registry and the media flyout alone. Always use it on a PC whose Songless someone uses. A demo run calls the PC "Riley's PC" unless `--device-name` says otherwise; `--hub` turns Devices & Hub on in it, on the loopback address only.
- Debug builds only: `--self-test <file>` runs commands appended to the file (`screen`, `theme`, `pane`, `nowplaying`, `mini`, `devices`, `menu track`, `play-search q | title`, `state`, `memory`, …; see `Services/SelfTest.cs`; Stats, Recap, Private Session, Your Music and playlist details have `recap [year] [page]`, `private hour|off`, `search-yours q`, `edit-mix`, `snap-popup <png>`, … in `Services/SelfTestData.cs`; `backup-restore <file>` and `backup-save <file>`, `convert <n>` (converts the n-th playlist) and `add-fails <n>` (the demo service refuses to add songs after n) in `Services/SelfTestParity.cs`; the other areas have their own `Services/SelfTest*.cs`). Demo and self-test runs are silent; `OPENMUSIC_TEST_SOUND=1` lets them be heard. `scripts/windows-uia.ps1` clicks and types by AutomationId in the VM's desktop session.
- Demo runs don't look for updates unless `--update-check` asks (against GitHub, read only; they never install one). Debug builds: `--update-feed <file>` reads a saved GitHub releases answer instead, to show the update notice.
- `--dataset sample` is the invented catalog with procedural covers; use it for anything published. The demo dataset (default with `--demo`) is real chart albums with a made-up listener. Its covers come from `scripts/demo-art.sh <dir>` (Apple's artwork CDN; never committed). Put them in `%LOCALAPPDATA%\Songless\demo-art`, next to `Songless.exe` in `demo-art\`, or pass `--demo-art`. Without them every cover is drawn procedurally.
- Mock songs play as a generated arpeggio as long as the song (a WAV written once to `%LOCALAPPDATA%\Songless\mock-audio`), so playback, the scrubber, synced lyrics, the media keys and the Windows media flyout all work with no network. `--mock-audio-url` plays a URL instead.
- The queue is saved to `%LOCALAPPDATA%\Songless\queue.json` (the Swift app's format) and restored paused at launch.
- The log is `%LOCALAPPDATA%\Songless\logs\songless.log`: launches, player state changes, errors, and the position every 5 s while playing.

Keyboard shortcuts are one list (`Services/Shortcuts.cs`), shown in Help › Keyboard Shortcuts (Ctrl+/ or F1):
- Playback: Space play or pause, Ctrl+Left/Right previous or next song, Shift+Left/Right 10 seconds back or forward, Ctrl+Up/Down volume, M mute, Ctrl+Shift+L like, Ctrl+S shuffle, Ctrl+R repeat.
- Views: Ctrl+K command palette, Ctrl+F find in the list (again: the search box), Ctrl+P Now Playing, Ctrl+L lyrics, Ctrl+U Playing Next, Ctrl+M mini player, Ctrl+D devices, Ctrl+I Stream Info, F11 full-screen lyrics, Esc closes what is open.
- Getting around: Ctrl+1/2/3/4 Home, Search, Library, History; Alt+Left/Right back or forward; F5 refresh; Ctrl+, Settings; Ctrl+N new playlist; Ctrl+Z undo.
- In a song list: Enter plays, Ctrl+Enter plays next, Alt+Enter adds to the queue, Ctrl+Shift+P adds to a playlist, Delete removes, Shift+Up/Down and Ctrl+A select.

Global hotkeys, which work while another program is in front, are off until you turn them on in Settings › General.

### Snapshots

`Songless.exe --snapshot <dir>` opens each main screen in the real window at 1440x900, in light and dark, writes `light-home.png`, `dark-album.png`, … plus `light-mini.png`/`dark-mini.png` (the mini player at 320x320), logs each file, and exits (exit code 1 if anything failed). The screens are listed in `Services/Snapshotter.cs`: the main pages, a playlist, an album and an artist, lyrics, queue, Now Playing, full-screen lyrics, downloads, devices and some pages of Settings, plus the launch splash (`splash.png`). The window is rendered with `RenderTargetBitmap` over Mica Alt's base color, since that API can't see the backdrop; for pixel-exact screenshots with Mica and the title bar, take a VM screenshot of the running window (`scripts/windows-vm.sh shot`).

On a live launch the app registers its AppUserModelID and, unless the MSI made one, a Start menu shortcut, so the media flyout says "Songless", and, per user in the registry, the `songless:` links and the `.songless` files. Uninstalling the MSI takes the links and the file type out again; [Troubleshooting](../docs/troubleshooting.md#uninstalling) says what stays.
